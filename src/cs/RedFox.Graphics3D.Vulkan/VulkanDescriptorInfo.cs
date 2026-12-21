using System.Runtime.InteropServices;
using Silk.NET.Vulkan;

namespace RedFox.Graphics3D.Vulkan;

/// <summary>
/// One descriptor in the data a pipeline's update template reads.
/// </summary>
[StructLayout(LayoutKind.Explicit)]
internal struct VulkanDescriptorInfo
{
    /// <summary>
    /// The buffer, for uniform and storage buffer bindings.
    /// </summary>
    [FieldOffset(0)]
    public DescriptorBufferInfo Buffer;

    /// <summary>
    /// The image, for sampler bindings.
    /// </summary>
    [FieldOffset(0)]
    public DescriptorImageInfo Image;
}
