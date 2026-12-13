using Silk.NET.Vulkan;

namespace RedFox.Graphics3D.Vulkan;

/// <summary>
/// A sampler a pipeline reads, and the texture slot it currently reads from.
/// </summary>
/// <param name="Name">The sampler uniform name.</param>
/// <param name="Binding">The descriptor binding.</param>
/// <param name="ImageType">The image the sampler reads.</param>
public sealed record VulkanSamplerBinding(string Name, int Binding, VulkanImageType ImageType)
{
    /// <summary>
    /// Gets or sets the stages that read the sampler.
    /// </summary>
    public ShaderStageFlags Stages { get; set; }

    /// <summary>
    /// Gets or sets the texture slot the sampler reads, as set through the sampler uniform.
    /// </summary>
    public int Slot { get; set; }
}
