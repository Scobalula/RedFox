namespace RedFox.Graphics3D.Vulkan;

/// <summary>
/// A member of a uniform block.
/// </summary>
/// <param name="Offset">The byte offset in the block.</param>
/// <param name="Size">The byte size of the whole member.</param>
/// <param name="ArrayStride">The byte stride between array elements, or 0 when the member is not an array.</param>
public readonly record struct VulkanUniformMember(int Offset, int Size, int ArrayStride);
