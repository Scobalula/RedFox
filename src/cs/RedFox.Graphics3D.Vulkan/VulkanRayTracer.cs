using RedFox.Graphics3D.Rendering;
using RedFox.Imaging.Primitives;
using Silk.NET.Core.Native;
using Silk.NET.Vulkan;
using Silk.NET.Vulkan.Extensions.KHR;
using System.Numerics;
using System.Runtime.InteropServices;

namespace RedFox.Graphics3D.Vulkan;

/// <summary>
/// Traces diffuse GI, reflections and soft shadows with ray queries against the geometry captured in the depth prepass, then denoises them.
/// </summary>
internal sealed unsafe class VulkanRayTracer : IDisposable
{
    private const int MaxLights = 4;
    private const int MaxTextures = 4096;
    private const int MaxDescriptorSets = 16;
    private const int ParametersSize = 448;
    private const int TlasInstanceSize = 64;
    private const int TexturesBinding = 20;
    private const int GroupSize = 8;

    private readonly VulkanGraphicsDevice _device;
    private readonly KhrAccelerationStructure _accelerationStructure;
    private readonly Dictionary<VulkanRayTracingCaptureKey, VulkanRayTracingCapture> _captures = [];
    private readonly Dictionary<VulkanRayTracingCaptureKey, int> _drawCounts = [];
    private readonly List<VulkanRayTracingCapture> _frameCaptures = [];
    private readonly List<VulkanRayTracingCapture> _pendingBuilds = [];
    private readonly List<VulkanTexture> _textures = [];
    private readonly Dictionary<VulkanTexture, int> _textureIndices = [];
    private readonly byte[] _parameters = new byte[ParametersSize];
    private readonly ulong _scratchAlignment;
    private readonly DescriptorSetLayout _setLayout;
    private readonly PipelineLayout _pipelineLayout;
    private readonly DescriptorPool _descriptorPool;
    private readonly Pipeline _tracePipeline;
    private readonly Pipeline _temporalPipeline;
    private readonly Pipeline _spatialPipeline;
    private VulkanHostBuffer? _tlasInstances;
    private VulkanHostBuffer? _instances;
    private Silk.NET.Vulkan.Buffer _scratch;
    private VulkanMemoryAllocation _scratchAllocation;
    private ulong _scratchSize;
    private Silk.NET.Vulkan.Buffer _tlasBuffer;
    private VulkanMemoryAllocation _tlasAllocation;
    private ulong _tlasSize;
    private AccelerationStructureKHR _tlas;
    private VulkanTexture[] _noisy = [];
    private VulkanTexture[] _accumulated = [];
    private VulkanTexture[] _history = [];
    private VulkanTexture[] _filtered = [];
    private VulkanTexture[] _filteredSwap = [];
    private VulkanTexture? _previousDepth;
    private VulkanTexture? _previousSurface;
    private Matrix4x4 _viewProjection;
    private bool _hasViewProjection;
    private bool _hasHistory;
    private int _frame;

    /// <summary>
    /// Gets a value indicating whether the depth prepass is capturing draws.
    /// </summary>
    public bool IsCapturing { get; private set; }

    /// <summary>
    /// Gets the view-projection matrix of the previous frame.
    /// </summary>
    public Matrix4x4 PreviousViewProjection { get; private set; }

    /// <summary>
    /// Gets the denoised diffuse lighting from the last trace.
    /// </summary>
    public VulkanTexture? DiffuseTexture { get; private set; }

    /// <summary>
    /// Gets the denoised reflections from the last trace.
    /// </summary>
    public VulkanTexture? SpecularTexture { get; private set; }

    /// <summary>
    /// Gets the denoised environment light visibility from the last trace.
    /// </summary>
    public VulkanTexture? ShadowTexture { get; private set; }

    /// <summary>
    /// Initializes a new instance of the <see cref="VulkanRayTracer"/> class.
    /// </summary>
    /// <param name="device">The graphics device, which must support ray tracing.</param>
    public VulkanRayTracer(VulkanGraphicsDevice device)
    {
        _device					= device;
        _accelerationStructure	= device.Context.AccelerationStructure ?? throw new InvalidOperationException("The GPU does not support ray tracing.");
        _scratchAlignment		= GetScratchAlignment();
        _setLayout				= CreateSetLayout();
        _pipelineLayout			= CreatePipelineLayout();
        _descriptorPool			= CreateDescriptorPool();
        _tracePipeline			= CreatePipeline("RayTrace");
        _temporalPipeline		= CreatePipeline("RayTemporal");
        _spatialPipeline		= CreatePipeline("RaySpatial");
    }

    /// <summary>
    /// Starts capturing the draws of the depth prepass.
    /// </summary>
    /// <param name="viewProjection">The view-projection matrix of this frame.</param>
    public void BeginCapture(Matrix4x4 viewProjection)
    {
        PreviousViewProjection	= _hasViewProjection ? _viewProjection : viewProjection;
        _viewProjection			= viewProjection;
        _hasViewProjection		= true;
        IsCapturing				= true;

        _drawCounts.Clear();
        _frameCaptures.Clear();
        _pendingBuilds.Clear();
        _textures.Clear();
        _textureIndices.Clear();
    }

