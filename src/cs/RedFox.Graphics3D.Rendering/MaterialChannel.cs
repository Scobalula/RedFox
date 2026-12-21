namespace RedFox.Graphics3D.Rendering;

/// <summary>
/// Identifies which material channel surfaces are drawn with.
/// </summary>
public enum MaterialChannel
{
    /// <summary>
    /// The fully lit surface.
    /// </summary>
    Lit,

    /// <summary>
    /// The base color.
    /// </summary>
    BaseColor,

    /// <summary>
    /// The world-space normal after normal mapping.
    /// </summary>
    Normal,

    /// <summary>
    /// The roughness.
    /// </summary>
    Roughness,

    /// <summary>
    /// The specular color.
    /// </summary>
    Specular,

    /// <summary>
    /// The ambient occlusion.
    /// </summary>
    Occlusion,

    /// <summary>
    /// The emissive color.
    /// </summary>
    Emissive,
}
