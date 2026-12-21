using RedFox.Graphics3D.Rendering;

namespace RedFox.Graphics3D.Vulkan;

/// <summary>
/// A colour and depth attachment pair to render into.
/// </summary>
/// <param name="colorTexture">The colour attachment, if any.</param>
/// <param name="colorMipLevel">The mip level of the colour attachment.</param>
/// <param name="colorLayer">The array layer of the colour attachment.</param>
/// <param name="depthTexture">The depth attachment, if any.</param>
/// <param name="depthLayer">The array layer of the depth attachment.</param>
public sealed class VulkanRenderTarget(VulkanTexture? colorTexture, int colorMipLevel, int colorLayer, VulkanTexture? depthTexture, int depthLayer) : IGpuRenderTarget
{
    /// <summary>
    /// Gets the colour attachment.
    /// </summary>
    public VulkanTexture? ColorTexture { get; } = colorTexture;

    /// <summary>
    /// Gets the mip level of the colour attachment.
    /// </summary>
    public int ColorMipLevel { get; } = colorMipLevel;

    /// <summary>
    /// Gets the array layer of the colour attachment.
    /// </summary>
    public int ColorLayer { get; } = colorLayer;

    /// <summary>
    /// Gets the depth attachment.
    /// </summary>
    public VulkanTexture? DepthTexture { get; } = depthTexture;

    /// <summary>
    /// Gets the array layer of the depth attachment.
    /// </summary>
    public int DepthLayer { get; } = depthLayer;

    /// <summary>
    /// Gets the width of the attachments in pixels.
    /// </summary>
    public int Width => ColorTexture == null ? DepthTexture!.Width : Math.Max(1, ColorTexture.Width >> ColorMipLevel);

    /// <summary>
    /// Gets the height of the attachments in pixels.
    /// </summary>
    public int Height => ColorTexture == null ? DepthTexture!.Height : Math.Max(1, ColorTexture.Height >> ColorMipLevel);

    /// <summary>
    /// Gets the number of samples per pixel.
    /// </summary>
    public int SampleCount => ColorTexture?.SampleCount ?? DepthTexture!.SampleCount;

    /// <inheritdoc />
    public bool IsDisposed { get; private set; }

    /// <inheritdoc />
    public void Dispose()
    {
        IsDisposed = true;
    }
}