    /// <summary>
    /// Gets the capture for an indexed draw of the depth prepass and records its shading data.
    /// </summary>
    /// <param name="pipeline">The pipeline the draw uses.</param>
    /// <param name="positions">The position buffer.</param>
    /// <param name="positionStride">The position stride in bytes.</param>
    /// <param name="indices">The index buffer.</param>
    /// <param name="indexCount">The number of indices drawn.</param>
    /// <param name="startIndex">The first index drawn.</param>
    /// <param name="baseVertex">The base vertex.</param>
    /// <param name="textures">The textures bound for this draw.</param>
    /// <returns>The capture to write this frame.</returns>
    public VulkanRayTracingCapture Capture(VulkanPipelineState pipeline, VulkanBuffer positions, int positionStride, VulkanBuffer indices, int indexCount, int startIndex, int baseVertex, ReadOnlySpan<VulkanTexture?> textures)
    {
        VulkanRayTracingCaptureKey key = new(positions, indices, indices.Revision, startIndex, indexCount, baseVertex, 0);

        int occurrence		= _drawCounts.GetValueOrDefault(key);
        _drawCounts[key]	= occurrence + 1;
        key					= key with { Occurrence = occurrence };

        if (!_captures.TryGetValue(key, out VulkanRayTracingCapture? capture))
        {
            capture = new VulkanRayTracingCapture(_device, _accelerationStructure, positions.SizeBytes / positionStride)
            {
                IndexBuffer	= indices,
                StartIndex	= startIndex,
                IndexCount	= indexCount,
                BaseVertex	= baseVertex,
            };

            _captures.Add(key, capture);
        }

        if (capture.Advance(pipeline, positions.Revision))
        {
            _pendingBuilds.Add(capture);
        }

        capture.Instance = CreateInstance(pipeline, capture, textures);
        _frameCaptures.Add(capture);
        return capture;
    }

    /// <summary>
    /// Builds the acceleration structures from this frame's captures, traces the lighting and denoises it.
    /// </summary>
    /// <param name="commandBuffer">The command buffer, outside any render pass.</param>
    /// <param name="depth">The depth prepass depth.</param>
    /// <param name="surface">The depth prepass surface data.</param>
    /// <param name="cameraPosition">The camera position.</param>
    /// <param name="denoisePasses">The number of spatial denoise passes.</param>
    /// <param name="lightDirections">The direct light directions and intensities.</param>
    /// <param name="lightColors">The direct light colors.</param>
    /// <param name="lightCount">The number of direct lights.</param>
    /// <param name="environmentLightDirections">The environment light directions and angular radii.</param>
    /// <param name="environmentLightPowers">The environment light powers.</param>
    /// <param name="environmentLightCount">The number of environment lights.</param>
    /// <param name="environmentMap">The environment map, or <see langword="null"/> for the studio environment.</param>
    /// <param name="environmentMipLevels">The environment map mip count.</param>
    /// <param name="environmentIntensity">The environment intensity.</param>
    public void Trace(CommandBuffer commandBuffer, VulkanTexture depth, VulkanTexture surface, Vector3 cameraPosition, int denoisePasses, ReadOnlySpan<Vector4> lightDirections, ReadOnlySpan<Vector3> lightColors, int lightCount, ReadOnlySpan<Vector4> environmentLightDirections, ReadOnlySpan<Vector3> environmentLightPowers, int environmentLightCount, VulkanTexture? environmentMap, int environmentMipLevels, float environmentIntensity)
    {
        IsCapturing = false;
        _frame++;

        RemoveStaleCaptures();
        EnsureTargets(depth.Width, depth.Height);
        Barrier(commandBuffer);
        BuildBottomLevel(commandBuffer);
        Barrier(commandBuffer);
        BuildTopLevel(commandBuffer);
        Barrier(commandBuffer);

        Matrix4x4.Invert(_viewProjection, out Matrix4x4 inverseViewProjection);

        Span<byte> parameters = _parameters;
        Span<Vector4> vectors = MemoryMarshal.Cast<byte, Vector4>(parameters);
        Span<int> integers = MemoryMarshal.Cast<byte, int>(parameters);

        MemoryMarshal.Write(parameters, inverseViewProjection);
        MemoryMarshal.Write(parameters[64..], PreviousViewProjection);
        vectors[8] = new Vector4(cameraPosition, 1.0f);

        for (int i = 0; i < MaxLights; i++)
        {
            vectors[9 + i]	= environmentLightDirections[i];
            vectors[13 + i]	= new Vector4(environmentLightPowers[i], 0.0f);
            vectors[17 + i]	= lightDirections[i];
            vectors[21 + i]	= new Vector4(lightColors[i], 0.0f);
        }

        integers[100]	= environmentLightCount;
        integers[101]	= lightCount;
        integers[102]	= environmentMap == null ? 0 : 1;
        integers[103]	= _frame;
        vectors[26]		= new Vector4(environmentMipLevels, environmentIntensity, 0.0f, 0.0f);
        integers[108]	= depth.Width;
        integers[109]	= depth.Height;
        integers[110]	= _hasHistory ? 1 : 0;

        _device.Context.Vk.ResetDescriptorPool(_device.Context.Device, _descriptorPool, 0);

        int groupsX = (depth.Width + GroupSize - 1) / GroupSize;
        int groupsY = (depth.Height + GroupSize - 1) / GroupSize;
        VulkanTexture environment = environmentMap ?? _history[0];

        Dispatch(commandBuffer, _tracePipeline, 0, depth, surface, 4, [environment], _noisy, groupsX, groupsY, true);
        Dispatch(commandBuffer, _temporalPipeline, 0, depth, surface, 9, [.. _noisy, .. _history, _previousDepth!, _previousSurface!], _accumulated, groupsX, groupsY, false);

        VulkanTexture[] input = _accumulated;
        VulkanTexture[] output = _filtered;

        for (int i = 0; i < denoisePasses; i++)
        {
            Dispatch(commandBuffer, _spatialPipeline, 1 << i, depth, surface, 9, input, output, groupsX, groupsY, false);
            input	= output;
            output	= ReferenceEquals(output, _filtered) ? _filteredSwap : _filtered;
        }

        DiffuseTexture	= input[0];
        SpecularTexture	= input[1];
        ShadowTexture	= input[2];

        CopyTexture(commandBuffer, depth, _previousDepth!);
        CopyTexture(commandBuffer, surface, _previousSurface!);
        (_accumulated, _history) = (_history, _accumulated);
        _hasHistory = true;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        Vk vk = _device.Context.Vk;
        Device device = _device.Context.Device;

        foreach (VulkanRayTracingCapture capture in _captures.Values)
        {
            capture.Dispose();
        }

        ReleaseTargets();
        DestroyTlas();
        DestroyScratch();
        _tlasInstances?.Dispose();
        _instances?.Dispose();

        vk.DestroyPipeline(device, _tracePipeline, null);
        vk.DestroyPipeline(device, _temporalPipeline, null);
        vk.DestroyPipeline(device, _spatialPipeline, null);
        vk.DestroyDescriptorPool(device, _descriptorPool, null);
        vk.DestroyPipelineLayout(device, _pipelineLayout, null);
        vk.DestroyDescriptorSetLayout(device, _setLayout, null);
    }

