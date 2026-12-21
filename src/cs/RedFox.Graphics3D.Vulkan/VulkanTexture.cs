using RedFox.Graphics3D.Rendering;
using RedFox.Imaging.Primitives;
using Silk.NET.Vulkan;

namespace RedFox.Graphics3D.Vulkan;

/// <summary>
/// A Vulkan image with the views the renderer samples and renders through.
/// </summary>
public sealed unsafe class VulkanTexture : IGpuTexture
{
    private readonly VulkanGraphicsDevice _device;
    private readonly VulkanMemoryAllocation? _allocation;
    private readonly ImageView[] _attachmentViews;
    private readonly ImageViewType _viewType;

    /// <summary>
    /// Gets the Vulkan image.
    /// </summary>
    public Image Image { get; }

    /// <summary>
    /// Gets the view used for sampling.
    /// </summary>
    public ImageView View { get; private set; }

    /// <summary>
    /// Gets the Vulkan format.
    /// </summary>
    public Format VulkanFormat { get; }

    /// <summary>
    /// Gets the renderer format.
    /// </summary>
    public ImageFormat Format { get; }

    /// <summary>
    /// Gets the width of mip 0 in pixels.
    /// </summary>
    public int Width { get; }

    /// <summary>
    /// Gets the height of mip 0 in pixels.
    /// </summary>
    public int Height { get; }

    /// <summary>
    /// Gets the number of mip levels.
    /// </summary>
    public int MipLevels { get; }

    /// <summary>
    /// Gets the number of array layers, six for a cubemap.
    /// </summary>
    public int LayerCount { get; }

    /// <summary>
    /// Gets the number of samples per pixel.
    /// </summary>
    public int SampleCount { get; }

    /// <summary>
    /// Gets the texture usage.
    /// </summary>
    public TextureUsage Usage { get; }

    /// <summary>
    /// Gets whether the texture holds depth.
    /// </summary>
    public bool IsDepth { get; }

    /// <summary>
    /// Gets whether the texture is sampled with nearest filtering and clamped addressing, as buffer data is.
    /// </summary>
    public bool UsesPointSampling { get; }

    /// <summary>
    /// Gets or sets the layout the image is in once all recorded commands have run.
    /// </summary>
    public ImageLayout Layout { get; set; }

    /// <summary>
    /// Gets the image aspect of the texture.
    /// </summary>
    public ImageAspectFlags Aspect => IsDepth ? ImageAspectFlags.DepthBit : ImageAspectFlags.ColorBit;

    /// <inheritdoc />
    public bool IsDisposed { get; private set; }

    /// <summary>
    /// Initializes a new instance of the <see cref="VulkanTexture"/> class.
    /// </summary>
    /// <param name="device">The owning device.</param>
    /// <param name="image">The image.</param>
    /// <param name="allocation">The image memory, or <see langword="null"/> when the image is owned elsewhere.</param>
    /// <param name="vulkanFormat">The Vulkan format.</param>
    /// <param name="format">The renderer format.</param>
    /// <param name="width">The width of mip 0.</param>
    /// <param name="height">The height of mip 0.</param>
    /// <param name="mipLevels">The number of mip levels.</param>
    /// <param name="layerCount">The number of array layers.</param>
    /// <param name="sampleCount">The number of samples per pixel.</param>
    /// <param name="usage">The texture usage.</param>
    /// <param name="viewType">The type of the sampling view.</param>
    /// <param name="usesPointSampling">Whether the texture is sampled with nearest filtering.</param>
    public VulkanTexture(VulkanGraphicsDevice device, Image image, VulkanMemoryAllocation? allocation, Format vulkanFormat, ImageFormat format, int width, int height, int mipLevels, int layerCount, int sampleCount, TextureUsage usage, ImageViewType viewType, bool usesPointSampling)
    {
        _device				= device;
        _allocation			= allocation;
        Image				= image;
        VulkanFormat		= vulkanFormat;
        Format				= format;
        Width				= width;
        Height				= height;
        MipLevels			= mipLevels;
        LayerCount			= layerCount;
        SampleCount			= sampleCount;
        Usage				= usage;
        IsDepth				= VulkanFormats.IsDepth(vulkanFormat);
        UsesPointSampling	= usesPointSampling || IsDepth;
        Layout				= ImageLayout.Undefined;
        _viewType			= viewType;
        View				= CreateView(viewType, 0, mipLevels, 0, layerCount);
        _attachmentViews	= new ImageView[mipLevels * layerCount];
    }

    /// <summary>
    /// Gets a single mip and layer view for rendering into.
    /// </summary>
    /// <param name="mipLevel">The mip level.</param>
    /// <param name="layer">The array layer.</param>
    /// <returns>The view.</returns>
    public ImageView GetAttachmentView(int mipLevel, int layer)
    {
        int index = mipLevel * LayerCount + layer;

        if (_attachmentViews[index].Handle == 0)
        {
            _attachmentViews[index] = CreateView(ImageViewType.Type2D, mipLevel, 1, layer, 1);
        }

        return _attachmentViews[index];
    }

    /// <summary>
    /// Restricts sampling to a range of mip levels.
    /// </summary>
    /// <param name="baseMipLevel">The first mip level.</param>
    /// <param name="maxMipLevel">The last mip level.</param>
    public void SetMipRange(int baseMipLevel, int maxMipLevel)
    {
        ImageView previous = View;

        _device.DestroyLater(() => _device.Context.Vk.DestroyImageView(_device.Context.Device, previous, null));
        View = CreateView(_viewType, baseMipLevel, maxMipLevel - baseMipLevel + 1, 0, LayerCount);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (IsDisposed)
        {
            return;
        }

        IsDisposed = true;

        ImageView view					= View;
        ImageView[] attachmentViews		= _attachmentViews;
        Image image						= Image;
        VulkanMemoryAllocation? memory	= _allocation;

        _device.DestroyLater(() =>
        {
            VulkanContext context = _device.Context;

            context.Vk.DestroyImageView(context.Device, view, null);

            foreach (ImageView attachmentView in attachmentViews)
            {
                if (attachmentView.Handle != 0)
                {
                    context.Vk.DestroyImageView(context.Device, attachmentView, null);
                }
            }

            if (memory is { } allocation)
            {
                context.Vk.DestroyImage(context.Device, image, null);
                _device.Allocator.Free(allocation);
            }
        });
    }

    private ImageView CreateView(ImageViewType viewType, int baseMip, int mipCount, int baseLayer, int layerCount)
    {
        ImageViewCreateInfo viewInfo = new()
        {
            SType				= StructureType.ImageViewCreateInfo,
            Image				= Image,
            ViewType			= viewType,
            Format				= VulkanFormat,
            SubresourceRange	= new ImageSubresourceRange(Aspect, (uint)baseMip, (uint)mipCount, (uint)baseLayer, (uint)layerCount),
        };

        VulkanContext context = _device.Context;
        VulkanContext.Check(context.Vk.CreateImageView(context.Device, in viewInfo, null, out ImageView view), "create an image view");
        return view;
    }
}
