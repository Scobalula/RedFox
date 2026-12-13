using RedFox.Graphics3D.Rendering;
using RedFox.Imaging.Primitives;
using Silk.NET.Vulkan;
using System.Numerics;
using System.Runtime.InteropServices;

namespace RedFox.Graphics3D.Vulkan;

/// <summary>
/// Records renderer commands into a Vulkan command buffer, tracking state the way the renderer expects an immediate-mode API to.
/// </summary>
public sealed unsafe class VulkanCommandList : ICommandList, IRayTracingCommandList, IDisposable
{
    private const int MaxLights = 4;
    private const int MaxShadowMaps = 4;
    private const int MaxTextureSlots = 64;
    private const int MaxVertexInputs = 16;
    private const int EnvironmentMapSlot = 31;
    private const int ShadowMapSlot = 30;
    private const int GlobalTextureSlot = 29;
    private const int MaxGlobalTextures = 8;

    private readonly VulkanGraphicsDevice _device;
    private readonly CommandBuffer _commandBuffer;
    private readonly VulkanRayTracer? _rayTracer;
    private readonly VulkanTexture?[] _textureSlots = new VulkanTexture?[MaxTextureSlots];
    private readonly VulkanBuffer?[] _vertexInputs = new VulkanBuffer?[MaxVertexInputs];
    private readonly VulkanBuffer?[] _storageBuffers = new VulkanBuffer?[MaxVertexInputs];
    private readonly List<string> _globalTextureNames = [];
    private readonly List<VulkanTexture?> _globalTextures = [];
    private readonly Vector3[] _lightColors = new Vector3[MaxLights];
    private readonly Vector4[] _lightDirectionsAndIntensity = new Vector4[MaxLights];
    private readonly Vector4[] _environmentLightDirections = new Vector4[MaxLights];
    private readonly Vector3[] _environmentLightPowers = new Vector3[MaxLights];
    private readonly Matrix4x4[] _shadowMatrices = new Matrix4x4[MaxShadowMaps];
    private readonly Vector2[] _shadowFilterRadii = new Vector2[MaxShadowMaps];
    private VulkanPipelineState? _pipeline;
    private VulkanRenderTarget? _renderTarget;
    private VulkanRenderTarget? _activeTarget;
    private VulkanTexture? _shadowMap;
    private VulkanBuffer? _indexBuffer;
    private Rect2D _viewport;
    private bool _recording;
    private Vector3 _ambientColor;
    private Vector3 _fallbackLightColor = Vector3.One;
    private Vector3 _fallbackLightDirection = -Vector3.UnitY;
    private float _fallbackLightIntensity = 1.0f;
    private FaceWinding _frontFaceWinding = FaceWinding.Clockwise;
    private Matrix4x4 _sceneAxis = Matrix4x4.Identity;
    private bool _useViewBasedLighting;
    private bool _useFlatShading;
    private MaterialChannel _materialChannel;
    private VulkanTexture? _environmentMap;
    private int _environmentMipLevels;
    private float _environmentIntensity;
    private int _lightCount;
    private int _environmentLightCount;
    private int _shadowCount;
    private int _shadowFilterTaps;
    private float _shadowStrength;
    private int _shadowPassIndex = -1;
    private SkinningMode _skinningMode = SkinningMode.Linear;

    /// <inheritdoc />
    public ulong FrameIndex { get; private set; }

    /// <inheritdoc />
    public SkinningMode SkinningMode => _skinningMode;

    /// <summary>
    /// Gets the command buffer the list records into.
    /// </summary>
    public CommandBuffer CommandBuffer => _commandBuffer;

    /// <inheritdoc />
    public bool SupportsRayTracing => _rayTracer != null;

    /// <summary>
    /// Initializes a new instance of the <see cref="VulkanCommandList"/> class.
    /// </summary>
    /// <param name="device">The owning device.</param>
    /// <param name="commandBuffer">The command buffer to record into.</param>
    public VulkanCommandList(VulkanGraphicsDevice device, CommandBuffer commandBuffer)
    {
        _device			= device;
        _commandBuffer	= commandBuffer;
        _rayTracer		= device.Context.SupportsRayTracing ? new VulkanRayTracer(device) : null;
    }