    private VulkanRayTracingInstance CreateInstance(VulkanPipelineState pipeline, VulkanRayTracingCapture capture, ReadOnlySpan<VulkanTexture?> textures)
    {
        pipeline.TryGetUniform("BaseColor", out Vector4 baseColor);
        pipeline.TryGetUniform("EmissiveColor", out Vector4 emissive);
        pipeline.TryGetUniform("TextureTiling", out Vector2 tiling);
        pipeline.TryGetUniform("UVLayerCount", out int uvLayers);
        pipeline.TryGetUniform("HasDiffuseMap", out int hasDiffuseMap);
        pipeline.TryGetUniform("HasEmissiveMap", out int hasEmissiveMap);
        pipeline.TryGetUniform("EmissiveMapTransform", out Matrix4x4 emissiveTransform);
        pipeline.TryGetUniform("EmissiveMapBias", out Vector4 emissiveBias);
        pipeline.TryGetUniform("EmissiveMapDecodeSrgb", out int emissiveDecodeSrgb);
        pipeline.TryGetUniform("DiffuseMapTransform", out Matrix4x4 diffuseTransform);
        pipeline.TryGetUniform("DiffuseMapBias", out Vector4 diffuseBias);
        pipeline.TryGetUniform("DiffuseMapDecodeSrgb", out int decodeSrgb);

        if (!pipeline.HasUniform("BaseColor"))
        {
            baseColor = Vector4.One;
        }

        return new VulkanRayTracingInstance
        {
            DiffuseTransform	= diffuseTransform,
            DiffuseBias			= diffuseBias,
            BaseColor			= baseColor,
            Emissive			= emissive,
            EmissiveTransform	= emissiveTransform,
            EmissiveBias		= emissiveBias,
            EmissiveDecodeSrgb	= (uint)emissiveDecodeSrgb,
            EmissiveIndex		= uvLayers > 0 && hasEmissiveMap != 0 ? GetTextureIndex(pipeline, textures, "EmissiveMap") : -1,
            Tiling				= tiling,
            Vertices			= capture.VertexAddress,
            Indices				= _device.GetBufferAddress(capture.IndexBuffer.Handle),
            FirstIndex			= (uint)capture.StartIndex,
            IndexIs16			= capture.IndexBuffer.ElementType is GpuBufferElementType.UInt8 or GpuBufferElementType.UInt16 ? 1u : 0u,
            TextureIndex		= uvLayers > 0 && hasDiffuseMap != 0 ? GetTextureIndex(pipeline, textures, "DiffuseMap") : -1,
            DecodeSrgb			= (uint)decodeSrgb,
        };
    }

    private int GetTextureIndex(VulkanPipelineState pipeline, ReadOnlySpan<VulkanTexture?> textures, string name)
    {
        VulkanSamplerBinding? sampler = pipeline.Samplers.Find(binding => binding.Name == name);

        if (sampler == null || (uint)sampler.Slot >= textures.Length || textures[sampler.Slot] is not VulkanTexture texture)
        {
            return -1;
        }

        if (_textureIndices.TryGetValue(texture, out int index))
        {
            return index;
        }

        if (_textures.Count == MaxTextures)
        {
            return -1;
        }

        _textureIndices.Add(texture, _textures.Count);
        _textures.Add(texture);
        return _textures.Count - 1;
    }

