using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using RedFox.Graphics3D.Rendering;
using RedFox.Graphics3D.Rendering.Hosting;
using RedFox.Graphics3D.Rendering.Materials;
using RedFox.Graphics3D.Vulkan;
using RedFox.Imaging;
using RedFox.Imaging.Primitives;

namespace RedFox.Graphics3D.Avalonia;

/// <summary>
/// Renders image and scene thumbnails offscreen with Vulkan on a background thread.
/// </summary>
public sealed class AvaloniaVulkanThumbnailRenderer : IDisposable
{
    private static readonly ImageViewOptions ImageOptions = new(new System.Numerics.Vector4(1.0f, 1.0f, 1.0f, 0.0f), 0.0f, true, false, false);

    private const int MaxLoadingFrames = 600;

    private readonly Lock _gate = new();
    private readonly VulkanContext _context;
    private readonly VulkanGraphicsDevice _graphicsDevice;
    private readonly VulkanTexture _colorTexture;
    private readonly ImageRenderer _imageRenderer;
    private readonly SceneRenderer _sceneRenderer;
    private bool _disposed;

    /// <summary>
    /// Gets the width and height of scene thumbnails, and the maximum size of image thumbnails, in pixels.
    /// </summary>
    public int ThumbnailSize { get; }

    /// <summary>
    /// Initializes a new instance of the <see cref="AvaloniaVulkanThumbnailRenderer"/> class.
    /// </summary>
    /// <param name="thumbnailSize">The thumbnail size in pixels.</param>
    public AvaloniaVulkanThumbnailRenderer(int thumbnailSize)
    {
        ThumbnailSize	= thumbnailSize;
        _context		= new VulkanContext(null);
        _graphicsDevice	= new VulkanGraphicsDevice(_context);
        _colorTexture	= (VulkanTexture)_graphicsDevice.CreateTexture(thumbnailSize, thumbnailSize, ImageFormat.R8G8B8A8Unorm, TextureUsage.RenderTarget | TextureUsage.Sampled);
        _imageRenderer	= new ImageRenderer(_graphicsDevice, default);
        _sceneRenderer	= new SceneRenderer(_graphicsDevice, System.Numerics.Vector4.Zero, new System.Numerics.Vector3(0.13f, 0.13f, 0.16f), new System.Numerics.Vector3(-0.4f, -1.0f, -0.2f), System.Numerics.Vector3.One, 0.8f, true, SkinningMode.Linear);

        ((MaterialTypeRegistry)_graphicsDevice.MaterialTypes).KeepUnusedPipelines = true;

        _graphicsDevice.SetDefaultRenderTarget(_colorTexture);
        _sceneRenderer.ShadowQuality		= ShadowQuality.Off;
        _sceneRenderer.RayTracingQuality	= RayTracingQuality.Off;
        _sceneRenderer.Initialize();
    }

    /// <summary>
    /// Renders an image thumbnail.
    /// </summary>
    /// <param name="image">The image to render.</param>
    /// <returns>The thumbnail, or <see langword="null"/> when the graphics device cannot draw the image's format.</returns>
    public Task<Bitmap?> RenderImageAsync(Image image) => Task.Run(() => RenderImage(image));

    /// <summary>
    /// Renders views of a scene, orbiting the camera evenly between each view.
    /// </summary>
    /// <param name="viewport">The viewport holding the scene and its fitted camera.</param>
    /// <param name="viewCount">The number of views to render.</param>
    /// <returns>The views.</returns>
    public Task<Bitmap[]?> RenderSceneAsync(SceneViewportController viewport, int viewCount) => Task.Run(() => RenderScene(viewport, viewCount));

    /// <inheritdoc/>
    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _imageRenderer.Dispose();
            _sceneRenderer.Dispose();
            (_graphicsDevice.MaterialTypes as MaterialTypeRegistry)?.ReleaseUnusedPipelines();
            _colorTexture.Dispose();
            _graphicsDevice.Dispose();
            _context.Dispose();
        }
    }

    private Bitmap? RenderImage(Image image)
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return null;
            }

            int mipLevel = 0;

            while (mipLevel + 1 < image.MipLevels && Math.Max(image.Width >> (mipLevel + 1), image.Height >> (mipLevel + 1)) >= ThumbnailSize)
            {
                mipLevel++;
            }

            ImageSlice slice	= image.GetSlice(mipLevel);
            float zoom			= Math.Min(1.0f, (float)ThumbnailSize / Math.Max(slice.Width, slice.Height));
            int width			= Math.Max(1, (int)(slice.Width * zoom));
            int height			= Math.Max(1, (int)(slice.Height * zoom));

            _imageRenderer.Resize(width, height);

            do
            {
                _imageRenderer.Render(slice, null, System.Numerics.Vector2.Zero, zoom, ImageOptions);
            }
            while (_imageRenderer.IsTextureUploadPending);

            return _imageRenderer.IsSliceSupported ? ReadBitmap(width, height) : null;
        }
    }

    private Bitmap[]? RenderScene(SceneViewportController viewport, int viewCount)
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return null;
            }

            try
            {
                Bitmap[] views = new Bitmap[viewCount];

                _sceneRenderer.Resize(ThumbnailSize, ThumbnailSize);

                for (int frame = 0; frame < MaxLoadingFrames; frame++)
                {
                    viewport.UpdateAndRender(_sceneRenderer, 0.0f);

                    if (!_sceneRenderer.HasPendingWork)
                    {
                        break;
                    }
                }

                for (int i = 0; i < viewCount; i++)
                {
                    if (i > 0)
                    {
                        viewport.Camera.YawRadians += MathF.Tau / viewCount;
                        viewport.Camera.ApplyOrbit();
                        viewport.UpdateAndRender(_sceneRenderer, 0.0f);
                    }

                    views[i] = ReadBitmap(ThumbnailSize, ThumbnailSize);
                }

                return views;
            }
            finally
            {
                _sceneRenderer.ReleaseResources(viewport.Scene);
            }
        }
    }

    private unsafe Bitmap ReadBitmap(int width, int height)
    {
        byte[] pixels = _graphicsDevice.ReadPixels(_colorTexture);
        WriteableBitmap bitmap = new(new PixelSize(width, height), new Vector(96, 96), PixelFormats.Rgba8888, AlphaFormat.Premul);
        using ILockedFramebuffer frame = bitmap.Lock();
        int sourceRowLength = ThumbnailSize * 4;
        int rowLength = width * 4;

        fixed (byte* source = pixels)
        {
            for (int y = 0; y < height; y++)
            {
                System.Buffer.MemoryCopy(source + (height - 1 - y) * sourceRowLength, (byte*)frame.Address + y * frame.RowBytes, frame.RowBytes, rowLength);
            }
        }

        return bitmap;
    }
}
