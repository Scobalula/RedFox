using Silk.NET.Vulkan;

namespace RedFox.Graphics3D.Vulkan;

/// <summary>
/// Sub-allocates buffers and images from large device memory blocks, so scenes with many resources stay under the driver's allocation limit.
/// </summary>
public sealed unsafe class VulkanMemoryAllocator : IDisposable
{
    internal const ulong BlockSize = 64 * 1024 * 1024;

    private readonly VulkanContext _context;
    private readonly List<VulkanMemoryBlock> _blocks = [];

    /// <summary>
    /// Initializes a new instance of the <see cref="VulkanMemoryAllocator"/> class.
    /// </summary>
    /// <param name="context">The Vulkan context to allocate from.</param>
    public VulkanMemoryAllocator(VulkanContext context)
    {
        _context = context;
    }

    /// <summary>
    /// Allocates memory for a resource.
    /// </summary>
    /// <param name="requirements">The resource memory requirements.</param>
    /// <param name="properties">The required memory properties.</param>
    /// <param name="isImage">Whether the resource is an optimally tiled image, which is kept apart from buffers.</param>
    /// <returns>The allocation.</returns>
    public VulkanMemoryAllocation Allocate(MemoryRequirements requirements, MemoryPropertyFlags properties, bool isImage)
    {
        uint typeIndex = _context.FindMemoryType(requirements.MemoryTypeBits, properties);

        if (requirements.Size > BlockSize / 2)
        {
            DeviceMemory memory = AllocateMemory(requirements.Size, typeIndex, properties, out byte* mapped);
            return new VulkanMemoryAllocation(memory, 0, requirements.Size, (nint)mapped, -1, typeIndex);
        }

        for (int i = 0; i < _blocks.Count; i++)
        {
            VulkanMemoryBlock block = _blocks[i];

            if (block.TypeIndex == typeIndex && block.IsImage == isImage && block.TryAllocate(requirements.Size, requirements.Alignment, out ulong offset))
            {
                return new VulkanMemoryAllocation(block.Memory, offset, requirements.Size, block.Mapped == null ? 0 : (nint)(block.Mapped + offset), i, typeIndex);
            }
        }

        DeviceMemory blockMemory = AllocateMemory(BlockSize, typeIndex, properties, out byte* blockMapped);
        VulkanMemoryBlock newBlock = new(blockMemory, typeIndex, isImage, blockMapped);

        _blocks.Add(newBlock);
        newBlock.TryAllocate(requirements.Size, requirements.Alignment, out ulong newOffset);

        return new VulkanMemoryAllocation(blockMemory, newOffset, requirements.Size, blockMapped == null ? 0 : (nint)(blockMapped + newOffset), _blocks.Count - 1, typeIndex);
    }

    /// <summary>
    /// Returns an allocation to the allocator.
    /// </summary>
    /// <param name="allocation">The allocation to free.</param>
    public void Free(VulkanMemoryAllocation allocation)
    {
        if (allocation.BlockIndex < 0)
        {
            _context.Vk.FreeMemory(_context.Device, allocation.Memory, null);
            return;
        }

        _blocks[allocation.BlockIndex].Free(allocation.Offset, allocation.Size);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        foreach (VulkanMemoryBlock block in _blocks)
        {
            _context.Vk.FreeMemory(_context.Device, block.Memory, null);
        }

        _blocks.Clear();
    }

    private DeviceMemory AllocateMemory(ulong size, uint typeIndex, MemoryPropertyFlags properties, out byte* mapped)
    {
        MemoryAllocateFlagsInfo flagsInfo = new()
        {
            SType	= StructureType.MemoryAllocateFlagsInfo,
            Flags	= MemoryAllocateFlags.DeviceAddressBit,
        };

        MemoryAllocateInfo allocateInfo = new()
        {
            SType			= StructureType.MemoryAllocateInfo,
            PNext			= &flagsInfo,
            AllocationSize	= size,
            MemoryTypeIndex	= typeIndex,
        };

        VulkanContext.Check(_context.Vk.AllocateMemory(_context.Device, in allocateInfo, null, out DeviceMemory memory), $"allocate {size / (1024 * 1024)} MB of GPU memory. The GPU may be out of memory");

        mapped = null;

        if ((properties & MemoryPropertyFlags.HostVisibleBit) != 0)
        {
            void* pointer;
            VulkanContext.Check(_context.Vk.MapMemory(_context.Device, memory, 0, size, 0, &pointer), "map GPU memory");
            mapped = (byte*)pointer;
        }

        return memory;
    }
}
