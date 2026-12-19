using RedFox.Graphics3D.Rendering;
using RedFox.Graphics3D.Rendering.Materials;
using RedFox.Imaging.Primitives;
using Silk.NET.Vulkan;
using Silk.NET.Vulkan.Extensions.KHR;
using System.Text;

namespace RedFox.Graphics3D.Vulkan;

/// <summary>
/// Renders through Vulkan. Each submit runs to completion before returning, so resources are safe to change between frames.
/// </summary>
public sealed unsafe class VulkanGraphicsDevice : IGraphicsDevice
{
    private const int UniformRingSize = 16 * 1024 * 1024;
    private const int MaxDescriptorSets = 8192;
    private const ulong AccelerationStructureAlignment = 256;

    private readonly List<Action> _pendingDestroys = [];
    private readonly List<(Silk.NET.Vulkan.Buffer Buffer, VulkanMemoryAllocation Allocation)> _stagingBuffers = [];
    private readonly Dictionary<VulkanImageType, VulkanTexture> _dummyTextures = [];
    private readonly List<VulkanCommandList> _commandLists = [];
    private readonly Fence _fence;
    private readonly List<DescriptorPool> _descriptorPools = [];
    private readonly List<VulkanHostBuffer> _uniformRings = [];
    private readonly uint _uniformAlignment;
    private readonly int _maxTextureSize;
    private CommandBuffer _uploadCommandBuffer;
    private bool _uploadRecording;
    private int _descriptorPoolIndex;
    private int _uniformRingIndex;
    private int _uniformRingOffset;
    private VulkanTexture? _defaultDepth;

    /// <summary>
    /// Gets the Vulkan context.
    /// </summary>
    public VulkanContext Context { get; }

    /// <summary>
    /// Gets the memory allocator.
    /// </summary>
    public VulkanMemoryAllocator Allocator { get; }

    /// <summary>
    /// Gets the sampler with linear filtering and repeat addressing.
    /// </summary>
    public Sampler LinearSampler { get; }

    /// <summary>
    /// Gets the sampler with nearest filtering and clamped addressing.
    /// </summary>
    public Sampler PointSampler { get; }

    /// <summary>
    /// Gets the sampler with linear filtering and clamped addressing, used for cubemaps.
    /// </summary>
    public Sampler ClampSampler { get; }

    /// <summary>
    /// Gets the depth compare sampler used for shadow maps.
    /// </summary>
    public Sampler ShadowSampler { get; }

    /// <summary>
    /// Gets the zero-filled buffer bound to vertex inputs that have no buffer.
    /// </summary>
    public VulkanBuffer ZeroVertexBuffer { get; }

    /// <summary>
    /// Gets the render target drawn to when the renderer targets the default framebuffer.
    /// </summary>
    public VulkanRenderTarget? DefaultRenderTarget { get; private set; }

    /// <inheritdoc />
    public bool SupportsCompute => true;

    /// <inheritdoc />
    public IMaterialTypeRegistry MaterialTypes { get; } = new VulkanMaterialTypeRegistry();

    /// <summary>
    /// Initializes a new instance of the <see cref="VulkanGraphicsDevice"/> class.
    /// </summary>
    /// <param name="context">The Vulkan context to render with. The device does not own it.</param>
    public VulkanGraphicsDevice(VulkanContext context)
    {
        Context		= context;
        Allocator	= new VulkanMemoryAllocator(context);

        Vk vk = context.Vk;
        vk.GetPhysicalDeviceProperties(context.PhysicalDevice, out PhysicalDeviceProperties properties);

        _uniformAlignment	= (uint)properties.Limits.MinUniformBufferOffsetAlignment;
        _maxTextureSize		= (int)properties.Limits.MaxImageDimension2D;

        FenceCreateInfo fenceInfo = new() { SType = StructureType.FenceCreateInfo };
        VulkanContext.Check(vk.CreateFence(context.Device, in fenceInfo, null, out _fence), "create a fence");

        _descriptorPools.Add(CreateDescriptorPool());
        _uploadCommandBuffer = AllocateCommandBuffer();

        LinearSampler	= CreateSampler(Filter.Linear, SamplerAddressMode.Repeat, false);
        PointSampler	= CreateSampler(Filter.Nearest, SamplerAddressMode.ClampToEdge, false);
        ClampSampler	= CreateSampler(Filter.Linear, SamplerAddressMode.ClampToEdge, false);
        ShadowSampler	= CreateSampler(Filter.Linear, SamplerAddressMode.ClampToEdge, true);

        _uniformRings.Add(new VulkanHostBuffer(this, UniformRingSize, BufferUsageFlags.UniformBufferBit));
        ZeroVertexBuffer = (VulkanBuffer)CreateBuffer(64, 16, BufferUsage.Vertex, new byte[64]);
    }

    /// <summary>
    /// Sets the image the renderer draws to when it targets the default framebuffer.
    /// </summary>
    /// <param name="color">The colour image.</param>
    public void SetDefaultRenderTarget(VulkanTexture color)
    {
        if (_defaultDepth == null || _defaultDepth.Width != color.Width || _defaultDepth.Height != color.Height)
        {
            _defaultDepth?.Dispose();
            _defaultDepth = (VulkanTexture)CreateTexture(color.Width, color.Height, ImageFormat.D32Float, TextureUsage.DepthStencil);
        }

        DefaultRenderTarget = new VulkanRenderTarget(color, 0, 0, _defaultDepth, 0);
    }

