using Silk.NET.Vulkan;

namespace RedFox.Graphics3D.Vulkan;

/// <summary>
/// A binary semaphore that can be shared with another API through an OS handle.
/// </summary>
public sealed unsafe class VulkanExportedSemaphore : IDisposable
{
    private readonly VulkanContext _context;
    private readonly Silk.NET.Vulkan.Semaphore _semaphore;

    /// <summary>
    /// Gets the Vulkan semaphore.
    /// </summary>
    public Silk.NET.Vulkan.Semaphore Semaphore => _semaphore;

    /// <summary>
    /// Gets the exported NT handle on Windows or file descriptor elsewhere. The importer takes ownership.
    /// </summary>
    public nint Handle { get; }

    /// <summary>
    /// Initializes a new instance of the <see cref="VulkanExportedSemaphore"/> class.
    /// </summary>
    /// <param name="context">The Vulkan context that owns the semaphore.</param>
    public VulkanExportedSemaphore(VulkanContext context)
    {
        _context = context;

        ExternalSemaphoreHandleTypeFlags handleType = OperatingSystem.IsWindows() ? ExternalSemaphoreHandleTypeFlags.OpaqueWin32Bit : ExternalSemaphoreHandleTypeFlags.OpaqueFDBit;

        ExportSemaphoreCreateInfo exportInfo = new()
        {
            SType		= StructureType.ExportSemaphoreCreateInfo,
            HandleTypes	= handleType,
        };

        SemaphoreCreateInfo createInfo = new()
        {
            SType	= StructureType.SemaphoreCreateInfo,
            PNext	= &exportInfo,
        };

        VulkanContext.Check(context.Vk.CreateSemaphore(context.Device, in createInfo, null, out _semaphore), "create a shared semaphore");

        Handle = ExportHandle(handleType);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _context.Vk.DestroySemaphore(_context.Device, _semaphore, null);
    }

    private nint ExportHandle(ExternalSemaphoreHandleTypeFlags handleType)
    {
        if (_context.ExternalSemaphoreWin32 != null)
        {
            SemaphoreGetWin32HandleInfoKHR info = new()
            {
                SType		= StructureType.SemaphoreGetWin32HandleInfoKhr,
                Semaphore	= _semaphore,
                HandleType	= handleType,
            };

            nint handle;
            VulkanContext.Check(_context.ExternalSemaphoreWin32.GetSemaphoreWin32Handle(_context.Device, &info, &handle), "export a shared semaphore");
            return handle;
        }

        SemaphoreGetFdInfoKHR fdInfo = new()
        {
            SType		= StructureType.SemaphoreGetFDInfoKhr,
            Semaphore	= _semaphore,
            HandleType	= handleType,
        };

        int fd;
        VulkanContext.Check(_context.ExternalSemaphoreFd!.GetSemaphoreF(_context.Device, &fdInfo, &fd), "export a shared semaphore");
        return fd;
    }
}