    /// <inheritdoc />
    public void Reset()
    {
        FrameIndex = FrameIndex == ulong.MaxValue ? 1 : FrameIndex + 1;

        EnsureRecording();

        _pipeline				= null;
        _renderTarget			= null;
        _ambientColor			= Vector3.Zero;
        _fallbackLightDirection	= -Vector3.UnitY;
        _fallbackLightColor		= Vector3.One;
        _fallbackLightIntensity	= 1.0f;
        _frontFaceWinding		= FaceWinding.Clockwise;
        _lightCount				= 0;
        _environmentLightCount	= 0;
        _shadowCount			= 0;
        _shadowPassIndex		= -1;
        _sceneAxis				= Matrix4x4.Identity;
        _skinningMode			= SkinningMode.Linear;
        _useViewBasedLighting	= false;
        _useFlatShading			= false;
        _materialChannel		= MaterialChannel.Lit;
        _environmentMap			= null;

        Array.Clear(_textureSlots);
        Array.Clear(_storageBuffers);
        ClearVertexInputs();

        for (int i = 0; i < _globalTextures.Count; i++)
        {
            _globalTextures[i] = null;
        }
    }

    /// <summary>
    /// Finishes recording and returns the command buffer, or a default handle when nothing was recorded.
    /// </summary>
    /// <returns>The command buffer.</returns>
    public CommandBuffer End()
    {
        if (!_recording)
        {
            return default;
        }

        EndRendering();
        _device.Context.Vk.EndCommandBuffer(_commandBuffer);
        _recording = false;
        return _commandBuffer;
    }

    /// <inheritdoc />
    public void SetViewport(int width, int height) => SetViewport(0, 0, width, height);

    /// <inheritdoc />
    public void SetViewport(int x, int y, int width, int height)
    {
        _viewport = new Rect2D(new Offset2D(x, y), new Extent2D((uint)Math.Max(1, width), (uint)Math.Max(1, height)));
    }

    /// <inheritdoc />
    public void SetRenderTarget(IGpuRenderTarget? renderTarget)
    {
        _renderTarget = (VulkanRenderTarget?)renderTarget;
    }

    /// <inheritdoc />
    public void ClearRenderTarget(float red, float green, float blue, float alpha, float depth)
    {
        BeginRendering();

        VulkanRenderTarget target = _activeTarget!;
        ClearAttachment* attachments = stackalloc ClearAttachment[2];
        uint count = 0;

        if (target.ColorTexture != null)
        {
            attachments[count++] = new ClearAttachment(ImageAspectFlags.ColorBit, 0, new ClearValue(new ClearColorValue(red, green, blue, alpha)));
        }

        if (target.DepthTexture != null)
        {
            attachments[count++] = new ClearAttachment(ImageAspectFlags.DepthBit, 0, new ClearValue(depthStencil: new ClearDepthStencilValue(depth, 0)));
        }

        ClearRect rect = new(new Rect2D(default, new Extent2D((uint)target.Width, (uint)target.Height)), 0, 1);
        _device.Context.Vk.CmdClearAttachments(_commandBuffer, count, attachments, 1, in rect);
    }

    /// <inheritdoc />
    public void ResolveRenderTarget(IGpuRenderTarget source, IGpuRenderTarget? destination)
    {
        EnsureRecording();
        EndRendering();

        VulkanRenderTarget sourceTarget			= (VulkanRenderTarget)source;
        VulkanRenderTarget destinationTarget	= (VulkanRenderTarget?)destination ?? GetDefaultTarget();
        VulkanTexture sourceTexture				= sourceTarget.ColorTexture!;
        VulkanTexture destinationTexture		= destinationTarget.ColorTexture!;

        _device.Transition(_commandBuffer, sourceTexture, ImageLayout.TransferSrcOptimal);
        _device.Transition(_commandBuffer, destinationTexture, ImageLayout.TransferDstOptimal);

        ImageSubresourceLayers layers = new(ImageAspectFlags.ColorBit, 0, 0, 1);

        if (sourceTexture.SampleCount > 1)
        {
            ImageResolve region = new(layers, default, layers, default, new Extent3D((uint)sourceTexture.Width, (uint)sourceTexture.Height, 1));
            _device.Context.Vk.CmdResolveImage(_commandBuffer, sourceTexture.Image, ImageLayout.TransferSrcOptimal, destinationTexture.Image, ImageLayout.TransferDstOptimal, 1, in region);
        }
        else
        {
            ImageBlit blit = new()
            {
                SrcSubresource	= layers,
                DstSubresource	= layers,
            };

            blit.SrcOffsets[1] = new Offset3D(sourceTexture.Width, sourceTexture.Height, 1);
            blit.DstOffsets[1] = new Offset3D(destinationTexture.Width, destinationTexture.Height, 1);
            _device.Context.Vk.CmdBlitImage(_commandBuffer, sourceTexture.Image, ImageLayout.TransferSrcOptimal, destinationTexture.Image, ImageLayout.TransferDstOptimal, 1, in blit, Filter.Nearest);
        }

        _renderTarget = (VulkanRenderTarget?)destination;
    }