    private void RemoveStaleCaptures()
    {
        foreach ((VulkanRayTracingCaptureKey key, VulkanRayTracingCapture capture) in _captures)
        {
            if (key.Occurrence >= _drawCounts.GetValueOrDefault(key with { Occurrence = 0 }))
            {
                capture.Dispose();
                _captures.Remove(key);
            }
        }
    }

    private void BuildBottomLevel(CommandBuffer commandBuffer)
    {
        int count = _pendingBuilds.Count;

        if (count == 0)
        {
            return;
        }

        AccelerationStructureGeometryKHR[] geometries = new AccelerationStructureGeometryKHR[count];
        AccelerationStructureBuildGeometryInfoKHR[] infos = new AccelerationStructureBuildGeometryInfoKHR[count];
        AccelerationStructureBuildRangeInfoKHR[] ranges = new AccelerationStructureBuildRangeInfoKHR[count];
        ulong[] scratchOffsets = new ulong[count];
        ulong scratchSize = 0;

        fixed (AccelerationStructureGeometryKHR* geometryPointer = geometries)
        {
            for (int i = 0; i < count; i++)
            {
                VulkanRayTracingCapture capture = _pendingBuilds[i];
                uint primitiveCount = (uint)(capture.IndexCount / 3);

                geometries[i]	= capture.CreateGeometry();
                ranges[i]		= new AccelerationStructureBuildRangeInfoKHR(primitiveCount, 0, 0, 0);
                infos[i]		= new AccelerationStructureBuildGeometryInfoKHR
                {
                    SType			= StructureType.AccelerationStructureBuildGeometryInfoKhr,
                    Type			= AccelerationStructureTypeKHR.BottomLevelKhr,
                    Flags			= BuildAccelerationStructureFlagsKHR.AllowUpdateBitKhr | BuildAccelerationStructureFlagsKHR.PreferFastTraceBitKhr,
                    Mode			= capture.IsBuilt ? BuildAccelerationStructureModeKHR.UpdateKhr : BuildAccelerationStructureModeKHR.BuildKhr,
                    GeometryCount	= 1,
                    PGeometries		= &geometryPointer[i],
                };

                _accelerationStructure.GetAccelerationStructureBuildSizes(_device.Context.Device, AccelerationStructureBuildTypeKHR.DeviceKhr, in infos[i], &primitiveCount, out AccelerationStructureBuildSizesInfoKHR sizes);
                capture.EnsureBlas(sizes.AccelerationStructureSize);

                infos[i].SrcAccelerationStructure	= capture.IsBuilt ? capture.Blas : default;
                infos[i].DstAccelerationStructure	= capture.Blas;
                scratchOffsets[i]					= scratchSize;
                scratchSize							+= AlignScratch(capture.IsBuilt ? sizes.UpdateScratchSize : sizes.BuildScratchSize);
            }

            ulong scratchAddress = EnsureScratch(scratchSize);
            AccelerationStructureBuildRangeInfoKHR*[] rangePointers = new AccelerationStructureBuildRangeInfoKHR*[count];

            fixed (AccelerationStructureBuildRangeInfoKHR* rangePointer = ranges)
            fixed (AccelerationStructureBuildRangeInfoKHR** rangePointerArray = rangePointers)
            fixed (AccelerationStructureBuildGeometryInfoKHR* infoPointer = infos)
            {
                for (int i = 0; i < count; i++)
                {
                    infos[i].ScratchData	= new DeviceOrHostAddressKHR { DeviceAddress = scratchAddress + scratchOffsets[i] };
                    rangePointers[i]		= &rangePointer[i];
                }

                _accelerationStructure.CmdBuildAccelerationStructures(commandBuffer, (uint)count, infoPointer, rangePointerArray);
            }
        }

        foreach (VulkanRayTracingCapture capture in _pendingBuilds)
        {
            capture.MarkBuilt();
        }
    }

