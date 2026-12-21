using Silk.NET.Vulkan;

namespace RedFox.Graphics3D.Vulkan;

/// <summary>
/// A colour image whose memory can be shared with another API or process through an OS handle.
/// </summary>
public sealed unsafe class VulkanExportedImage : IDisposable
{
    private readonly VulkanContext _context;
    private readonly Image _image;
    private readonly DeviceMemory _memory;

    /// <summary>
    /// Gets the Vulkan image.
    /// </summary>
    public Image Image => _image;

    /// <summary>
    /// Gets the image width in pixels.
    /// </summary>
    public int Width { get; }

    /// <summary>
    /// Gets the image height in pixels.
    /// </summary>
    public int Height { get; }

    /// <summary>
    /// Gets the size of the image memory in bytes.
    /// </summary>
    public ulong MemorySize { get; }

    /// <summary>
    /// Gets the exported NT handle on Windows or file descriptor elsewhere. The importer takes ownership.
    /// </summary>
    public nint Handle { get; }

    /// <summary>
    /// Initializes a new instance of the <see cref="VulkanExportedImage"/> class.
    /// </summary>
    /// <param name="context">The Vulkan context that owns the image.</param>
    /// <param name="width">The image width in pixels.</param>
    /// <param name="height">The image height in pixels.</param>
    /// <param name="format">The image format.</param>
    public VulkanExportedImage(VulkanContext context, int width, int height, Format format)
    {
        _context	= context;
        Width		= width;
        Height		= height;

        ExternalMemoryHandleTypeFlags handleType = OperatingSystem.IsWindows() ? ExternalMemoryHandleTypeFlags.OpaqueWin32Bit : ExternalMemoryHandleTypeFlags.OpaqueFDBit;

        ExternalMemoryImageCreateInfo externalInfo = new()
        {
            SType		= StructureType.ExternalMemoryImageCreateInfo,
            HandleTypes	= handleType,
        };

        ImageCreateInfo imageInfo = new()
        {
            SType			= StructureType.ImageCreateInfo,
            PNext			= &externalInfo,
            ImageType		= ImageType.Type2D,
            Format			= format,
            Extent			= new Extent3D((uint)width, (uint)height, 1),
            MipLevels		= 1,
            ArrayLayers		= 1,
            Samples			= SampleCountFlags.Count1Bit,
            Tiling			= ImageTiling.Optimal,
            Usage			= ImageUsageFlags.ColorAttachmentBit | ImageUsageFlags.TransferDstBit | ImageUsageFlags.TransferSrcBit | ImageUsageFlags.StorageBit | ImageUsageFlags.SampledBit,
            SharingMode		= SharingMode.Exclusive,
            InitialLayout	= ImageLayout.Undefined,
        };

        Vk vk = context.Vk;

        VulkanContext.Check(vk.CreateImage(context.Device, in imageInfo, null, out _image), "create a shared image");
        vk.GetImageMemoryRequirements(context.Device, _image, out MemoryRequirements requirements);

        MemoryDedicatedAllocateInfo dedicatedInfo = new()
        {
            SType	= StructureType.MemoryDedicatedAllocateInfo,
            Image	= _image,
        };

        ExportMemoryAllocateInfo exportInfo = new()
        {
            SType		= StructureType.ExportMemoryAllocateInfo,
            PNext		= &dedicatedInfo,
            HandleTypes	= handleType,
        };

        MemoryAllocateInfo allocateInfo = new()
        {
            SType			= StructureType.MemoryAllocateInfo,
            PNext			= &exportInfo,
            AllocationSize	= requirements.Size,
            MemoryTypeIndex	= context.FindMemoryType(requirements.MemoryTypeBits, MemoryPropertyFlags.DeviceLocalBit),
        };

        VulkanContext.Check(vk.AllocateMemory(context.Device, in allocateInfo, null, out _memory), "allocate shared image memory");
        VulkanContext.Check(vk.BindImageMemory(context.Device, _image, _memory, 0), "bind shared image memory");

        MemorySize	= requirements.Size;
        Handle		= ExportHandle(handleType);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _context.Vk.DestroyImage(_context.Device, _image, null);
        _context.Vk.FreeMemory(_context.Device, _memory, null);
    }

    private nint ExportHandle(ExternalMemoryHandleTypeFlags handleType)
    {
        if (_context.ExternalMemoryWin32 != null)
        {
            MemoryGetWin32HandleInfoKHR info = new()
            {
                SType		= StructureType.MemoryGetWin32HandleInfoKhr,
                Memory		= _memory,
                HandleType	= handleType,
            };

            nint handle;
            VulkanContext.Check(_context.ExternalMemoryWin32.GetMemoryWin32Handle(_context.Device, &info, &handle), "export shared image memory");
            return handle;
        }

        MemoryGetFdInfoKHR fdInfo = new()
        {
            SType		= StructureType.MemoryGetFDInfoKhr,
            Memory		= _memory,
            HandleType	= handleType,
        };

        int fd;
        VulkanContext.Check(_context.ExternalMemoryFd!.GetMemoryF(_context.Device, &fdInfo, &fd), "export shared image memory");
        return fd;
    }
}