    /// <inheritdoc />
    public void SetPipelineState(IGpuPipelineState pipelineState)
    {
        VulkanPipelineState next = (VulkanPipelineState)pipelineState;

        if (ReferenceEquals(_pipeline, next))
        {
            return;
        }

        _pipeline = next;

        if (next.IsCompute)
        {
            SetInt("SkinningMode", (int)_skinningMode);
        }

        ApplySceneState();
    }

    /// <inheritdoc />
    public void SetSceneAxis(Matrix4x4 sceneAxis) => _sceneAxis = sceneAxis;

    /// <inheritdoc />
    public void SetFrontFaceWinding(FaceWinding faceWinding) => _frontFaceWinding = faceWinding;

    /// <inheritdoc />
    public void SetAmbientColor(Vector3 ambientColor)
    {
        _ambientColor = ambientColor;
        ApplySceneState();
    }

    /// <inheritdoc />
    public void SetUseViewBasedLighting(bool enabled)
    {
        _useViewBasedLighting = enabled;
        ApplySceneState();
    }

    /// <inheritdoc />
    public void SetUseFlatShading(bool enabled)
    {
        _useFlatShading = enabled;
        ApplySceneState();
    }

    /// <inheritdoc />
    public void SetMaterialChannel(MaterialChannel channel)
    {
        _materialChannel = channel;
        ApplySceneState();
    }

    /// <inheritdoc />
    public void SetEnvironmentMap(IGpuTexture? texture, int mipLevels, float intensity)
    {
        _environmentMap			= (VulkanTexture?)texture;
        _environmentMipLevels	= mipLevels;
        _environmentIntensity	= intensity;
        ApplySceneState();
    }

    /// <inheritdoc />
    public void SetGlobalTexture(string name, IGpuTexture? texture)
    {
        int index = _globalTextureNames.IndexOf(name);

        if (index < 0)
        {
            if (_globalTextureNames.Count == MaxGlobalTextures)
            {
                throw new InvalidOperationException($"No more than {MaxGlobalTextures} global textures can be set.");
            }

            index = _globalTextureNames.Count;
            _globalTextureNames.Add(name);
            _globalTextures.Add(null);
        }

        _globalTextures[index] = (VulkanTexture?)texture;
        ApplySceneState();
    }

    /// <inheritdoc />
    public void SetSkinningMode(SkinningMode skinningMode)
    {
        _skinningMode = skinningMode;

        if (_pipeline is { IsCompute: true })
        {
            SetInt("SkinningMode", (int)_skinningMode);
        }

        ApplySceneState();
    }

    /// <inheritdoc />
    public void ResetLights(Vector3 fallbackDirection, Vector3 fallbackColor, float fallbackIntensity)
    {
        _fallbackLightDirection	= fallbackDirection;
        _fallbackLightColor		= fallbackColor;
        _fallbackLightIntensity	= fallbackIntensity;
        _lightCount				= 0;
        _environmentLightCount	= 0;

        Array.Clear(_lightDirectionsAndIntensity);
        Array.Clear(_lightColors);
        Array.Clear(_environmentLightDirections);
        Array.Clear(_environmentLightPowers);
        ApplySceneState();
    }

    /// <inheritdoc />
    public void AppendLight(Vector3 direction, Vector3 color, float intensity)
    {
        if (_lightCount >= MaxLights)
        {
            return;
        }

        _lightDirectionsAndIntensity[_lightCount]	= new Vector4(TransformDirection(direction), intensity);
        _lightColors[_lightCount]					= color;
        _lightCount++;
        ApplySceneState();
    }

    /// <inheritdoc />
    public void AppendEnvironmentLight(Vector3 direction, Vector3 power, Vector2 halfAngles)
    {
        if (_environmentLightCount >= MaxLights)
        {
            return;
        }

        _environmentLightDirections[_environmentLightCount]	= new Vector4(direction, MathF.Sqrt(halfAngles.X * halfAngles.Y));
        _environmentLightPowers[_environmentLightCount]		= power;
        _environmentLightCount++;
        ApplySceneState();
    }

    /// <inheritdoc />
    public bool BeginShadowMap(int lightIndex, int mapSize, Matrix4x4 shadowMatrix, Vector2 filterRadius)
    {
        if (lightIndex >= _environmentLightCount || lightIndex >= MaxShadowMaps)
        {
            return false;
        }

        EnsureRecording();
        EndRendering();

        int layers = Math.Min(_environmentLightCount, MaxShadowMaps);

        if (_shadowMap == null || _shadowMap.Width != mapSize || _shadowMap.LayerCount < layers)
        {
            _shadowMap?.Dispose();
            _shadowMap = _device.CreateTextureArray(mapSize, mapSize, layers, ImageFormat.D32Float, TextureUsage.DepthStencil | TextureUsage.Sampled);
        }

        _textureSlots[ShadowMapSlot]		= null;
        _shadowMatrices[lightIndex]			= shadowMatrix;
        _shadowFilterRadii[lightIndex]		= filterRadius;
        _shadowPassIndex					= lightIndex;
        _pipeline							= null;
        _renderTarget						= new VulkanRenderTarget(null, 0, 0, _shadowMap, lightIndex);

        SetViewport(mapSize, mapSize);
        ClearRenderTarget(0.0f, 0.0f, 0.0f, 0.0f, 1.0f);
        return true;
    }