    private void BuildTopLevel(CommandBuffer commandBuffer)
    {
        int count = _frameCaptures.Count;

        _tlasInstances	= EnsureHostBuffer(_tlasInstances, Math.Max(1, count) * TlasInstanceSize, BufferUsageFlags.AccelerationStructureBuildInputReadOnlyBitKhr | BufferUsageFlags.ShaderDeviceAddressBit);
        _instances		= EnsureHostBuffer(_instances, Math.Max(1, count) * sizeof(VulkanRayTracingInstance), BufferUsageFlags.StorageBufferBit);

        Span<uint> tlasInstances = new(_tlasInstances.Pointer, count * TlasInstanceSize / sizeof(uint));
        Span<VulkanRayTracingInstance> instances = new(_instances.Pointer, count);

        for (int i = 0; i < count; i++)
        {
            Span<uint> instance = tlasInstances.Slice(i * TlasInstanceSize / sizeof(uint), TlasInstanceSize / sizeof(uint));
            instance.Clear();
            instance[0]		= BitConverter.SingleToUInt32Bits(1.0f);
            instance[5]		= BitConverter.SingleToUInt32Bits(1.0f);
            instance[10]	= BitConverter.SingleToUInt32Bits(1.0f);
            instance[12]	= (uint)i | (0xFFu << 24);
            instance[13]	= (uint)GeometryInstanceFlagsKHR.TriangleFacingCullDisableBitKhr << 24;
            MemoryMarshal.Write(MemoryMarshal.AsBytes(instance[14..]), _frameCaptures[i].BlasAddress);
            instances[i] = _frameCaptures[i].Instance;
        }

        AccelerationStructureGeometryKHR geometry = new()
        {
            SType			= StructureType.AccelerationStructureGeometryKhr,
            GeometryType	= GeometryTypeKHR.InstancesKhr,
            Geometry		= new AccelerationStructureGeometryDataKHR
            {
                Instances = new AccelerationStructureGeometryInstancesDataKHR
                {
                    SType	= StructureType.AccelerationStructureGeometryInstancesDataKhr,
                    Data	= new DeviceOrHostAddressConstKHR { DeviceAddress = _device.GetBufferAddress(_tlasInstances.Handle) },
                },
            },
        };

        AccelerationStructureBuildGeometryInfoKHR info = new()
        {
            SType			= StructureType.AccelerationStructureBuildGeometryInfoKhr,
            Type			= AccelerationStructureTypeKHR.TopLevelKhr,
            Flags			= BuildAccelerationStructureFlagsKHR.PreferFastTraceBitKhr,
            Mode			= BuildAccelerationStructureModeKHR.BuildKhr,
            GeometryCount	= 1,
            PGeometries		= &geometry,
        };

        uint primitiveCount = (uint)count;
        _accelerationStructure.GetAccelerationStructureBuildSizes(_device.Context.Device, AccelerationStructureBuildTypeKHR.DeviceKhr, in info, &primitiveCount, out AccelerationStructureBuildSizesInfoKHR sizes);

        if (sizes.AccelerationStructureSize > _tlasSize)
        {
            DestroyTlas();
            _tlasSize	= sizes.AccelerationStructureSize * 2;
            _tlasBuffer	= _device.CreateRawBuffer((int)_tlasSize, BufferUsageFlags.AccelerationStructureStorageBitKhr | BufferUsageFlags.ShaderDeviceAddressBit, MemoryPropertyFlags.DeviceLocalBit, out _tlasAllocation);
            _tlas		= _device.CreateAccelerationStructure(_accelerationStructure, _tlasBuffer, _tlasSize, AccelerationStructureTypeKHR.TopLevelKhr);
        }

        AccelerationStructureBuildRangeInfoKHR range = new(primitiveCount, 0, 0, 0);
        AccelerationStructureBuildRangeInfoKHR* rangePointer = &range;

        info.DstAccelerationStructure	= _tlas;
        info.ScratchData				= new DeviceOrHostAddressKHR { DeviceAddress = EnsureScratch(sizes.BuildScratchSize) };

        _accelerationStructure.CmdBuildAccelerationStructures(commandBuffer, 1, &info, &rangePointer);
    }

