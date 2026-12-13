using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Rendering.Composition;
using RedFox.Graphics3D.Vulkan;
using Silk.NET.Vulkan;

namespace RedFox.Graphics3D.Avalonia;

/// <summary>
/// Presents frames rendered by a <see cref="VulkanGraphicsDevice"/> through the Avalonia Vulkan compositor.
/// </summary>
internal sealed partial class AvaloniaVulkanSurface : IDisposable
{
    private readonly ICompositionGpuInterop _interop;
    private readonly VulkanContext _context;
    private readonly CompositionDrawingSurface _surface;
    private readonly CompositionSurfaceVisual _visual;
    private readonly AvaloniaVulkanSurfaceFrame?[] _frames = new AvaloniaVulkanSurfaceFrame?[2];
    private int _nextFrame;

    /// <summary>
    /// Gets the graphics device that renders into the surface's default render target.
    /// </summary>
    public VulkanGraphicsDevice GraphicsDevice { get; }

    private AvaloniaVulkanSurface(Control control, ICompositionGpuInterop interop)
    {
        Compositor compositor = ElementComposition.GetElementVisual(control)!.Compositor;

        _interop	= interop;
        _context	= new VulkanContext(interop.DeviceUuid);
        _surface	= compositor.CreateDrawingSurface();
        _visual		= compositor.CreateSurfaceVisual();

        _visual.Surface	= _surface;
        _visual.Size	= new global::Avalonia.Vector(control.Bounds.Width, control.Bounds.Height);

        ElementComposition.SetElementChildVisual(control, _visual);

        GraphicsDevice = new VulkanGraphicsDevice(_context);

        // Avalonia's Vulkan compositor paces frames with a sleep timer, which the default 15.6 ms timer resolution caps at 64 Hz.
        if (OperatingSystem.IsWindows())
        {
            TimeBeginPeriod(1);
        }
    }

    private static string ImageHandleType => OperatingSystem.IsWindows() ? KnownPlatformGraphicsExternalImageHandleTypes.VulkanOpaqueNtHandle : KnownPlatformGraphicsExternalImageHandleTypes.VulkanOpaquePosixFileDescriptor;

    private static string SemaphoreHandleType => OperatingSystem.IsWindows() ? KnownPlatformGraphicsExternalSemaphoreHandleTypes.VulkanOpaqueNtHandle : KnownPlatformGraphicsExternalSemaphoreHandleTypes.VulkanOpaquePosixFileDescriptor;

    /// <summary>
    /// Creates a surface hosted in the control's composition visual.
    /// </summary>
    /// <param name="control">The control to present into.</param>
    /// <returns>The surface.</returns>
    public static async Task<AvaloniaVulkanSurface> CreateAsync(Control control)
    {
        Compositor compositor = ElementComposition.GetElementVisual(control)!.Compositor;
        ICompositionGpuInterop? interop = await compositor.TryGetCompositionGpuInterop();

        if (interop == null || !interop.SupportedImageHandleTypes.Contains(ImageHandleType) || !interop.SupportedSemaphoreTypes.Contains(SemaphoreHandleType))
        {
            throw new InvalidOperationException("The 3D viewport needs Avalonia to render with Vulkan. Set the Vulkan rendering mode in the platform options and update your GPU driver.");
        }

        return new AvaloniaVulkanSurface(control, interop);
    }

    /// <summary>
    /// Resizes the visual that shows the surface.
    /// </summary>
    /// <param name="size">The size in device independent pixels.</param>
    public void Resize(Size size) => _visual.Size = new global::Avalonia.Vector(size.Width, size.Height);