    /// <inheritdoc />
    public void EndShadowMaps(int shadowCount, int filterTaps, float strength)
    {
        EndRendering();

        _shadowPassIndex	= -1;
        _shadowCount		= shadowCount;
        _shadowFilterTaps	= filterTaps;
        _shadowStrength		= strength;
        _pipeline			= null;
    }

    /// <inheritdoc />
    public void BindBuffer(int slot, IGpuBuffer buffer)
    {
        VulkanBuffer vulkanBuffer = (VulkanBuffer)buffer;

        if (vulkanBuffer.Usage.HasFlag(BufferUsage.Sampled))
        {
            _textureSlots[slot] = vulkanBuffer.SampledTexture;
            return;
        }

        if (vulkanBuffer.Usage.HasFlag(BufferUsage.Index))
        {
            BindIndexBuffer(vulkanBuffer);
            return;
        }

        if (_pipeline == null)
        {
            return;
        }

        if (_pipeline.IsCompute)
        {
            _storageBuffers[slot] = vulkanBuffer;
            return;
        }

        if (vulkanBuffer.Usage.HasFlag(BufferUsage.Vertex) && slot < _pipeline.Attributes.Length)
        {
            _vertexInputs[slot] = vulkanBuffer;
        }
    }

    /// <inheritdoc />
    public void BindIndexBuffer(IGpuBuffer buffer)
    {
        _indexBuffer = (VulkanBuffer)buffer;
    }

    /// <inheritdoc />
    public void BindTexture(int slot, IGpuTexture texture)
    {
        _textureSlots[slot] = (VulkanTexture)texture;
    }

    /// <inheritdoc />
    public void SetUniformInt(string name, int value) => SetInt(name, value);

    /// <inheritdoc />
    public void SetUniformFloat(string name, float value) => SetValue(name, value);

    /// <inheritdoc />
    public void SetUniformVector2(string name, Vector2 value) => SetValue(name, value);

    /// <inheritdoc />
    public void SetUniformVector3(string name, Vector3 value) => SetValue(name, value);

    /// <inheritdoc />
    public void SetUniformVector4(string name, Vector4 value) => SetValue(name, value);

    /// <inheritdoc />
    public void SetUniformMatrix4x4(string name, Matrix4x4 value) => SetValue(name, value);

    /// <inheritdoc />
    public void Draw(int vertexCount, int startVertex)
    {
        if (PrepareDraw())
        {
            _device.Context.Vk.CmdDraw(_commandBuffer, (uint)vertexCount, 1, (uint)startVertex, 0);
        }

        ClearVertexInputs();
    }

    /// <inheritdoc />
    public void DrawIndexed(int indexCount, int startIndex, int baseVertex)
    {
        bool capture = _rayTracer is { IsCapturing: true } && TryCaptureRayTracingDraw(indexCount, startIndex, baseVertex);

        if (PrepareDraw())
        {
            IndexType indexType = _indexBuffer!.ElementType is GpuBufferElementType.UInt8 or GpuBufferElementType.UInt16 ? IndexType.Uint16 : IndexType.Uint32;

            _device.Context.Vk.CmdBindIndexBuffer(_commandBuffer, _indexBuffer.Handle, 0, indexType);
            _device.Context.Vk.CmdDrawIndexed(_commandBuffer, (uint)indexCount, 1, (uint)startIndex, baseVertex, 0);
        }

        if (capture)
        {
            _storageBuffers[0] = null;
            _storageBuffers[1] = null;
            SetInt("CaptureVertices", 0);
            SetInt("HasPreviousVertices", 0);
        }

        ClearVertexInputs();
    }

    /// <inheritdoc />
    public void Dispatch(int groupCountX, int groupCountY, int groupCountZ)
    {
        if (_pipeline is not { IsCompute: true } pipeline)
        {
            throw new InvalidOperationException("A compute pipeline state must be bound before dispatch.");
        }

        EnsureRecording();
        EndRendering();

        DescriptorSet set = WriteDescriptorSet(pipeline);
        Vk vk = _device.Context.Vk;

        vk.CmdBindPipeline(_commandBuffer, PipelineBindPoint.Compute, pipeline.GetPipeline(default));
        vk.CmdBindDescriptorSets(_commandBuffer, PipelineBindPoint.Compute, pipeline.Layout, 0, 1, in set, 0, null);
        vk.CmdDispatch(_commandBuffer, (uint)groupCountX, (uint)groupCountY, (uint)groupCountZ);
    }

