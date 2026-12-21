using Silk.NET.Vulkan;

namespace RedFox.Graphics3D.Vulkan;

/// <summary>
/// A range of device memory handed out by <see cref="VulkanMemoryAllocator"/>.
/// </summary>
/// <param name="Memory">The device memory the range lives in.</param>
/// <param name="Offset">The byte offset of the range.</param>
/// <param name="Size">The byte size of the range.</param>
/// <param name="MappedPointer">The host address of the range, or null when the memory is not host visible.</param>
/// <param name="BlockIndex">The allocator block that owns the range, or -1 for a dedicated allocation.</param>
/// <param name="MemoryTypeIndex">The memory type of the range.</param>
public readonly record struct VulkanMemoryAllocation(DeviceMemory Memory, ulong Offset, ulong Size, nint MappedPointer, int BlockIndex, uint MemoryTypeIndex);
