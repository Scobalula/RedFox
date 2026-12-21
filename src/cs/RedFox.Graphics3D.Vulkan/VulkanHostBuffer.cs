using Silk.NET.Vulkan;

namespace RedFox.Graphics3D.Vulkan;

/// <summary>
/// A persistently mapped buffer the CPU writes every frame.
/// </summary>
internal sealed unsafe class VulkanHostBuffer : IDisposable
{
    private readonly VulkanGraphicsDevice _device;
    private readonly VulkanMemoryAllocation _allocation;

    /// <summary>
    /// Gets the buffer handle.
    /// </summary>
    public Silk.NET.Vulkan.Buffer Handle { get; }

    /// <summary>
    /// Gets the mapped memory.
    /// </summary>
    public void* Pointer => (void*)_allocation.MappedPointer;

    /// <summary>
    /// Gets the size in bytes.
    /// </summary>
    public int Size { get; }

    /// <summary>
    /// Initializes a new instance of the <see cref="VulkanHostBuffer"/> class.
    /// </summary>
    /// <param name="device">The graphics device.</param>
    /// <param name="size">The size in bytes.</param>
    /// <param name="usage">The buffer usage.</param>
    public VulkanHostBuffer(VulkanGraphicsDevice device, int size, BufferUsageFlags usage)
    {
        _device	= device;
        Size	= size;
        Handle	= device.CreateRawBuffer(size, usage, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit, out _allocation);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _device.Context.Vk.DestroyBuffer(_device.Context.Device, Handle, null);
        _device.Allocator.Free(_allocation);
    }
}