    /// <inheritdoc />
    public void MemoryBarrier()
    {
        EnsureRecording();
        EndRendering();

        Silk.NET.Vulkan.MemoryBarrier barrier = new()
        {
            SType			= StructureType.MemoryBarrier,
            SrcAccessMask	= AccessFlags.MemoryWriteBit,
            DstAccessMask	= AccessFlags.MemoryReadBit | AccessFlags.MemoryWriteBit,
        };

        _device.Context.Vk.CmdPipelineBarrier(_commandBuffer, PipelineStageFlags.AllCommandsBit, PipelineStageFlags.AllCommandsBit, 0, 1, in barrier, 0, null, 0, null);
    }

    /// <inheritdoc />
    public void PushDebugGroup(string name)
    {
    }

    /// <inheritdoc />
    public void PopDebugGroup()
    {
    }

    /// <inheritdoc />
    public void BeginRayTracingCapture(Matrix4x4 viewProjection)
    {
        _rayTracer!.BeginCapture(viewProjection);
        _pipeline = null;
    }

    /// <inheritdoc />
    public void TraceLighting(IGpuTexture depthTexture, IGpuTexture surfaceTexture, Vector3 cameraPosition, RayTracingQuality quality)
    {
        int denoisePasses = quality switch
        {
            RayTracingQuality.Low		=> 2,
            RayTracingQuality.Medium	=> 3,
            _							=> 4,
        };

        EnsureRecording();
        EndRendering();

        int lightCount = ApplyFallbackLight();
        _rayTracer!.Trace(_commandBuffer, (VulkanTexture)depthTexture, (VulkanTexture)surfaceTexture, cameraPosition, denoisePasses, _lightDirectionsAndIntensity, _lightColors, lightCount, _environmentLightDirections, _environmentLightPowers, _environmentLightCount, _environmentMap, _environmentMipLevels, _environmentIntensity);
        _pipeline = null;

        SetGlobalTexture("RayTracedDiffuseMap", _rayTracer.DiffuseTexture);
        SetGlobalTexture("RayTracedSpecularMap", _rayTracer.SpecularTexture);
        SetGlobalTexture("RayTracedShadowMap", _rayTracer.ShadowTexture);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _rayTracer?.Dispose();
        _shadowMap?.Dispose();
        _device.Context.Vk.FreeCommandBuffers(_device.Context.Device, _device.Context.CommandPool, 1, in _commandBuffer);
    }

    private void EnsureRecording()
    {
        if (_recording)
        {
            return;
        }

        CommandBufferBeginInfo beginInfo = new()
        {
            SType	= StructureType.CommandBufferBeginInfo,
            Flags	= CommandBufferUsageFlags.OneTimeSubmitBit,
        };

        _device.Context.Vk.BeginCommandBuffer(_commandBuffer, in beginInfo);
        _recording = true;
    }

    private VulkanRenderTarget GetDefaultTarget()
    {
        return _device.DefaultRenderTarget ?? throw new InvalidOperationException("The Vulkan device has no default render target. The host must call SetDefaultRenderTarget before rendering.");
    }

    private void BeginRendering()
    {
        EnsureRecording();

        VulkanRenderTarget target = _renderTarget ?? GetDefaultTarget();

        if (ReferenceEquals(_activeTarget, target))
        {
            return;
        }

        EndRendering();

        Vk vk = _device.Context.Vk;
        RenderingAttachmentInfo color = default;
        RenderingAttachmentInfo depth = default;

        if (target.ColorTexture != null)
        {
            _device.Transition(_commandBuffer, target.ColorTexture, ImageLayout.ColorAttachmentOptimal);

            color = new RenderingAttachmentInfo
            {
                SType		= StructureType.RenderingAttachmentInfo,
                ImageView	= target.ColorTexture.GetAttachmentView(target.ColorMipLevel, target.ColorLayer),
                ImageLayout	= ImageLayout.ColorAttachmentOptimal,
                LoadOp		= AttachmentLoadOp.Load,
                StoreOp		= AttachmentStoreOp.Store,
            };
        }

        if (target.DepthTexture != null)
        {
            _device.Transition(_commandBuffer, target.DepthTexture, ImageLayout.DepthAttachmentOptimal);

            depth = new RenderingAttachmentInfo
            {
                SType		= StructureType.RenderingAttachmentInfo,
                ImageView	= target.DepthTexture.GetAttachmentView(0, target.DepthLayer),
                ImageLayout	= ImageLayout.DepthAttachmentOptimal,
                LoadOp		= AttachmentLoadOp.Load,
                StoreOp		= AttachmentStoreOp.Store,
            };
        }

        RenderingInfo renderingInfo = new()
        {
            SType					= StructureType.RenderingInfo,
            RenderArea				= new Rect2D(default, new Extent2D((uint)target.Width, (uint)target.Height)),
            LayerCount				= 1,
            ColorAttachmentCount	= target.ColorTexture != null ? 1u : 0u,
            PColorAttachments		= &color,
            PDepthAttachment		= target.DepthTexture != null ? &depth : null,
        };

        vk.CmdBeginRendering(_commandBuffer, in renderingInfo);
        _activeTarget = target;
    }