    /// <summary>
    /// Wraps an image owned elsewhere, such as one shared with the UI compositor.
    /// </summary>
    /// <param name="image">The image.</param>
    /// <param name="format">The Vulkan format.</param>
    /// <param name="width">The image width.</param>
    /// <param name="height">The image height.</param>
    /// <returns>The texture.</returns>
    public VulkanTexture WrapImage(Image image, Format format, int width, int height)
    {
        return new VulkanTexture(this, image, null, format, ImageFormat.B8G8R8A8Unorm, width, height, 1, 1, 1, TextureUsage.RenderTarget | TextureUsage.Sampled, ImageViewType.Type2D, false);
    }

    /// <summary>
    /// Queues an action that destroys GPU objects once the GPU no longer uses them.
    /// </summary>
    /// <param name="destroy">The action.</param>
    public void DestroyLater(Action destroy)
    {
        _pendingDestroys.Add(destroy);
    }

    /// <summary>
    /// Records commands into a one-shot command buffer and runs them, waiting for the GPU to finish.
    /// </summary>
    /// <param name="record">Records the commands.</param>
    /// <param name="wait">A semaphore to wait on first, or a default handle.</param>
    /// <param name="signal">A semaphore to signal when done, or a default handle.</param>
    public void Execute(Action<CommandBuffer> record, Silk.NET.Vulkan.Semaphore wait, Silk.NET.Vulkan.Semaphore signal)
    {
        CommandBuffer commandBuffer = AllocateCommandBuffer();
        Begin(commandBuffer);
        record(commandBuffer);
        Context.Vk.EndCommandBuffer(commandBuffer);

        SubmitAndWait([commandBuffer], wait, signal);
        Context.Vk.FreeCommandBuffers(Context.Device, Context.CommandPool, 1, in commandBuffer);
    }

    /// <summary>
    /// Copies a colour texture to host memory as tightly packed rows.
    /// </summary>
    /// <param name="texture">The texture to read.</param>
    /// <returns>The pixels.</returns>
    public byte[] ReadPixels(VulkanTexture texture)
    {
        int size = texture.Width * texture.Height * 4;
        Silk.NET.Vulkan.Buffer staging = CreateRawBuffer(size, BufferUsageFlags.TransferDstBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit | MemoryPropertyFlags.HostCachedBit, out VulkanMemoryAllocation memory);

        Execute(commandBuffer =>
        {
            Transition(commandBuffer, texture, ImageLayout.TransferSrcOptimal);

            BufferImageCopy region = new()
            {
                ImageSubresource	= new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1),
                ImageExtent			= new Extent3D((uint)texture.Width, (uint)texture.Height, 1),
            };

            Context.Vk.CmdCopyImageToBuffer(commandBuffer, texture.Image, ImageLayout.TransferSrcOptimal, staging, 1, in region);
        }, default, default);

        byte[] pixels = new ReadOnlySpan<byte>((byte*)memory.MappedPointer, size).ToArray();