    private void Dispatch(CommandBuffer commandBuffer, Pipeline pipeline, int step, VulkanTexture depth, VulkanTexture surface, int inputBinding, ReadOnlySpan<VulkanTexture> inputs, ReadOnlySpan<VulkanTexture> outputs, int groupsX, int groupsY, bool trace)
    {
        Vk vk = _device.Context.Vk;

        _device.Transition(commandBuffer, depth, ImageLayout.ShaderReadOnlyOptimal);
        _device.Transition(commandBuffer, surface, ImageLayout.ShaderReadOnlyOptimal);

        foreach (VulkanTexture input in inputs)
        {
            _device.Transition(commandBuffer, input, ImageLayout.ShaderReadOnlyOptimal);
        }

        foreach (VulkanTexture output in outputs)
        {
            _device.Transition(commandBuffer, output, ImageLayout.General);
        }

        uint textureCount = trace ? (uint)Math.Max(1, _textures.Count) : 1u;
        DescriptorSetLayout layout = _setLayout;
        DescriptorSetVariableDescriptorCountAllocateInfo variableCount = new()
        {
            SType				= StructureType.DescriptorSetVariableDescriptorCountAllocateInfo,
            DescriptorSetCount	= 1,
            PDescriptorCounts	= &textureCount,
        };

        DescriptorSetAllocateInfo allocateInfo = new()
        {
            SType				= StructureType.DescriptorSetAllocateInfo,
            PNext				= &variableCount,
            DescriptorPool		= _descriptorPool,
            DescriptorSetCount	= 1,
            PSetLayouts			= &layout,
        };

        VulkanContext.Check(vk.AllocateDescriptorSets(_device.Context.Device, in allocateInfo, out DescriptorSet set), "allocate a ray tracing descriptor set");

        List<WriteDescriptorSet> writes = [];
        int imageCount = 3 + inputs.Length + outputs.Length + (trace ? _textures.Count : 0);
        DescriptorImageInfo* images = stackalloc DescriptorImageInfo[imageCount];
        int image = 0;

        ulong uniformOffset = _device.WriteUniforms(_parameters, out Silk.NET.Vulkan.Buffer ring);
        DescriptorBufferInfo uniforms = new(ring, uniformOffset, ParametersSize);
        writes.Add(new WriteDescriptorSet(StructureType.WriteDescriptorSet, null, set, 0, 0, 1, DescriptorType.UniformBuffer, null, &uniforms));

        images[image] = new DescriptorImageInfo(_device.PointSampler, depth.View, ImageLayout.ShaderReadOnlyOptimal);
        writes.Add(new WriteDescriptorSet(StructureType.WriteDescriptorSet, null, set, 2, 0, 1, DescriptorType.CombinedImageSampler, &images[image++], null));
        images[image] = new DescriptorImageInfo(_device.PointSampler, surface.View, ImageLayout.ShaderReadOnlyOptimal);
        writes.Add(new WriteDescriptorSet(StructureType.WriteDescriptorSet, null, set, 3, 0, 1, DescriptorType.CombinedImageSampler, &images[image++], null));

        for (int i = 0; i < inputs.Length; i++)
        {
            Sampler sampler = trace ? _device.LinearSampler : _device.ClampSampler;

            if (inputs[i].IsDepth || ReferenceEquals(inputs[i], _previousSurface))
            {
                sampler = _device.PointSampler;
            }

            images[image] = new DescriptorImageInfo(sampler, inputs[i].View, ImageLayout.ShaderReadOnlyOptimal);
            writes.Add(new WriteDescriptorSet(StructureType.WriteDescriptorSet, null, set, (uint)(inputBinding + i), 0, 1, DescriptorType.CombinedImageSampler, &images[image++], null));
        }

        for (int i = 0; i < outputs.Length; i++)
        {
            images[image] = new DescriptorImageInfo(default, outputs[i].View, ImageLayout.General);
            writes.Add(new WriteDescriptorSet(StructureType.WriteDescriptorSet, null, set, (uint)(5 + i), 0, 1, DescriptorType.StorageImage, &images[image++], null));
        }

        AccelerationStructureKHR tlas = _tlas;
        WriteDescriptorSetAccelerationStructureKHR tlasWrite = new()
        {
            SType						= StructureType.WriteDescriptorSetAccelerationStructureKhr,
            AccelerationStructureCount	= 1,
            PAccelerationStructures		= &tlas,
        };

        DescriptorBufferInfo instances = new(_instances!.Handle, 0, Vk.WholeSize);

        if (trace)
        {
            writes.Add(new WriteDescriptorSet(StructureType.WriteDescriptorSet, &tlasWrite, set, 1, 0, 1, DescriptorType.AccelerationStructureKhr, null, null));
            writes.Add(new WriteDescriptorSet(StructureType.WriteDescriptorSet, null, set, 8, 0, 1, DescriptorType.StorageBuffer, null, &instances));

            for (int i = 0; i < _textures.Count; i++)
            {
                images[image] = new DescriptorImageInfo(_device.LinearSampler, _textures[i].View, ImageLayout.ShaderReadOnlyOptimal);
                writes.Add(new WriteDescriptorSet(StructureType.WriteDescriptorSet, null, set, TexturesBinding, (uint)i, 1, DescriptorType.CombinedImageSampler, &images[image++], null));
            }
        }

        WriteDescriptorSet[] writeArray = [.. writes];

        fixed (WriteDescriptorSet* writePointer = writeArray)
        {
            vk.UpdateDescriptorSets(_device.Context.Device, (uint)writeArray.Length, writePointer, 0, null);
        }

        vk.CmdBindPipeline(commandBuffer, PipelineBindPoint.Compute, pipeline);
        vk.CmdBindDescriptorSets(commandBuffer, PipelineBindPoint.Compute, _pipelineLayout, 0, 1, in set, 0, null);
        vk.CmdPushConstants(commandBuffer, _pipelineLayout, ShaderStageFlags.ComputeBit, 0, sizeof(int), &step);
        vk.CmdDispatch(commandBuffer, (uint)groupsX, (uint)groupsY, 1);
    }

    private void CopyTexture(CommandBuffer commandBuffer, VulkanTexture source, VulkanTexture destination)
    {
        _device.Transition(commandBuffer, source, ImageLayout.TransferSrcOptimal);
        _device.Transition(commandBuffer, destination, ImageLayout.TransferDstOptimal);

        ImageSubresourceLayers layers = new(source.Aspect, 0, 0, 1);
        ImageCopy region = new(layers, default, layers, default, new Extent3D((uint)source.Width, (uint)source.Height, 1));

        _device.Context.Vk.CmdCopyImage(commandBuffer, source.Image, ImageLayout.TransferSrcOptimal, destination.Image, ImageLayout.TransferDstOptimal, 1, in region);
    }