    private void EndRendering()
    {
        if (_activeTarget == null)
        {
            return;
        }

        _device.Context.Vk.CmdEndRendering(_commandBuffer);
        _activeTarget = null;
    }

    private bool PrepareDraw()
    {
        if (_pipeline is not { IsCompute: false } pipeline)
        {
            throw new InvalidOperationException("A graphics pipeline state must be bound before drawing.");
        }

        if (_shadowPassIndex >= 0 && (pipeline.BlendEnabled || !pipeline.HasUniform("ShadowPass")))
        {
            return false;
        }

        EnsureRecording();
        PrepareTextures(pipeline);
        BeginRendering();

        VulkanRenderTarget target	= _activeTarget!;
        Format colorFormat			= target.ColorTexture?.VulkanFormat ?? Format.Undefined;
        Format depthFormat			= target.DepthTexture?.VulkanFormat ?? Format.Undefined;
        VulkanPipelineKey key		= new(colorFormat, depthFormat, target.SampleCount, _frontFaceWinding == FaceWinding.CounterClockwise, _shadowPassIndex >= 0);

        Vk vk = _device.Context.Vk;
        DescriptorSet set = WriteDescriptorSet(pipeline);

        vk.CmdBindPipeline(_commandBuffer, PipelineBindPoint.Graphics, pipeline.GetPipeline(key));
        vk.CmdBindDescriptorSets(_commandBuffer, PipelineBindPoint.Graphics, pipeline.Layout, 0, 1, in set, 0, null);

        Viewport viewport = new(_viewport.Offset.X, _viewport.Offset.Y, _viewport.Extent.Width, _viewport.Extent.Height, 0.0f, 1.0f);
        Rect2D scissor = _viewport;

        vk.CmdSetViewport(_commandBuffer, 0, 1, in viewport);
        vk.CmdSetScissor(_commandBuffer, 0, 1, in scissor);

        ReadOnlySpan<VertexAttribute> attributes = pipeline.Attributes;

        for (int slot = 0; slot < attributes.Length; slot++)
        {
            if (!pipeline.ReadsVertexInput(slot))
            {
                continue;
            }

            VulkanBuffer buffer = _vertexInputs[slot] ?? _device.ZeroVertexBuffer;
            Silk.NET.Vulkan.Buffer handle = buffer.Handle;
            ulong offset = 0;
            ulong stride = _vertexInputs[slot] == null ? 0u : (ulong)attributes[slot].StrideBytes;

            vk.CmdBindVertexBuffers2(_commandBuffer, (uint)slot, 1, &handle, &offset, null, &stride);
        }

        return true;
    }

    private void PrepareTextures(VulkanPipelineState pipeline)
    {
        foreach (VulkanSamplerBinding sampler in pipeline.Samplers)
        {
            VulkanTexture texture = GetSamplerTexture(sampler);

            if (texture.Layout != ImageLayout.ShaderReadOnlyOptimal)
            {
                EndRendering();
                _device.Transition(_commandBuffer, texture, ImageLayout.ShaderReadOnlyOptimal);
            }
        }
    }

    private VulkanTexture GetSamplerTexture(VulkanSamplerBinding sampler)
    {
        VulkanTexture? texture	= sampler.Slot is >= 0 and < MaxTextureSlots ? _textureSlots[sampler.Slot] : null;
        VulkanImageType imageType	= sampler.ImageType;

        if (texture == null || texture.IsDisposed || texture.SampleCount > 1)
        {
            return _device.GetDummyTexture(imageType);
        }

        bool isCube		= texture.LayerCount == 6 && imageType.Dimension == 3;
        bool isArray	= imageType.IsArrayed && ReferenceEquals(texture, _shadowMap);
        bool is2D		= imageType.Dimension == 1 && !imageType.IsArrayed && texture.LayerCount == 1;
        bool matches	= (isCube || isArray || is2D) && (texture.IsDepth || !imageType.IsDepth);

        return matches ? texture : _device.GetDummyTexture(imageType);
    }

