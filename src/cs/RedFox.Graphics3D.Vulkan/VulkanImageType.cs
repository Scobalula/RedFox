namespace RedFox.Graphics3D.Vulkan;

/// <summary>
/// Describes the image a shader sampler reads.
/// </summary>
/// <param name="Dimension">The SPIR-V image dimension, where 1 is 2D and 3 is a cube.</param>
/// <param name="IsArrayed">Whether the sampler reads an array image.</param>
/// <param name="IsDepth">Whether the sampler compares depth.</param>
/// <param name="IsInteger">Whether the sampler returns integers.</param>
public readonly record struct VulkanImageType(int Dimension, bool IsArrayed, bool IsDepth, bool IsInteger);