    /// <summary>
    /// Renders a frame and hands it to the compositor without waiting for the compositor to show it.
    /// </summary>
    /// <param name="width">The frame width in pixels.</param>
    /// <param name="height">The frame height in pixels.</param>
    /// <param name="render">Renders into the device's default render target.</param>
    /// <returns>A task that completes once the frame is submitted.</returns>
    public async Task PresentAsync(int width, int height, Action render)
    {
        AvaloniaVulkanSurfaceFrame? frame = _frames[_nextFrame];

        if (frame == null || frame.Image.Width != width || frame.Image.Height != height)
        {
            await DestroyFramesAsync();

            for (int i = 0; i < _frames.Length; i++)
            {
                _frames[i] = CreateFrame(width, height);
            }

            frame = _frames[_nextFrame]!;
        }

        await frame.Update;

        if (frame.CompositorSignalPending)
        {
            GraphicsDevice.Execute(_ => { }, frame.CompositorFinished.Semaphore, default);
            frame.CompositorSignalPending = false;
        }

        VulkanTexture texture = frame.Texture;

        texture.Layout = ImageLayout.Undefined;
        GraphicsDevice.SetDefaultRenderTarget(texture);
        render();
        GraphicsDevice.Execute(commandBuffer => GraphicsDevice.Transition(commandBuffer, texture, ImageLayout.ShaderReadOnlyOptimal), default, frame.RenderFinished.Semaphore);

        frame.Update					= _surface.UpdateWithSemaphoresAsync(frame.ImportedImage, frame.ImportedRenderFinished, frame.ImportedCompositorFinished);
        frame.CompositorSignalPending	= true;
        _nextFrame						= (_nextFrame + 1) % _frames.Length;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        _context.Vk.DeviceWaitIdle(_context.Device);

        for (int i = 0; i < _frames.Length; i++)
        {
            DestroyFrame(_frames[i]);
            _frames[i] = null;
        }

        GraphicsDevice.Dispose();
        _surface.Dispose();
        _context.Dispose();

        if (OperatingSystem.IsWindows())
        {
            TimeEndPeriod(1);
        }
    }

    [System.Runtime.InteropServices.LibraryImport("winmm.dll", EntryPoint = "timeBeginPeriod")]
    private static partial uint TimeBeginPeriod(uint period);

    [System.Runtime.InteropServices.LibraryImport("winmm.dll", EntryPoint = "timeEndPeriod")]
    private static partial uint TimeEndPeriod(uint period);

    private AvaloniaVulkanSurfaceFrame CreateFrame(int width, int height)
    {
        VulkanExportedImage image = new(_context, width, height, Format.B8G8R8A8Unorm);
        VulkanTexture texture = GraphicsDevice.WrapImage(image.Image, Format.B8G8R8A8Unorm, width, height);
        VulkanExportedSemaphore renderFinished = new(_context);
        VulkanExportedSemaphore compositorFinished = new(_context);

        PlatformGraphicsExternalImageProperties properties = new()
        {
            Width				= width,
            Height				= height,
            Format				= PlatformGraphicsExternalImageFormat.B8G8R8A8UNorm,
            MemorySize			= image.MemorySize,
            TopLeftOrigin		= false,
            VulkanProperties	= new PlatformGraphicsExternalImageVulkanProperties { Layout = (int)ImageLayout.ShaderReadOnlyOptimal },
        };

        ICompositionImportedGpuImage importedImage = _interop.ImportImage(new PlatformHandle(image.Handle, ImageHandleType), properties);
        ICompositionImportedGpuSemaphore importedRenderFinished = _interop.ImportSemaphore(new PlatformHandle(renderFinished.Handle, SemaphoreHandleType));
        ICompositionImportedGpuSemaphore importedCompositorFinished = _interop.ImportSemaphore(new PlatformHandle(compositorFinished.Handle, SemaphoreHandleType));

        return new AvaloniaVulkanSurfaceFrame(image, texture, importedImage, renderFinished, importedRenderFinished, compositorFinished, importedCompositorFinished);
    }

    private async Task DestroyFramesAsync()
    {
        for (int i = 0; i < _frames.Length; i++)
        {
            if (_frames[i] is { } frame)
            {
                await frame.Update;
            }
        }

        _context.Vk.DeviceWaitIdle(_context.Device);

        for (int i = 0; i < _frames.Length; i++)
        {
            DestroyFrame(_frames[i]);
            _frames[i] = null;
        }

        _nextFrame = 0;
    }

    private void DestroyFrame(AvaloniaVulkanSurfaceFrame? frame)
    {
        if (frame == null)
        {
            return;
        }

        frame.ImportedImage.DisposeAsync();
        frame.ImportedRenderFinished.DisposeAsync();
        frame.ImportedCompositorFinished.DisposeAsync();
        frame.Texture.Dispose();
        GraphicsDevice.FlushUploads();
        frame.Image.Dispose();
        frame.RenderFinished.Dispose();
        frame.CompositorFinished.Dispose();
    }
}