    private DescriptorSet WriteDescriptorSet(VulkanPipelineState pipeline)
    {
        DescriptorSet set = _device.AllocateDescriptorSet(pipeline.SetLayout);
        int writeCount = pipeline.UniformBlocks.Count + pipeline.Samplers.Count + pipeline.StorageBuffers.Count;
        WriteDescriptorSet* writes = stackalloc WriteDescriptorSet[Math.Max(1, writeCount)];
        DescriptorBufferInfo* bufferInfos = stackalloc DescriptorBufferInfo[Math.Max(1, pipeline.UniformBlocks.Count + pipeline.StorageBuffers.Count)];
        DescriptorImageInfo* imageInfos = stackalloc DescriptorImageInfo[Math.Max(1, pipeline.Samplers.Count)];
        int write = 0;
        int bufferIndex = 0;

        foreach (VulkanUniformBlock block in pipeline.UniformBlocks)
        {
            ulong offset = _device.WriteUniforms(block.Data, out Silk.NET.Vulkan.Buffer ring);

            bufferInfos[bufferIndex] = new DescriptorBufferInfo(ring, offset, (ulong)Math.Max(16, block.Data.Length));
            writes[write++] = new WriteDescriptorSet(StructureType.WriteDescriptorSet, null, set, (uint)block.Binding, 0, 1, DescriptorType.UniformBuffer, null, &bufferInfos[bufferIndex++]);
        }

        for (int i = 0; i < pipeline.Samplers.Count; i++)
        {
            VulkanSamplerBinding sampler = pipeline.Samplers[i];
            VulkanTexture texture = GetSamplerTexture(sampler);

            imageInfos[i] = new DescriptorImageInfo(GetSampler(texture, sampler.ImageType), texture.View, ImageLayout.ShaderReadOnlyOptimal);
            writes[write++] = new WriteDescriptorSet(StructureType.WriteDescriptorSet, null, set, (uint)sampler.Binding, 0, 1, DescriptorType.CombinedImageSampler, &imageInfos[i], null);
        }

        foreach ((int slot, int binding) in pipeline.StorageBuffers)
        {
            VulkanBuffer? buffer = _storageBuffers[slot];

            if (buffer == null && pipeline.IsCompute)
            {
                throw new InvalidOperationException($"Compute storage buffer slot {slot} has no buffer bound.");
            }

            buffer ??= _device.ZeroVertexBuffer;

            bufferInfos[bufferIndex] = new DescriptorBufferInfo(buffer.Handle, 0, Vk.WholeSize);
            writes[write++] = new WriteDescriptorSet(StructureType.WriteDescriptorSet, null, set, (uint)binding, 0, 1, DescriptorType.StorageBuffer, null, &bufferInfos[bufferIndex++]);
        }

        _device.Context.Vk.UpdateDescriptorSets(_device.Context.Device, (uint)write, writes, 0, null);
        return set;
    }

    private Sampler GetSampler(VulkanTexture texture, VulkanImageType imageType)
    {
        if (imageType.IsDepth)
        {
            return _device.ShadowSampler;
        }

        if (texture.UsesPointSampling || texture.IsDepth || imageType.IsInteger)
        {
            return _device.PointSampler;
        }

        return texture.LayerCount == 6 ? _device.ClampSampler : _device.LinearSampler;
    }

    private void SetInt(string name, int value)
    {
        if (_pipeline == null)
        {
            throw new InvalidOperationException("A pipeline state must be bound before setting uniforms.");
        }

        if (!_pipeline.TrySetSamplerSlot(name, value))
        {
            _pipeline.SetUniform(name, MemoryMarshal.AsBytes(new ReadOnlySpan<int>(in value)));
        }
    }

    private void SetValue<T>(string name, T value) where T : unmanaged
    {
        if (_pipeline == null)
        {
            throw new InvalidOperationException("A pipeline state must be bound before setting uniforms.");
        }

        _pipeline.SetUniform(name, MemoryMarshal.AsBytes(new ReadOnlySpan<T>(in value)));
    }

