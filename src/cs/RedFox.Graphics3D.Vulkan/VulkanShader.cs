using RedFox.Graphics3D.Rendering;

namespace RedFox.Graphics3D.Vulkan;

/// <summary>
/// A compiled shader stage. Vulkan modules are created per pipeline.
/// </summary>
/// <param name="stage">The shader stage.</param>
/// <param name="name">The shader name used in error messages.</param>
/// <param name="words">The SPIR-V words.</param>
public sealed class VulkanShader(ShaderStage stage, string name, uint[] words) : IGpuShader
{
    /// <summary>
    /// Gets the shader stage.
    /// </summary>
    public ShaderStage Stage { get; } = stage;

    /// <summary>
    /// Gets the shader name used in error messages.
    /// </summary>
    public string Name { get; } = name;

    /// <summary>
    /// Gets the SPIR-V words as compiled.
    /// </summary>
    public uint[] Words { get; } = words;

    /// <inheritdoc />
    public bool IsDisposed { get; private set; }

    /// <inheritdoc />
    public void Dispose()
    {
        IsDisposed = true;
    }
}