    private void EnsureTargets(int width, int height)
    {
        if (_previousDepth != null && _previousDepth.Width == width && _previousDepth.Height == height)
        {
            return;
        }

        ReleaseTargets();

        _noisy				= CreateTargets(width, height);
        _accumulated		= CreateTargets(width, height);
        _history			= CreateTargets(width, height);
        _filtered			= CreateTargets(width, height);
        _filteredSwap		= CreateTargets(width, height);
        _previousDepth		= (VulkanTexture)_device.CreateTexture(width, height, ImageFormat.D32Float, TextureUsage.DepthStencil | TextureUsage.Sampled);
        _previousSurface	= (VulkanTexture)_device.CreateTexture(width, height, ImageFormat.R32G32B32A32Float, TextureUsage.Sampled);
        _hasHistory			= false;
    }

    private VulkanTexture[] CreateTargets(int width, int height)
    {
        VulkanTexture[] targets = new VulkanTexture[3];

        for (int i = 0; i < targets.Length; i++)
        {
            targets[i] = (VulkanTexture)_device.CreateTexture(width, height, ImageFormat.R16G16B16A16Float, TextureUsage.Storage | TextureUsage.Sampled);
        }

        return targets;
    }

    private void ReleaseTargets()
    {
        foreach (VulkanTexture texture in (VulkanTexture[])[.. _noisy, .. _accumulated, .. _history, .. _filtered, .. _filteredSwap])
        {
            texture.Dispose();
        }

        _previousDepth?.Dispose();
        _previousSurface?.Dispose();
    }

    private ulong EnsureScratch(ulong size)
    {
        if (size > _scratchSize)
        {
            Silk.NET.Vulkan.Buffer scratch = _scratch;
            VulkanMemoryAllocation allocation = _scratchAllocation;
            bool hasScratch = _scratchSize > 0;

            _device.DestroyLater(() =>
            {
                if (hasScratch)
                {
                    _device.Context.Vk.DestroyBuffer(_device.Context.Device, scratch, null);
                    _device.Allocator.Free(allocation);
                }
            });

            _scratchSize	= size * 2;
            _scratch		= _device.CreateRawBuffer((int)_scratchSize, BufferUsageFlags.StorageBufferBit | BufferUsageFlags.ShaderDeviceAddressBit, MemoryPropertyFlags.DeviceLocalBit, out _scratchAllocation);
        }

        return (_device.GetBufferAddress(_scratch) + _scratchAlignment - 1) & ~(_scratchAlignment - 1);
    }

    private ulong AlignScratch(ulong size)
    {
        return (size + _scratchAlignment - 1) & ~(_scratchAlignment - 1);
    }

    private VulkanHostBuffer EnsureHostBuffer(VulkanHostBuffer? buffer, int size, BufferUsageFlags usage)
    {
        if (buffer != null && buffer.Size >= size)
        {
            return buffer;
        }

        buffer?.Dispose();
        return new VulkanHostBuffer(_device, size * 2, usage);
    }

    private void DestroyScratch()
    {
        if (_scratchSize == 0)
        {
            return;
        }

        _device.Context.Vk.DestroyBuffer(_device.Context.Device, _scratch, null);
        _device.Allocator.Free(_scratchAllocation);
        _scratchSize = 0;
    }

    private void DestroyTlas()
    {
        if (_tlasSize == 0)
        {
            return;
        }

        _accelerationStructure.DestroyAccelerationStructure(_device.Context.Device, _tlas, null);
        _device.Context.Vk.DestroyBuffer(_device.Context.Device, _tlasBuffer, null);
        _device.Allocator.Free(_tlasAllocation);
        _tlasSize = 0;
    }

    private void Barrier(CommandBuffer commandBuffer)
    {
        Silk.NET.Vulkan.MemoryBarrier barrier = new()
        {
            SType			= StructureType.MemoryBarrier,
            SrcAccessMask	= AccessFlags.MemoryWriteBit,
            DstAccessMask	= AccessFlags.MemoryReadBit | AccessFlags.MemoryWriteBit,
        };

        _device.Context.Vk.CmdPipelineBarrier(commandBuffer, PipelineStageFlags.AllCommandsBit, PipelineStageFlags.AllCommandsBit, 0, 1, &barrier, 0, null, 0, null);
    }

    private ulong GetScratchAlignment()
    {
        PhysicalDeviceAccelerationStructurePropertiesKHR accelerationProperties = new()
        {
            SType = StructureType.PhysicalDeviceAccelerationStructurePropertiesKhr,
        };

        PhysicalDeviceProperties2 properties = new()
        {
            SType	= StructureType.PhysicalDeviceProperties2,
            PNext	= &accelerationProperties,
        };

        _device.Context.Vk.GetPhysicalDeviceProperties2(_device.Context.PhysicalDevice, &properties);
        return Math.Max(accelerationProperties.MinAccelerationStructureScratchOffsetAlignment, 1u);
    }