        Context.Vk.DestroyBuffer(Context.Device, staging, null);
        Allocator.Free(memory);
        return pixels;
    }

    /// <inheritdoc />
    public IGpuBuffer CreateBuffer(int sizeBytes, int stride, BufferUsage usage) => CreateBuffer(sizeBytes, stride, usage, GpuBufferElementType.Unknown, ReadOnlySpan<byte>.Empty);

    /// <inheritdoc />
    public IGpuBuffer CreateBuffer(int sizeBytes, int stride, BufferUsage usage, GpuBufferElementType elementType) => CreateBuffer(sizeBytes, stride, usage, elementType, ReadOnlySpan<byte>.Empty);

    /// <inheritdoc />
    public IGpuBuffer CreateBuffer(int sizeBytes, int stride, BufferUsage usage, ReadOnlySpan<byte> initialData) => CreateBuffer(sizeBytes, stride, usage, GpuBufferElementType.Unknown, initialData);

    /// <inheritdoc />
    public IGpuBuffer CreateBuffer(int sizeBytes, int stride, BufferUsage usage, GpuBufferElementType elementType, ReadOnlySpan<byte> initialData)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sizeBytes);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(stride);

        if (initialData.Length > sizeBytes)
        {
            throw new ArgumentException("Initial buffer data exceeds the requested buffer size.", nameof(initialData));
        }

        Silk.NET.Vulkan.Buffer handle = default;
        VulkanMemoryAllocation allocation = default;
        int allocatedSize = IsByteIndexBuffer(usage, elementType) ? sizeBytes * 2 : sizeBytes;

        if ((usage & ~(BufferUsage.Sampled | BufferUsage.DynamicWrite | BufferUsage.CpuWrite)) != 0 || !usage.HasFlag(BufferUsage.Sampled))
        {
            handle = CreateRawBuffer((allocatedSize + 3) & ~3, GetBufferUsage(usage), MemoryPropertyFlags.DeviceLocalBit, out allocation);
        }

        VulkanTexture? sampledTexture = null;

        if (usage.HasFlag(BufferUsage.Sampled))
        {
            int elements	= sizeBytes / stride;
            int width		= Math.Min(_maxTextureSize, Math.Max(1, elements));
            int height		= (elements + width - 1) / width;

            sampledTexture = CreateImageTexture(width, height, 1, 1, VulkanFormats.GetSampledBufferFormat(stride, elementType), ImageFormat.Unknown, TextureUsage.Sampled, ImageViewType.Type2D, 1, true);
        }

        VulkanBuffer buffer = new(this, handle, allocation, sampledTexture, sizeBytes, stride, usage, elementType);

        if (!initialData.IsEmpty)
        {
            UpdateBuffer(buffer, initialData);
        }
        else if (sampledTexture != null)
        {
            UploadSampledTexture(buffer, new byte[sizeBytes]);
        }

        return buffer;
    }

    /// <inheritdoc />
    public void UpdateBuffer(IGpuBuffer buffer, ReadOnlySpan<byte> data)
    {
        VulkanBuffer vulkanBuffer = (VulkanBuffer)buffer;

        if (data.Length > vulkanBuffer.SizeBytes)
        {
            throw new ArgumentException("Buffer update data exceeds the allocated buffer size.", nameof(data));
        }

        if (data.IsEmpty)
        {
            return;
        }

        if (vulkanBuffer.Handle.Handle != 0)
        {
            vulkanBuffer.Revision++;
            ReadOnlySpan<byte> upload = data;

            if (IsByteIndexBuffer(vulkanBuffer.Usage, vulkanBuffer.ElementType))
            {
                ushort[] widened = new ushort[data.Length];

                for (int i = 0; i < data.Length; i++)
                {
                    widened[i] = data[i];
                }

                upload = System.Runtime.InteropServices.MemoryMarshal.AsBytes(widened.AsSpan());
            }

            Silk.NET.Vulkan.Buffer staging = CreateStaging(upload);
            BufferCopy region = new(0, 0, (ulong)upload.Length);
            CommandBuffer commandBuffer = GetUploadCommandBuffer();

            Context.Vk.CmdCopyBuffer(commandBuffer, staging, vulkanBuffer.Handle, 1, in region);
        }

        if (vulkanBuffer.SampledTexture != null)
        {
            UploadSampledTexture(vulkanBuffer, data);
        }
    }

    /// <inheritdoc />
    public IGpuShader CreateShader(ReadOnlySpan<byte> utf8Source, ShaderStage stage)
    {
        if (utf8Source.IsEmpty)
        {
            throw new ArgumentException("Shader source cannot be empty.", nameof(utf8Source));
        }

        return new VulkanShader(stage, stage.ToString(), VulkanShaderCompiler.Compile(Encoding.UTF8.GetString(utf8Source), stage, stage.ToString()));
    }

    /// <inheritdoc />
    public IGpuPipelineState CreatePipelineState(IGpuShader vertexShader, IGpuShader fragmentShader, ReadOnlySpan<VertexAttribute> vertexAttributes, CullMode cullMode, FaceWinding faceWinding, bool wireframe, bool blend, RedFox.Graphics3D.Rendering.BlendFactor sourceBlendFactor, RedFox.Graphics3D.Rendering.BlendFactor destinationBlendFactor, RedFox.Graphics3D.Rendering.BlendOp blendOperation, bool depthTest, bool depthWrite, CompareFunc depthCompareFunc, RedFox.Graphics3D.Rendering.PrimitiveTopology primitiveTopology, bool alphaToCoverage)
    {
        return new VulkanPipelineState(this, (VulkanShader)vertexShader, (VulkanShader)fragmentShader, vertexAttributes, cullMode, wireframe, blend, sourceBlendFactor, destinationBlendFactor, blendOperation, depthTest, depthWrite, depthCompareFunc, primitiveTopology, alphaToCoverage);
    }

    /// <inheritdoc />
    public IGpuPipelineState CreatePipelineState(IGpuShader computeShader) => new VulkanPipelineState(this, (VulkanShader)computeShader);

    /// <inheritdoc />
    public IGpuTexture CreateTexture(int width, int height, ImageFormat format, TextureUsage usage) => CreateTexture(width, height, 1, format, usage);

    /// <inheritdoc />
    public IGpuTexture CreateTexture(int width, int height, ImageFormat format, TextureUsage usage, int sampleCount)
    {
        return CreateImageTexture(width, height, 1, 1, GetSupportedFormat(format, usage), format, usage, ImageViewType.Type2D, sampleCount, false);
    }

    /// <inheritdoc />
    public IGpuTexture CreateTexture(int width, int height, ImageFormat format, TextureUsage usage, ReadOnlySpan<byte> pixels)
    {
        VulkanTexture texture = CreateImageTexture(width, height, 1, 1, GetSupportedFormat(format, usage), format, usage, ImageViewType.Type2D, 1, false);

        if (!pixels.IsEmpty)
        {
            (_, int slicePitch) = ImageFormatInfo.CalculatePitch(format, width, height);
            UploadTextureRegions(texture, pixels[..slicePitch], [new BufferImageCopy { ImageSubresource = new ImageSubresourceLayers(texture.Aspect, 0, 0, 1), ImageExtent = new Extent3D((uint)width, (uint)height, 1) }]);
        }

        return texture;
    }

    /// <inheritdoc />
    public IGpuTexture CreateTexture(RedFox.Imaging.Image image, TextureUsage usage)
    {
        ArgumentNullException.ThrowIfNull(image);

        if (image.Depth != 1)
        {
            throw new NotSupportedException("Only 2D images and cubemaps can be uploaded.");
        }

        int layers = image.IsCubemap ? 6 : 1;
        VulkanTexture texture = CreateImageTexture(image.Width, image.Height, image.MipLevels, layers, GetSupportedFormat(image.Format, usage), image.Format, usage, image.IsCubemap ? ImageViewType.TypeCube : ImageViewType.Type2D, 1, false);

        List<BufferImageCopy> regions = [];
        using MemoryStream data = new();

        foreach (RedFox.Imaging.ImageSlice slice in image.Slices)
        {
            if (slice.ArrayIndex >= layers || slice.DepthIndex != 0)
            {
                continue;
            }

            regions.Add(new BufferImageCopy
            {
                BufferOffset		= (ulong)data.Length,
                ImageSubresource	= new ImageSubresourceLayers(texture.Aspect, (uint)slice.MipLevel, (uint)slice.ArrayIndex, 1),
                ImageExtent			= new Extent3D((uint)slice.Width, (uint)slice.Height, 1),
            });

            data.Write(slice.PixelSpan[..slice.SlicePitch]);
            data.SetLength((data.Length + 15) & ~15);
            data.Position = data.Length;
        }

        UploadTextureRegions(texture, data.GetBuffer().AsSpan(0, (int)data.Length), [.. regions]);
        return texture;
    }

    /// <inheritdoc />
    public IGpuTexture CreateTexture(int width, int height, int mipLevels, ImageFormat format, TextureUsage usage)
    {
        return CreateImageTexture(width, height, mipLevels, 1, GetSupportedFormat(format, usage), format, usage, ImageViewType.Type2D, 1, false);
    }

    /// <summary>
    /// Creates a 2D texture array, such as the shadow map array.
    /// </summary>
    /// <param name="width">The layer width.</param>
    /// <param name="height">The layer height.</param>
    /// <param name="layers">The number of layers.</param>
    /// <param name="format">The renderer format.</param>
    /// <param name="usage">The texture usage.</param>
    /// <returns>The texture.</returns>
    public VulkanTexture CreateTextureArray(int width, int height, int layers, ImageFormat format, TextureUsage usage)
    {
        return CreateImageTexture(width, height, 1, layers, GetSupportedFormat(format, usage), format, usage, ImageViewType.Type2DArray, 1, false);
    }

    /// <inheritdoc />
    public bool SupportsFormat(ImageFormat format, TextureUsage usage)
    {
        Format vulkanFormat = VulkanFormats.GetFormat(format);

        if (vulkanFormat == Format.Undefined)
        {
            return false;
        }

        Context.Vk.GetPhysicalDeviceFormatProperties(Context.PhysicalDevice, vulkanFormat, out FormatProperties properties);
        FormatFeatureFlags required = 0;

        if (usage.HasFlag(TextureUsage.Sampled))
        {
            required |= FormatFeatureFlags.SampledImageBit;
        }

        if (usage.HasFlag(TextureUsage.RenderTarget))
        {
            required |= FormatFeatureFlags.ColorAttachmentBit;
        }

        if (usage.HasFlag(TextureUsage.DepthStencil))
        {
            required |= FormatFeatureFlags.DepthStencilAttachmentBit;
        }

        if (usage.HasFlag(TextureUsage.Storage))
        {
            required |= FormatFeatureFlags.StorageImageBit;
        }

        return (properties.OptimalTilingFeatures & required) == required;
    }

    /// <inheritdoc />
    public int GetSupportedTextureSampleCount(ImageFormat format, TextureUsage usage, int requestedSampleCount)
    {
        if (requestedSampleCount <= 1 || !SupportsFormat(format, usage))
        {
            return 1;
        }

        Context.Vk.GetPhysicalDeviceProperties(Context.PhysicalDevice, out PhysicalDeviceProperties properties);
        SampleCountFlags supported = properties.Limits.FramebufferColorSampleCounts & properties.Limits.FramebufferDepthSampleCounts;
        int sampleCount = 1;

        for (int candidate = 2; candidate <= requestedSampleCount; candidate <<= 1)
        {
            if (((int)supported & candidate) != 0)
            {
                sampleCount = candidate;
            }
        }

        return sampleCount;
    }

    /// <inheritdoc />
    public IGpuRenderTarget CreateRenderTarget(IGpuTexture? colorTexture, IGpuTexture? depthTexture)
    {
        if (colorTexture == null && depthTexture == null)
        {
            throw new ArgumentException("A render target needs a colour or depth texture.");
        }

        return new VulkanRenderTarget((VulkanTexture?)colorTexture, 0, 0, (VulkanTexture?)depthTexture, 0);
    }

    /// <inheritdoc />
    public IGpuRenderTarget CreateRenderTarget(IGpuTexture colorTexture, int mipLevel) => new VulkanRenderTarget((VulkanTexture)colorTexture, mipLevel, 0, null, 0);

    /// <inheritdoc />
    public ICommandList CreateCommandList()
    {
        VulkanCommandList commandList = new(this, AllocateCommandBuffer());
        _commandLists.Add(commandList);
        return commandList;
    }

    /// <inheritdoc />
    public void Submit(ICommandList commandList)
    {
        CommandBuffer frame = ((VulkanCommandList)commandList).End();

        if (frame.Handle == 0)
        {
            FlushUploads();
            return;
        }

        if (_uploadRecording)
        {
            Context.Vk.EndCommandBuffer(_uploadCommandBuffer);
            _uploadRecording = false;
            SubmitAndWait([_uploadCommandBuffer, frame], default, default);
        }
        else
        {
            SubmitAndWait([frame], default, default);
        }
    }

    /// <summary>
    /// Runs any recorded uploads and waits for them.
    /// </summary>
    public void FlushUploads()
    {
        if (!_uploadRecording)
        {
            return;
        }

        Context.Vk.EndCommandBuffer(_uploadCommandBuffer);
        _uploadRecording = false;
        SubmitAndWait([_uploadCommandBuffer], default, default);
    }

    /// <summary>
    /// Writes uniform data into the per-frame ring.
    /// </summary>
    /// <param name="data">The data.</param>
    /// <param name="buffer">The ring buffer.</param>
    /// <returns>The byte offset of the data.</returns>
    public ulong WriteUniforms(ReadOnlySpan<byte> data, out Silk.NET.Vulkan.Buffer buffer)
    {
        int offset = (int)((_uniformRingOffset + _uniformAlignment - 1) / _uniformAlignment * _uniformAlignment);

        if (data.Length > UniformRingSize)
        {
            throw new ArgumentException("Uniform block exceeds 16 MiB.", nameof(data));
        }

        if (offset + data.Length > UniformRingSize)
        {
            offset = 0;
            if (++_uniformRingIndex == _uniformRings.Count)
            {
                _uniformRings.Add(new VulkanHostBuffer(this, UniformRingSize, BufferUsageFlags.UniformBufferBit));
            }
        }

        data.CopyTo(new Span<byte>((byte*)_uniformRings[_uniformRingIndex].Pointer + offset, data.Length));
        _uniformRingOffset = offset + data.Length;

        buffer = _uniformRings[_uniformRingIndex].Handle;
        return (ulong)offset;
    }

    /// <summary>
    /// Allocates a descriptor set that lives until the end of the frame.
    /// </summary>
    /// <param name="layout">The set layout.</param>
    /// <returns>The descriptor set.</returns>
    public DescriptorSet AllocateDescriptorSet(DescriptorSetLayout layout)
    {
        DescriptorSetAllocateInfo allocateInfo = new()
        {
            SType				= StructureType.DescriptorSetAllocateInfo,
            DescriptorPool		= _descriptorPools[_descriptorPoolIndex],
            DescriptorSetCount	= 1,
            PSetLayouts			= &layout,
        };

        Result result = Context.Vk.AllocateDescriptorSets(Context.Device, in allocateInfo, out DescriptorSet set);
        if (result is Result.ErrorOutOfPoolMemory or Result.ErrorFragmentedPool)
        {
            if (++_descriptorPoolIndex == _descriptorPools.Count)
            {
                _descriptorPools.Add(CreateDescriptorPool());
            }

            allocateInfo.DescriptorPool	= _descriptorPools[_descriptorPoolIndex];
            result						= Context.Vk.AllocateDescriptorSets(Context.Device, in allocateInfo, out set);
        }

        VulkanContext.Check(result, "allocate a descriptor set");
        return set;
    }

    /// <summary>
    /// Gets a texture to bind where a shader samples a slot with no texture.
    /// </summary>
    /// <param name="imageType">The image the sampler reads.</param>
    /// <returns>The texture.</returns>
    public VulkanTexture GetDummyTexture(VulkanImageType imageType)
    {
        VulkanImageType key = imageType;

        if (_dummyTextures.TryGetValue(key, out VulkanTexture? texture))
        {
            return texture;
        }

        bool isCube			= imageType.Dimension == 3;
        int layers			= isCube ? 6 : 1;
        ImageViewType view	= isCube ? ImageViewType.TypeCube : imageType.IsArrayed ? ImageViewType.Type2DArray : ImageViewType.Type2D;
        Format format		= Format.R8G8B8A8Unorm;

        if (imageType.IsDepth)
        {
            format = Format.D32Sfloat;
        }
        else if (imageType.IsInteger)
        {
            format = Format.R8G8B8A8Uint;
        }

        texture = CreateImageTexture(1, 1, 1, layers, format, ImageFormat.Unknown, TextureUsage.Sampled | (imageType.IsDepth ? TextureUsage.DepthStencil : 0), view, 1, true);

        if (!imageType.IsDepth)
        {
            BufferImageCopy[] regions = [.. Enumerable.Range(0, layers).Select(layer => new BufferImageCopy { ImageSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, (uint)layer, 1), ImageExtent = new Extent3D(1, 1, 1) })];
            UploadTextureRegions(texture, new byte[4], regions);
        }

        _dummyTextures.Add(key, texture);
        return texture;
    }

    /// <summary>
    /// Records a whole-image layout transition and remembers the new layout.
    /// </summary>
    /// <param name="commandBuffer">The command buffer.</param>
    /// <param name="texture">The texture.</param>
    /// <param name="layout">The new layout.</param>
    public void Transition(CommandBuffer commandBuffer, VulkanTexture texture, ImageLayout layout)
    {
        if (texture.Layout == layout)
        {
            return;
        }

        ImageMemoryBarrier barrier = new()
        {
            SType				= StructureType.ImageMemoryBarrier,
            SrcAccessMask		= AccessFlags.MemoryWriteBit,
            DstAccessMask		= AccessFlags.MemoryReadBit | AccessFlags.MemoryWriteBit,
            OldLayout			= texture.Layout,
            NewLayout			= layout,
            SrcQueueFamilyIndex	= Vk.QueueFamilyIgnored,
            DstQueueFamilyIndex	= Vk.QueueFamilyIgnored,
            Image				= texture.Image,
            SubresourceRange	= new ImageSubresourceRange(texture.Aspect, 0, Vk.RemainingMipLevels, 0, Vk.RemainingArrayLayers),
        };

        Context.Vk.CmdPipelineBarrier(commandBuffer, PipelineStageFlags.AllCommandsBit, PipelineStageFlags.AllCommandsBit, 0, 0, null, 0, null, 1, &barrier);
        texture.Layout = layout;
    }

    /// <summary>
    /// Creates a buffer with its own memory.
    /// </summary>
    /// <param name="size">The size in bytes.</param>
    /// <param name="usage">The buffer usage.</param>
    /// <param name="properties">The memory properties.</param>
    /// <param name="allocation">The memory backing the buffer.</param>
    /// <returns>The buffer.</returns>
    public Silk.NET.Vulkan.Buffer CreateRawBuffer(int size, BufferUsageFlags usage, MemoryPropertyFlags properties, out VulkanMemoryAllocation allocation)
    {
        BufferCreateInfo createInfo = new()
        {
            SType		= StructureType.BufferCreateInfo,
            Size		= (ulong)size,
            Usage		= usage,
            SharingMode	= SharingMode.Exclusive,
        };

        VulkanContext.Check(Context.Vk.CreateBuffer(Context.Device, in createInfo, null, out Silk.NET.Vulkan.Buffer buffer), "create a buffer");
        Context.Vk.GetBufferMemoryRequirements(Context.Device, buffer, out MemoryRequirements requirements);

        if ((usage & (BufferUsageFlags.AccelerationStructureStorageBitKhr | BufferUsageFlags.AccelerationStructureBuildInputReadOnlyBitKhr)) != 0)
        {
            requirements.Alignment = Math.Max(requirements.Alignment, AccelerationStructureAlignment);
        }

        allocation = Allocator.Allocate(requirements, properties, false);
        VulkanContext.Check(Context.Vk.BindBufferMemory(Context.Device, buffer, allocation.Memory, allocation.Offset), "bind buffer memory");
        return buffer;
    }

    /// <summary>
    /// Gets the device address of a buffer.
    /// </summary>
    /// <param name="buffer">The buffer, created with device address usage.</param>
    /// <returns>The device address.</returns>
    public ulong GetBufferAddress(Silk.NET.Vulkan.Buffer buffer)
    {
        BufferDeviceAddressInfo info = new()
        {
            SType	= StructureType.BufferDeviceAddressInfo,
            Buffer	= buffer,
        };

        return Context.Vk.GetBufferDeviceAddress(Context.Device, in info);
    }

    /// <summary>
    /// Creates an acceleration structure in the supplied buffer.
    /// </summary>
    /// <param name="extension">The acceleration structure extension.</param>
    /// <param name="buffer">The buffer that stores the acceleration structure.</param>
    /// <param name="size">The acceleration structure size in bytes.</param>
    /// <param name="type">The acceleration structure type.</param>
    /// <returns>The acceleration structure.</returns>
    public AccelerationStructureKHR CreateAccelerationStructure(KhrAccelerationStructure extension, Silk.NET.Vulkan.Buffer buffer, ulong size, AccelerationStructureTypeKHR type)
    {
        AccelerationStructureCreateInfoKHR createInfo = new()
        {
            SType	= StructureType.AccelerationStructureCreateInfoKhr,
            Buffer	= buffer,
            Size	= size,
            Type	= type,
        };

        VulkanContext.Check(extension.CreateAccelerationStructure(Context.Device, in createInfo, null, out AccelerationStructureKHR accelerationStructure), "create an acceleration structure");
        return accelerationStructure;
    }

    /// <summary>
    /// Gets the device address of an acceleration structure.
    /// </summary>
    /// <param name="extension">The acceleration structure extension.</param>
    /// <param name="accelerationStructure">The acceleration structure.</param>
    /// <returns>The device address.</returns>
    public ulong GetAccelerationStructureAddress(KhrAccelerationStructure extension, AccelerationStructureKHR accelerationStructure)
    {
        AccelerationStructureDeviceAddressInfoKHR info = new()
        {
            SType					= StructureType.AccelerationStructureDeviceAddressInfoKhr,
            AccelerationStructure	= accelerationStructure,
        };

        return extension.GetAccelerationStructureDeviceAddress(Context.Device, in info);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        Vk vk = Context.Vk;
        vk.DeviceWaitIdle(Context.Device);

        foreach (VulkanCommandList commandList in _commandLists)
        {
            commandList.Dispose();
        }

        foreach (VulkanTexture texture in _dummyTextures.Values)
        {
            texture.Dispose();
        }

        _defaultDepth?.Dispose();
        ZeroVertexBuffer.Dispose();
        RunPendingDestroys();

        foreach (VulkanHostBuffer ring in _uniformRings)
        {
            ring.Dispose();
        }

        foreach (DescriptorPool pool in _descriptorPools)
        {
            vk.DestroyDescriptorPool(Context.Device, pool, null);
        }

        vk.DestroySampler(Context.Device, LinearSampler, null);
        vk.DestroySampler(Context.Device, PointSampler, null);
        vk.DestroySampler(Context.Device, ClampSampler, null);
        vk.DestroySampler(Context.Device, ShadowSampler, null);
        vk.DestroyFence(Context.Device, _fence, null);
        vk.FreeCommandBuffers(Context.Device, Context.CommandPool, 1, in _uploadCommandBuffer);
        Allocator.Dispose();
    }

    private void SubmitAndWait(CommandBuffer[] commandBuffers, Silk.NET.Vulkan.Semaphore wait, Silk.NET.Vulkan.Semaphore signal)
    {
        PipelineStageFlags waitStage = PipelineStageFlags.AllCommandsBit;

        fixed (CommandBuffer* pointer = commandBuffers)
        {
            SubmitInfo submitInfo = new()
            {
                SType					= StructureType.SubmitInfo,
                WaitSemaphoreCount		= wait.Handle != 0 ? 1u : 0u,
                PWaitSemaphores			= &wait,
                PWaitDstStageMask		= &waitStage,
                CommandBufferCount		= (uint)commandBuffers.Length,
                PCommandBuffers			= pointer,
                SignalSemaphoreCount	= signal.Handle != 0 ? 1u : 0u,
                PSignalSemaphores		= &signal,
            };

            VulkanContext.Check(Context.Vk.QueueSubmit(Context.Queue, 1, in submitInfo, _fence), "submit GPU work");
        }

        Result result = Context.Vk.WaitForFences(Context.Device, 1, in _fence, true, ulong.MaxValue);
        VulkanContext.Check(result, "finish GPU work. The GPU driver may have reset");
        Context.Vk.ResetFences(Context.Device, 1, in _fence);

        foreach ((Silk.NET.Vulkan.Buffer buffer, VulkanMemoryAllocation allocation) in _stagingBuffers)
        {
            Context.Vk.DestroyBuffer(Context.Device, buffer, null);
            Allocator.Free(allocation);
        }

        _stagingBuffers.Clear();
        for (int i = 0; i <= _descriptorPoolIndex; i++)
        {
            VulkanContext.Check(Context.Vk.ResetDescriptorPool(Context.Device, _descriptorPools[i], 0), "reset a descriptor pool");
        }

        _descriptorPoolIndex	= 0;
        _uniformRingIndex		= 0;
        _uniformRingOffset		= 0;
        RunPendingDestroys();
    }

    private void RunPendingDestroys()
    {
        foreach (Action destroy in _pendingDestroys)
        {
            destroy();
        }

        _pendingDestroys.Clear();
    }

    private CommandBuffer GetUploadCommandBuffer()
    {
        if (!_uploadRecording)
        {
            Begin(_uploadCommandBuffer);
            _uploadRecording = true;
        }

        return _uploadCommandBuffer;
    }

    private void Begin(CommandBuffer commandBuffer)
    {
        CommandBufferBeginInfo beginInfo = new()
        {
            SType	= StructureType.CommandBufferBeginInfo,
            Flags	= CommandBufferUsageFlags.OneTimeSubmitBit,
        };

        Context.Vk.BeginCommandBuffer(commandBuffer, in beginInfo);
    }

    private CommandBuffer AllocateCommandBuffer()
    {
        CommandBufferAllocateInfo allocateInfo = new()
        {
            SType				= StructureType.CommandBufferAllocateInfo,
            CommandPool			= Context.CommandPool,
            Level				= CommandBufferLevel.Primary,
            CommandBufferCount	= 1,
        };

        VulkanContext.Check(Context.Vk.AllocateCommandBuffers(Context.Device, in allocateInfo, out CommandBuffer commandBuffer), "allocate a command buffer");
        return commandBuffer;
    }

    private DescriptorPool CreateDescriptorPool()
    {
        DescriptorPoolSize* sizes = stackalloc DescriptorPoolSize[]
        {
            new DescriptorPoolSize(DescriptorType.UniformBuffer, MaxDescriptorSets * 4),
            new DescriptorPoolSize(DescriptorType.CombinedImageSampler, MaxDescriptorSets * 16),
            new DescriptorPoolSize(DescriptorType.StorageBuffer, MaxDescriptorSets * 2),
        };

        DescriptorPoolCreateInfo createInfo = new()
        {
            SType			= StructureType.DescriptorPoolCreateInfo,
            MaxSets			= MaxDescriptorSets,
            PoolSizeCount	= 3,
            PPoolSizes		= sizes,
        };

        VulkanContext.Check(Context.Vk.CreateDescriptorPool(Context.Device, in createInfo, null, out DescriptorPool pool), "create a descriptor pool");
        return pool;
    }

    private Sampler CreateSampler(Filter filter, SamplerAddressMode addressMode, bool compare)
    {
        SamplerCreateInfo createInfo = new()
        {
            SType			= StructureType.SamplerCreateInfo,
            MagFilter		= filter,
            MinFilter		= filter,
            MipmapMode		= filter == Filter.Linear ? SamplerMipmapMode.Linear : SamplerMipmapMode.Nearest,
            AddressModeU	= addressMode,
            AddressModeV	= addressMode,
            AddressModeW	= addressMode,
            CompareEnable	= compare,
            CompareOp		= CompareOp.LessOrEqual,
            MaxLod			= Vk.LodClampNone,
        };

        VulkanContext.Check(Context.Vk.CreateSampler(Context.Device, in createInfo, null, out Sampler sampler), "create a sampler");
        return sampler;
    }

    private Silk.NET.Vulkan.Buffer CreateStaging(ReadOnlySpan<byte> data)
    {
        Silk.NET.Vulkan.Buffer staging = CreateRawBuffer(data.Length, BufferUsageFlags.TransferSrcBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit, out VulkanMemoryAllocation allocation);

        data.CopyTo(new Span<byte>((byte*)allocation.MappedPointer, data.Length));
        _stagingBuffers.Add((staging, allocation));
        return staging;
    }

    private BufferUsageFlags GetBufferUsage(BufferUsage usage)
    {
        BufferUsageFlags flags = BufferUsageFlags.TransferDstBit | BufferUsageFlags.TransferSrcBit | BufferUsageFlags.ShaderDeviceAddressBit;

        if (usage.HasFlag(BufferUsage.Vertex))
        {
            flags |= BufferUsageFlags.VertexBufferBit | BufferUsageFlags.StorageBufferBit;
        }

        if (usage.HasFlag(BufferUsage.Index))
        {
            flags |= BufferUsageFlags.IndexBufferBit | BufferUsageFlags.StorageBufferBit;
        }

        if (usage.HasFlag(BufferUsage.Uniform))
        {
            flags |= BufferUsageFlags.UniformBufferBit;
        }

        if (usage.HasFlag(BufferUsage.Structured) || usage.HasFlag(BufferUsage.ShaderStorage))
        {
            flags |= BufferUsageFlags.StorageBufferBit;
        }

        if (Context.SupportsRayTracing && (usage.HasFlag(BufferUsage.Vertex) || usage.HasFlag(BufferUsage.Index)))
        {
            flags |= BufferUsageFlags.AccelerationStructureBuildInputReadOnlyBitKhr;
        }

        return flags;
    }

    private static bool IsByteIndexBuffer(BufferUsage usage, GpuBufferElementType elementType) => usage.HasFlag(BufferUsage.Index) && elementType == GpuBufferElementType.UInt8;

    private Format GetSupportedFormat(ImageFormat format, TextureUsage usage)
    {
        if (!SupportsFormat(format, usage))
        {
            throw new NotSupportedException($"The GPU does not support '{format}' textures for '{usage}'.");
        }

        return VulkanFormats.GetFormat(format);
    }

    private VulkanTexture CreateImageTexture(int width, int height, int mipLevels, int layers, Format format, ImageFormat imageFormat, TextureUsage usage, ImageViewType viewType, int sampleCount, bool pointSampling)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);

        ImageUsageFlags usageFlags = ImageUsageFlags.TransferSrcBit | ImageUsageFlags.TransferDstBit;

        if (usage.HasFlag(TextureUsage.Sampled))
        {
            usageFlags |= ImageUsageFlags.SampledBit;
        }

        if (usage.HasFlag(TextureUsage.RenderTarget))
        {
            usageFlags |= ImageUsageFlags.ColorAttachmentBit;
        }

        if (usage.HasFlag(TextureUsage.DepthStencil))
        {
            usageFlags |= ImageUsageFlags.DepthStencilAttachmentBit;
        }

        if (usage.HasFlag(TextureUsage.Storage))
        {
            usageFlags |= ImageUsageFlags.StorageBit;
        }

        ImageCreateInfo createInfo = new()
        {
            SType			= StructureType.ImageCreateInfo,
            Flags			= viewType == ImageViewType.TypeCube ? ImageCreateFlags.CreateCubeCompatibleBit : 0,
            ImageType		= ImageType.Type2D,
            Format			= format,
            Extent			= new Extent3D((uint)width, (uint)height, 1),
            MipLevels		= (uint)mipLevels,
            ArrayLayers		= (uint)layers,
            Samples			= (SampleCountFlags)sampleCount,
            Tiling			= ImageTiling.Optimal,
            Usage			= usageFlags,
            SharingMode		= SharingMode.Exclusive,
            InitialLayout	= ImageLayout.Undefined,
        };

        VulkanContext.Check(Context.Vk.CreateImage(Context.Device, in createInfo, null, out Image image), $"create a {width}x{height} {format} texture");
        Context.Vk.GetImageMemoryRequirements(Context.Device, image, out MemoryRequirements requirements);

        VulkanMemoryAllocation allocation = Allocator.Allocate(requirements, MemoryPropertyFlags.DeviceLocalBit, true);
        VulkanContext.Check(Context.Vk.BindImageMemory(Context.Device, image, allocation.Memory, allocation.Offset), "bind texture memory");

        return new VulkanTexture(this, image, allocation, format, imageFormat, width, height, mipLevels, layers, sampleCount, usage, viewType, pointSampling);
    }

    private void UploadTextureRegions(VulkanTexture texture, ReadOnlySpan<byte> data, BufferImageCopy[] regions)
    {
        Silk.NET.Vulkan.Buffer staging = CreateStaging(data);
        CommandBuffer commandBuffer = GetUploadCommandBuffer();

        Transition(commandBuffer, texture, ImageLayout.TransferDstOptimal);

        fixed (BufferImageCopy* pointer = regions)
        {
            Context.Vk.CmdCopyBufferToImage(commandBuffer, staging, texture.Image, ImageLayout.TransferDstOptimal, (uint)regions.Length, pointer);
        }

        Transition(commandBuffer, texture, ImageLayout.ShaderReadOnlyOptimal);
    }

    private void UploadSampledTexture(VulkanBuffer buffer, ReadOnlySpan<byte> data)
    {
        VulkanTexture texture	= buffer.SampledTexture!;
        int footprint			= texture.Width * texture.Height * buffer.StrideBytes;
        byte[] padded			= new byte[footprint];

        data[..Math.Min(data.Length, footprint)].CopyTo(padded);

        BufferImageCopy region = new()
        {
            ImageSubresource	= new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1),
            ImageExtent			= new Extent3D((uint)texture.Width, (uint)texture.Height, 1),
        };

        UploadTextureRegions(texture, padded, [region]);
    }
}
