using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Rendering.Composition;
using RedFox.Graphics3D.Rendering;
using RedFox.Graphics3D.Vulkan;
using RedFox.Imaging.Primitives;
using Silk.NET.Vulkan;

namespace RedFox.Graphics3D.Avalonia;

/// <summary>
/// Presents frames rendered by a <see cref="VulkanGraphicsDevice"/> through the Avalonia Vulkan compositor.
/// </summary>
internal sealed partial class AvaloniaVulkanSurface : IAsyncDisposable
{
    private const int OffscreenSize = 64;

    private readonly ICompositionGpuInterop _interop;
    private readonly VulkanContext _context;
    private readonly CompositionDrawingSurface _surface;
    private readonly CompositionSurfaceVisual _visual;
    private readonly AvaloniaVulkanSurfaceFrame?[] _frames = new AvaloniaVulkanSurfaceFrame?[2];
    private int _nextFrame;
    private Task _present = Task.CompletedTask;
    private bool _disposed;

    /// <summary>
    /// Gets the graphics device that renders into the surface's default render target.
    /// </summary>
    public VulkanGraphicsDevice GraphicsDevice { get; }

    /// <summary>
    /// Gets whether a present is in progress.
    /// </summary>
    public bool IsPresenting => !_present.IsCompleted;

    /// <summary>
    /// Initializes a new instance of the <see cref="AvaloniaVulkanSurface"/> class hosted in the control's composition visual.
    /// </summary>
    /// <param name="control">The control to present into.</param>
    /// <param name="interop">The compositor interop.</param>
    /// <param name="graphicsDevice">The device to render with.</param>
    public AvaloniaVulkanSurface(Control control, ICompositionGpuInterop interop, VulkanGraphicsDevice graphicsDevice)
    {
        Compositor compositor = ElementComposition.GetElementVisual(control)!.Compositor;

        GraphicsDevice = graphicsDevice;

        _interop	= interop;
        _context	= graphicsDevice.Context;
        _surface	= compositor.CreateDrawingSurface();
        _visual		= compositor.CreateSurfaceVisual();

        _visual.Surface	= _surface;
        _visual.Size	= new global::Avalonia.Vector(control.Bounds.Width, control.Bounds.Height);

        ElementComposition.SetElementChildVisual(control, _visual);

        // Avalonia's Vulkan compositor paces frames with a sleep timer, which the default 15.6 ms timer resolution caps at 64 Hz.
        if (OperatingSystem.IsWindows())
        {
            TimeBeginPeriod(1);
        }
    }

    private static string ImageHandleType => OperatingSystem.IsWindows() ? KnownPlatformGraphicsExternalImageHandleTypes.VulkanOpaqueNtHandle : KnownPlatformGraphicsExternalImageHandleTypes.VulkanOpaquePosixFileDescriptor;

    private static string SemaphoreHandleType => OperatingSystem.IsWindows() ? KnownPlatformGraphicsExternalSemaphoreHandleTypes.VulkanOpaqueNtHandle : KnownPlatformGraphicsExternalSemaphoreHandleTypes.VulkanOpaquePosixFileDescriptor;

    /// <summary>
    /// Gets the interop used to share frames with the compositor.
    /// </summary>
    /// <returns>The interop.</returns>
    public static async Task<ICompositionGpuInterop> GetInteropAsync()
    {
        Compositor compositor = Compositor.TryGetDefaultCompositor()!;
        ICompositionGpuInterop? interop = await compositor.TryGetCompositionGpuInterop();

        if (interop == null || !interop.SupportedImageHandleTypes.Contains(ImageHandleType) || !interop.SupportedSemaphoreTypes.Contains(SemaphoreHandleType))
        {
            throw new InvalidOperationException("The 3D viewport needs Avalonia to render with Vulkan. Set the Vulkan rendering mode in the platform options and update your GPU driver.");
        }

        return interop;
    }

    /// <summary>
    /// Runs a render into a small offscreen image with the format surfaces use.
    /// </summary>
    /// <param name="graphicsDevice">The device to render with.</param>
    /// <param name="render">Renders into the device's default render target.</param>
    public static void RenderOffscreen(VulkanGraphicsDevice graphicsDevice, Action<int> render)
    {
        VulkanTexture texture = (VulkanTexture)graphicsDevice.CreateTexture(OffscreenSize, OffscreenSize, ImageFormat.B8G8R8A8Unorm, TextureUsage.RenderTarget | TextureUsage.Sampled);

        graphicsDevice.SetDefaultRenderTarget(texture);
        render(OffscreenSize);
        texture.Dispose();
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
    public Task PresentAsync(int width, int height, Action render) => _present = PresentFrameAsync(width, height, render);

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        _disposed = true;

        await _present;
        await DestroyFramesAsync();

        _surface.Dispose();

        if (OperatingSystem.IsWindows())
        {
            TimeEndPeriod(1);
        }
    }

    [System.Runtime.InteropServices.LibraryImport("winmm.dll", EntryPoint = "timeBeginPeriod")]
    private static partial uint TimeBeginPeriod(uint period);

    [System.Runtime.InteropServices.LibraryImport("winmm.dll", EntryPoint = "timeEndPeriod")]
    private static partial uint TimeEndPeriod(uint period);

    private async Task PresentFrameAsync(int width, int height, Action render)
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

        await WaitForCompositorAsync(frame);

        if (_disposed)
        {
            return;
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

    private async Task WaitForCompositorAsync(AvaloniaVulkanSurfaceFrame frame)
    {
        await frame.Update;

        if (frame.CompositorSignalPending)
        {
            GraphicsDevice.Execute(_ => { }, frame.CompositorFinished.Semaphore, default);
            frame.CompositorSignalPending = false;
        }
    }

    private async Task DestroyFramesAsync()
    {
        for (int i = 0; i < _frames.Length; i++)
        {
            if (_frames[i] is { } frame)
            {
                await WaitForCompositorAsync(frame);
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