    private DescriptorSetLayout CreateSetLayout()
    {
        List<DescriptorSetLayoutBinding> bindingList =
        [
            new(0, DescriptorType.UniformBuffer, 1, ShaderStageFlags.ComputeBit),
            new(1, DescriptorType.AccelerationStructureKhr, 1, ShaderStageFlags.ComputeBit),
            new(8, DescriptorType.StorageBuffer, 1, ShaderStageFlags.ComputeBit),
        ];

        for (uint binding = 2; binding <= 16; binding++)
        {
            if (binding != 8)
            {
                bindingList.Add(new(binding, binding is >= 5 and <= 7 ? DescriptorType.StorageImage : DescriptorType.CombinedImageSampler, 1, ShaderStageFlags.ComputeBit));
            }
        }

        bindingList.Add(new(TexturesBinding, DescriptorType.CombinedImageSampler, MaxTextures, ShaderStageFlags.ComputeBit));

        DescriptorSetLayoutBinding[] bindings = [.. bindingList];

        DescriptorBindingFlags* flags = stackalloc DescriptorBindingFlags[bindings.Length];

        for (int i = 0; i < bindings.Length; i++)
        {
            flags[i] = DescriptorBindingFlags.PartiallyBoundBit;
        }

        flags[bindings.Length - 1] |= DescriptorBindingFlags.VariableDescriptorCountBit;

        DescriptorSetLayoutBindingFlagsCreateInfo flagsInfo = new()
        {
            SType			= StructureType.DescriptorSetLayoutBindingFlagsCreateInfo,
            BindingCount	= (uint)bindings.Length,
            PBindingFlags	= flags,
        };

        fixed (DescriptorSetLayoutBinding* bindingPointer = bindings)
        {
            DescriptorSetLayoutCreateInfo createInfo = new()
            {
                SType			= StructureType.DescriptorSetLayoutCreateInfo,
                PNext			= &flagsInfo,
                BindingCount	= (uint)bindings.Length,
                PBindings		= bindingPointer,
            };

            VulkanContext.Check(_device.Context.Vk.CreateDescriptorSetLayout(_device.Context.Device, in createInfo, null, out DescriptorSetLayout layout), "create the ray tracing descriptor set layout");
            return layout;
        }
    }

    private PipelineLayout CreatePipelineLayout()
    {
        DescriptorSetLayout setLayout = _setLayout;
        PushConstantRange pushConstants = new(ShaderStageFlags.ComputeBit, 0, sizeof(int));

        PipelineLayoutCreateInfo createInfo = new()
        {
            SType					= StructureType.PipelineLayoutCreateInfo,
            SetLayoutCount			= 1,
            PSetLayouts				= &setLayout,
            PushConstantRangeCount	= 1,
            PPushConstantRanges		= &pushConstants,
        };

        VulkanContext.Check(_device.Context.Vk.CreatePipelineLayout(_device.Context.Device, in createInfo, null, out PipelineLayout layout), "create the ray tracing pipeline layout");
        return layout;
    }

    private DescriptorPool CreateDescriptorPool()
    {
        DescriptorPoolSize* sizes = stackalloc DescriptorPoolSize[]
        {
            new DescriptorPoolSize(DescriptorType.UniformBuffer, MaxDescriptorSets),
            new DescriptorPoolSize(DescriptorType.AccelerationStructureKhr, MaxDescriptorSets),
            new DescriptorPoolSize(DescriptorType.CombinedImageSampler, MaxDescriptorSets * 11 + MaxTextures),
            new DescriptorPoolSize(DescriptorType.StorageImage, MaxDescriptorSets * 3),
            new DescriptorPoolSize(DescriptorType.StorageBuffer, MaxDescriptorSets),
        };

        DescriptorPoolCreateInfo createInfo = new()
        {
            SType			= StructureType.DescriptorPoolCreateInfo,
            MaxSets			= MaxDescriptorSets,
            PoolSizeCount	= 5,
            PPoolSizes		= sizes,
        };

        VulkanContext.Check(_device.Context.Vk.CreateDescriptorPool(_device.Context.Device, in createInfo, null, out DescriptorPool pool), "create the ray tracing descriptor pool");
        return pool;
    }

    private Pipeline CreatePipeline(string name)
    {
        uint[] code = VulkanShaderCompiler.Compile(VulkanShaderSourceLoader.LoadComputeSource(name), ShaderStage.Compute, $"{name}/Compute.comp");
        Vk vk = _device.Context.Vk;
        ShaderModule module;

        fixed (uint* codePointer = code)
        {
            ShaderModuleCreateInfo moduleInfo = new()
            {
                SType		= StructureType.ShaderModuleCreateInfo,
                CodeSize	= (nuint)(code.Length * sizeof(uint)),
                PCode		= codePointer,
            };

            VulkanContext.Check(vk.CreateShaderModule(_device.Context.Device, in moduleInfo, null, out module), $"create the {name} shader module");
        }

        byte* entryPoint = (byte*)SilkMarshal.StringToPtr("main");

        try
        {
            ComputePipelineCreateInfo createInfo = new()
            {
                SType	= StructureType.ComputePipelineCreateInfo,
                Layout	= _pipelineLayout,
                Stage	= new PipelineShaderStageCreateInfo
                {
                    SType	= StructureType.PipelineShaderStageCreateInfo,
                    Stage	= ShaderStageFlags.ComputeBit,
                    Module	= module,
                    PName	= entryPoint,
                },
            };

            VulkanContext.Check(vk.CreateComputePipelines(_device.Context.Device, default, 1, in createInfo, null, out Pipeline pipeline), $"create the {name} pipeline");
            return pipeline;
        }
        finally
        {
            SilkMarshal.Free((nint)entryPoint);
            vk.DestroyShaderModule(_device.Context.Device, module, null);
        }
    }
}
