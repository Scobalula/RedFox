using Avalonia.Rendering.Composition;
using RedFox.Graphics3D.Vulkan;

namespace RedFox.Graphics3D.Avalonia;

/// <summary>
/// One of the images an <see cref="AvaloniaVulkanSurface"/> cycles through, with the semaphores that order it against the compositor.
/// </summary>
internal sealed class AvaloniaVulkanSurfaceFrame(VulkanExportedImage image, VulkanTexture texture, ICompositionImportedGpuImage importedImage, VulkanExportedSemaphore renderFinished, ICompositionImportedGpuSemaphore importedRenderFinished, VulkanExportedSemaphore compositorFinished, ICompositionImportedGpuSemaphore importedCompositorFinished)
{
    public VulkanExportedImage Image { get; } = image;

    public VulkanTexture Texture { get; } = texture;

    public ICompositionImportedGpuImage ImportedImage { get; } = importedImage;

    public VulkanExportedSemaphore RenderFinished { get; } = renderFinished;

    public ICompositionImportedGpuSemaphore ImportedRenderFinished { get; } = importedRenderFinished;

    public VulkanExportedSemaphore CompositorFinished { get; } = compositorFinished;

    public ICompositionImportedGpuSemaphore ImportedCompositorFinished { get; } = importedCompositorFinished;

    public Task Update { get; set; } = Task.CompletedTask;

    public bool CompositorSignalPending { get; set; }
}
