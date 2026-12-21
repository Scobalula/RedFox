using Silk.NET.Vulkan;

namespace RedFox.Graphics3D.Vulkan;

/// <summary>
/// The render state a graphics pipeline is built for, beyond what its pipeline state fixes.
/// </summary>
/// <param name="ColorFormat">The colour attachment format, or undefined for depth-only targets.</param>
/// <param name="DepthFormat">The depth attachment format, or undefined for colour-only targets.</param>
/// <param name="SampleCount">The number of samples per pixel.</param>
/// <param name="CounterClockwiseFront">Whether counter-clockwise triangles face the front.</param>
/// <param name="ShadowPass">Whether the pipeline renders a shadow map.</param>
public readonly record struct VulkanPipelineKey(Format ColorFormat, Format DepthFormat, int SampleCount, bool CounterClockwiseFront, bool ShadowPass);
