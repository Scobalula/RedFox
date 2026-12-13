using RedFox.Graphics3D.Rendering;
using Silk.NET.Vulkan;

namespace RedFox.Graphics3D.Vulkan;

/// <summary>
/// A Vulkan buffer. Sampled buffers are also copied into a 2D texture, matching how the shaders fetch them.
/// </summary>
public sealed unsafe class VulkanBuffer : IGpuBuffer
{
    private readonly VulkanGraphicsDevice _device;
    private readonly VulkanMemoryAllocation _allocation;

    /// <summary>
    /// Gets the Vulkan buffer.
    /// </summary>
    public Silk.NET.Vulkan.Buffer Handle { get; }

    /// <summary>
    /// Gets the texture that holds the buffer for sampling, or <see langword="null"/> when the buffer is not sampled.
    /// </summary>
    public VulkanTexture? SampledTexture { get; }

    /// <inheritdoc />
    public int SizeBytes { get; }

    /// <inheritdoc />
    public int StrideBytes { get; }

    /// <inheritdoc />
    public BufferUsage Usage { get; }

    /// <inheritdoc />
    public GpuBufferElementType ElementType { get; }

    /// <inheritdoc />
    public bool IsDisposed { get; private set; }

    internal int Revision { get; set; }

    /// <summary>
    /// Initializes a new instance of the <see cref="VulkanBuffer"/> class.
    /// </summary>
    /// <param name="device">The owning device.</param>
    /// <param name="handle">The Vulkan buffer.</param>
    /// <param name="allocation">The buffer memory.</param>
    /// <param name="sampledTexture">The texture that holds the buffer for sampling, if any.</param>
    /// <param name="sizeBytes">The buffer size in bytes.</param>
    /// <param name="strideBytes">The element stride in bytes.</param>
    /// <param name="usage">The buffer usage.</param>
    /// <param name="elementType">The element type.</param>
    public VulkanBuffer(VulkanGraphicsDevice device, Silk.NET.Vulkan.Buffer handle, VulkanMemoryAllocation allocation, VulkanTexture? sampledTexture, int sizeBytes, int strideBytes, BufferUsage usage, GpuBufferElementType elementType)
    {
        _device			= device;
        _allocation		= allocation;
        Handle			= handle;
        SampledTexture	= sampledTexture;
        SizeBytes		= sizeBytes;
        StrideBytes		= strideBytes;
        Usage			= usage;
        ElementType		= elementType;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (IsDisposed)
        {
            return;
        }

        IsDisposed = true;
        SampledTexture?.Dispose();

        Silk.NET.Vulkan.Buffer handle = Handle;
        VulkanMemoryAllocation allocation = _allocation;

        _device.DestroyLater(() =>
        {
            _device.Context.Vk.DestroyBuffer(_device.Context.Device, handle, null);
            _device.Allocator.Free(allocation);
        });
    }
}
