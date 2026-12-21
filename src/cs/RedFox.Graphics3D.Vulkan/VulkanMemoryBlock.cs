using Silk.NET.Vulkan;

namespace RedFox.Graphics3D.Vulkan;

/// <summary>
/// A device memory block that <see cref="VulkanMemoryAllocator"/> hands out ranges from.
/// </summary>
internal sealed unsafe class VulkanMemoryBlock(DeviceMemory memory, uint typeIndex, bool isImage, byte* mapped)
{
    private readonly SortedList<ulong, ulong> _freeRanges = new() { [0] = VulkanMemoryAllocator.BlockSize };

    public DeviceMemory Memory { get; } = memory;

    public uint TypeIndex { get; } = typeIndex;

    public bool IsImage { get; } = isImage;

    public byte* Mapped { get; } = mapped;

    public bool TryAllocate(ulong size, ulong alignment, out ulong offset)
    {
        for (int i = 0; i < _freeRanges.Count; i++)
        {
            ulong start		= _freeRanges.Keys[i];
            ulong length	= _freeRanges.Values[i];
            ulong aligned	= (start + alignment - 1) / alignment * alignment;

            if (aligned + size > start + length)
            {
                continue;
            }

            _freeRanges.RemoveAt(i);

            if (aligned > start)
            {
                _freeRanges[start] = aligned - start;
            }

            if (aligned + size < start + length)
            {
                _freeRanges[aligned + size] = start + length - aligned - size;
            }

            offset = aligned;
            return true;
        }

        offset = 0;
        return false;
    }

    public void Free(ulong offset, ulong size)
    {
        _freeRanges[offset] = size;

        int index = _freeRanges.IndexOfKey(offset);

        if (index + 1 < _freeRanges.Count && offset + size == _freeRanges.Keys[index + 1])
        {
            _freeRanges[offset] = size + _freeRanges.Values[index + 1];
            _freeRanges.RemoveAt(index + 1);
        }

        if (index > 0 && _freeRanges.Keys[index - 1] + _freeRanges.Values[index - 1] == offset)
        {
            _freeRanges[_freeRanges.Keys[index - 1]] = _freeRanges.Values[index - 1] + _freeRanges[offset];
            _freeRanges.RemoveAt(index);
        }
    }
}