    private void ApplySceneState()
    {
        if (_pipeline is not { IsCompute: false })
        {
            return;
        }

        SetValue("AmbientColor", _ambientColor);
        SetInt("SkinningMode", (int)_skinningMode);
        SetInt("UseViewBasedLighting", _useViewBasedLighting ? 1 : 0);
        SetInt("UseFlatShading", _useFlatShading ? 1 : 0);
        SetInt("MaterialChannel", (int)_materialChannel);
        SetInt("HasEnvironmentMap", _environmentMap == null ? 0 : 1);

        if (_environmentMap != null)
        {
            _textureSlots[EnvironmentMapSlot] = _environmentMap;
            SetInt("EnvironmentMap", EnvironmentMapSlot);
            SetValue("EnvironmentMipLevels", (float)_environmentMipLevels);
            SetValue("EnvironmentIntensity", _environmentIntensity);
        }

        for (int i = 0; i < _globalTextures.Count; i++)
        {
            _textureSlots[GlobalTextureSlot - i] = _globalTextures[i];
            SetInt(_globalTextureNames[i], GlobalTextureSlot - i);
            SetInt($"Has{_globalTextureNames[i]}", _globalTextures[i] == null ? 0 : 1);
        }

        SetInt("LightCount", ApplyFallbackLight());

        for (int i = 0; i < MaxLights; i++)
        {
            SetValue($"LightDirectionsAndIntensity[{i}]", _lightDirectionsAndIntensity[i]);
            SetValue($"LightColors[{i}]", _lightColors[i]);
            SetValue($"EnvironmentLightDirections[{i}]", _environmentLightDirections[i]);
            SetValue($"EnvironmentLightPowers[{i}]", _environmentLightPowers[i]);
        }

        SetInt("EnvironmentLightCount", _environmentLightCount);
        SetInt("RayTracingSurfacePass", _rayTracer is { IsCapturing: true } ? 1 : 0);

        bool shadowPass = _shadowPassIndex >= 0;

        SetInt("ShadowMap", ShadowMapSlot);
        SetInt("ShadowPass", shadowPass ? 1 : 0);
        SetInt("AlphaToCoverage", !shadowPass && _pipeline.AlphaToCoverage ? 1 : 0);
        SetInt("ShadowCount", shadowPass ? 0 : _shadowCount);

        if (!shadowPass && _shadowCount > 0 && _shadowMap != null)
        {
            _textureSlots[ShadowMapSlot] = _shadowMap;
            SetValue("ShadowMapSize", (float)_shadowMap.Width);
            SetInt("ShadowFilterTaps", _shadowFilterTaps);
            SetValue("ShadowStrength", _shadowStrength);

            for (int i = 0; i < _shadowCount; i++)
            {
                SetValue($"ShadowMatrices[{i}]", _shadowMatrices[i]);
                SetValue($"ShadowFilterRadii[{i}]", _shadowFilterRadii[i]);
            }
        }
    }

    private int ApplyFallbackLight()
    {
        if (_lightCount > 0 || _environmentLightCount > 0)
        {
            return _lightCount;
        }

        _lightDirectionsAndIntensity[0]	= new Vector4(TransformDirection(_fallbackLightDirection), _fallbackLightIntensity);
        _lightColors[0]					= _fallbackLightColor;
        return 1;
    }

    private bool TryCaptureRayTracingDraw(int indexCount, int startIndex, int baseVertex)
    {
        if (_pipeline is not { IsCompute: false, Topology: RedFox.Graphics3D.Rendering.PrimitiveTopology.Triangles } pipeline || _indexBuffer == null || !pipeline.HasUniform("CaptureVertices"))
        {
            return false;
        }

        ReadOnlySpan<VertexAttribute> attributes = pipeline.Attributes;
        int positionSlot = 0;

        while (positionSlot < attributes.Length && attributes[positionSlot].Name != "Positions")
        {
            positionSlot++;
        }

        if (positionSlot == attributes.Length || _vertexInputs[positionSlot] is not VulkanBuffer positions)
        {
            return false;
        }

        VulkanRayTracingCapture capture = _rayTracer!.Capture(pipeline, positions, attributes[positionSlot].StrideBytes, _indexBuffer, indexCount, startIndex, baseVertex, _textureSlots);

        _storageBuffers[0] = capture.Current;
        _storageBuffers[1] = capture.Previous;
        SetInt("CaptureVertices", 1);
        SetInt("HasPreviousVertices", capture.HasPrevious ? 1 : 0);
        SetValue("PreviousViewProjection", _rayTracer.PreviousViewProjection);
        return true;
    }

    private Vector3 TransformDirection(Vector3 direction)
    {
        Vector3 safeDirection = direction.LengthSquared() < 1e-10f ? -Vector3.UnitY : direction;
        Vector3 transformed = Vector3.TransformNormal(Vector3.Normalize(safeDirection), _sceneAxis);

        return transformed.LengthSquared() < 1e-10f ? -Vector3.UnitY : Vector3.Normalize(transformed);
    }

    private void ClearVertexInputs()
    {
        Array.Clear(_vertexInputs);
        _indexBuffer = null;
    }
}
