using Silk.NET.Core.Native;
using Silk.NET.Vulkan;
using Silk.NET.Vulkan.Extensions.KHR;

namespace RedFox.Graphics3D.Vulkan;

/// <summary>
/// Owns the Vulkan instance, device and graphics queue used for rendering.
/// </summary>
public sealed unsafe class VulkanContext : IDisposable
{
    private const string DepthClipControlExtension = "VK_EXT_depth_clip_control";

    private static readonly string[] RayTracingExtensions = [KhrAccelerationStructure.ExtensionName, "VK_KHR_ray_query", KhrDeferredHostOperations.ExtensionName];

    private readonly Instance _instance;
    private readonly PhysicalDevice _physicalDevice;
    private readonly Device _device;
    private readonly Queue _queue;
    private readonly CommandPool _commandPool;

    /// <summary>
    /// Gets the Vulkan API.
    /// </summary>
    public Vk Vk { get; }

    /// <summary>
    /// Gets the logical device.
    /// </summary>
    public Device Device => _device;

    /// <summary>
    /// Gets the physical device.
    /// </summary>
    public PhysicalDevice PhysicalDevice => _physicalDevice;

    /// <summary>
    /// Gets the graphics and compute queue.
    /// </summary>
    public Queue Queue => _queue;

    /// <summary>
    /// Gets the queue family index of <see cref="Queue"/>.
    /// </summary>
    public uint QueueFamilyIndex { get; }

    /// <summary>
    /// Gets the command pool for <see cref="Queue"/>.
    /// </summary>
    public CommandPool CommandPool => _commandPool;

    /// <summary>
    /// Gets whether the device supports ray queries and acceleration structures.
    /// </summary>
    public bool SupportsRayTracing { get; }

    /// <summary>
    /// Gets the Win32 external memory extension, or <see langword="null"/> on other platforms.
    /// </summary>
    public KhrExternalMemoryWin32? ExternalMemoryWin32 { get; }

    /// <summary>
    /// Gets the POSIX external memory extension, or <see langword="null"/> on Windows.
    /// </summary>
    public KhrExternalMemoryFd? ExternalMemoryFd { get; }

    /// <summary>
    /// Gets the Win32 external semaphore extension, or <see langword="null"/> on other platforms.
    /// </summary>
    public KhrExternalSemaphoreWin32? ExternalSemaphoreWin32 { get; }

    /// <summary>
    /// Gets the POSIX external semaphore extension, or <see langword="null"/> on Windows.
    /// </summary>
    public KhrExternalSemaphoreFd? ExternalSemaphoreFd { get; }

    /// <summary>
    /// Gets the acceleration structure extension, or <see langword="null"/> when the GPU cannot ray trace.
    /// </summary>
    public KhrAccelerationStructure? AccelerationStructure { get; }

    /// <summary>
    /// Initializes a new instance of the <see cref="VulkanContext"/> class.
    /// </summary>
    /// <param name="deviceUuid">The UUID of the device to use, such as the one the UI compositor renders with, or <see langword="null"/> to pick the first suitable device.</param>
    public VulkanContext(byte[]? deviceUuid)
    {
        Vk = Vk.GetApi();

        _instance		= CreateInstance();
        _physicalDevice	= SelectPhysicalDevice(deviceUuid);
        QueueFamilyIndex	= FindQueueFamily();
        SupportsRayTracing	= RayTracingExtensions.All(HasDeviceExtension);
        _device			= CreateDevice();

        Vk.GetDeviceQueue(_device, QueueFamilyIndex, 0, out _queue);

        CommandPoolCreateInfo poolInfo = new()
        {
            SType				= StructureType.CommandPoolCreateInfo,
            Flags				= CommandPoolCreateFlags.ResetCommandBufferBit,
            QueueFamilyIndex	= QueueFamilyIndex,
        };

        Check(Vk.CreateCommandPool(_device, in poolInfo, null, out _commandPool), "create command pool");

        if (OperatingSystem.IsWindows())
        {
            ExternalMemoryWin32		= GetDeviceExtension<KhrExternalMemoryWin32>();
            ExternalSemaphoreWin32	= GetDeviceExtension<KhrExternalSemaphoreWin32>();
        }
        else
        {
            ExternalMemoryFd	= GetDeviceExtension<KhrExternalMemoryFd>();
            ExternalSemaphoreFd	= GetDeviceExtension<KhrExternalSemaphoreFd>();
        }

        if (SupportsRayTracing)
        {
            AccelerationStructure = GetDeviceExtension<KhrAccelerationStructure>();
        }
    }

    /// <summary>
    /// Finds a memory type index that matches the requested bits and properties.
    /// </summary>
    /// <param name="typeBits">The allowed memory type bits.</param>
    /// <param name="properties">The required memory properties.</param>
    /// <returns>The memory type index.</returns>
    public uint FindMemoryType(uint typeBits, MemoryPropertyFlags properties)
    {
        Vk.GetPhysicalDeviceMemoryProperties(_physicalDevice, out PhysicalDeviceMemoryProperties memory);

        for (uint i = 0; i < memory.MemoryTypeCount; i++)
        {
            if ((typeBits & (1u << (int)i)) != 0 && (memory.MemoryTypes[(int)i].PropertyFlags & properties) == properties)
            {
                return i;
            }
        }

        throw new InvalidOperationException($"The Vulkan device has no memory type with {properties}.");
    }

    /// <summary>
    /// Throws when a Vulkan call failed.
    /// </summary>
    /// <param name="result">The call result.</param>
    /// <param name="operation">What the call was doing, used in the error message.</param>
    public static void Check(Result result, string operation)
    {
        if (result != Result.Success)
        {
            throw new InvalidOperationException($"Vulkan failed to {operation}: {result}.");
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        Vk.DeviceWaitIdle(_device);
        Vk.DestroyCommandPool(_device, _commandPool, null);
        Vk.DestroyDevice(_device, null);
        Vk.DestroyInstance(_instance, null);
        Vk.Dispose();
    }

    private Instance CreateInstance()
    {
        byte* name = (byte*)SilkMarshal.StringToPtr("RedFox");

        try
        {
            ApplicationInfo appInfo = new()
            {
                SType				= StructureType.ApplicationInfo,
                PApplicationName	= name,
                PEngineName			= name,
                ApiVersion			= Vk.Version13,
            };

            InstanceCreateInfo createInfo = new()
            {
                SType				= StructureType.InstanceCreateInfo,
                PApplicationInfo	= &appInfo,
            };

            Check(Vk.CreateInstance(in createInfo, null, out Instance instance), "create an instance. Make sure your GPU driver supports Vulkan 1.3");
            return instance;
        }
        finally
        {
            SilkMarshal.Free((nint)name);
        }
    }

    private PhysicalDevice SelectPhysicalDevice(byte[]? deviceUuid)
    {
        uint count = 0;
        Vk.EnumeratePhysicalDevices(_instance, ref count, null);

        PhysicalDevice[] devices = new PhysicalDevice[count];

        fixed (PhysicalDevice* pointer = devices)
        {
            Vk.EnumeratePhysicalDevices(_instance, &count, pointer);
        }

        foreach (PhysicalDevice device in devices)
        {
            PhysicalDeviceIDProperties idProperties = new() { SType = StructureType.PhysicalDeviceIDProperties };
            PhysicalDeviceProperties2 properties = new()
            {
                SType	= StructureType.PhysicalDeviceProperties2,
                PNext	= &idProperties,
            };

            Vk.GetPhysicalDeviceProperties2(device, &properties);

            if (properties.Properties.ApiVersion < Vk.Version13)
            {
                continue;
            }

            if (deviceUuid == null || new ReadOnlySpan<byte>(idProperties.DeviceUuid, 16).SequenceEqual(deviceUuid))
            {
                return device;
            }
        }

        throw new InvalidOperationException(deviceUuid == null ? "No Vulkan 1.3 GPU was found. Update your GPU driver." : "The GPU used by the UI does not support Vulkan 1.3. Update your GPU driver.");
    }

    private uint FindQueueFamily()
    {
        uint count = 0;
        Vk.GetPhysicalDeviceQueueFamilyProperties(_physicalDevice, ref count, null);

        QueueFamilyProperties[] families = new QueueFamilyProperties[count];

        fixed (QueueFamilyProperties* pointer = families)
        {
            Vk.GetPhysicalDeviceQueueFamilyProperties(_physicalDevice, &count, pointer);
        }

        for (uint i = 0; i < count; i++)
        {
            if ((families[i].QueueFlags & (QueueFlags.GraphicsBit | QueueFlags.ComputeBit)) == (QueueFlags.GraphicsBit | QueueFlags.ComputeBit))
            {
                return i;
            }
        }

        throw new InvalidOperationException("The GPU has no queue that supports both graphics and compute.");
    }

    private bool HasDeviceExtension(string name) => Vk.IsDeviceExtensionPresent(_physicalDevice, name);

    private Device CreateDevice()
    {
        List<string> extensions = OperatingSystem.IsWindows() ? [KhrExternalMemoryWin32.ExtensionName, KhrExternalSemaphoreWin32.ExtensionName] : [KhrExternalMemoryFd.ExtensionName, KhrExternalSemaphoreFd.ExtensionName];

        if (!HasDeviceExtension(DepthClipControlExtension))
        {
            throw new InvalidOperationException($"The GPU driver does not support {DepthClipControlExtension}. Update your GPU driver.");
        }

        extensions.Add(DepthClipControlExtension);

        if (SupportsRayTracing)
        {
            extensions.AddRange(RayTracingExtensions);
        }

        PhysicalDeviceDepthClipControlFeaturesEXT depthClipControl = new()
        {
            SType				= StructureType.PhysicalDeviceDepthClipControlFeaturesExt,
            DepthClipControl	= true,
        };

        PhysicalDeviceRayQueryFeaturesKHR rayQuery = new()
        {
            SType		= StructureType.PhysicalDeviceRayQueryFeaturesKhr,
            PNext		= &depthClipControl,
            RayQuery	= true,
        };

        PhysicalDeviceAccelerationStructureFeaturesKHR accelerationStructure = new()
        {
            SType					= StructureType.PhysicalDeviceAccelerationStructureFeaturesKhr,
            PNext					= &rayQuery,
            AccelerationStructure	= true,
        };

        PhysicalDeviceVulkan13Features vulkan13 = new()
        {
            SType				= StructureType.PhysicalDeviceVulkan13Features,
            PNext				= SupportsRayTracing ? &accelerationStructure : &depthClipControl,
            DynamicRendering	= true,
            Synchronization2	= true,
        };

        PhysicalDeviceVulkan12Features vulkan12 = new()
        {
            SType										= StructureType.PhysicalDeviceVulkan12Features,
            PNext										= &vulkan13,
            BufferDeviceAddress							= true,
            DescriptorIndexing							= true,
            RuntimeDescriptorArray						= true,
            ShaderSampledImageArrayNonUniformIndexing	= true,
            DescriptorBindingPartiallyBound				= true,
            DescriptorBindingVariableDescriptorCount	= true,
            ScalarBlockLayout							= true,
            TimelineSemaphore							= true,
        };

        float priority = 1.0f;

        DeviceQueueCreateInfo queueInfo = new()
        {
            SType				= StructureType.DeviceQueueCreateInfo,
            QueueFamilyIndex	= QueueFamilyIndex,
            QueueCount			= 1,
            PQueuePriorities	= &priority,
        };

        Vk.GetPhysicalDeviceFeatures(_physicalDevice, out PhysicalDeviceFeatures supported);

        PhysicalDeviceFeatures features = new()
        {
            SamplerAnisotropy					= supported.SamplerAnisotropy,
            FillModeNonSolid					= supported.FillModeNonSolid,
            WideLines							= supported.WideLines,
            VertexPipelineStoresAndAtomics		= true,
            ShaderInt64							= SupportsRayTracing,
        };

        nint extensionNames = SilkMarshal.StringArrayToPtr(extensions);

        try
        {
            DeviceCreateInfo createInfo = new()
            {
                SType					= StructureType.DeviceCreateInfo,
                PNext					= &vulkan12,
                QueueCreateInfoCount	= 1,
                PQueueCreateInfos		= &queueInfo,
                EnabledExtensionCount	= (uint)extensions.Count,
                PpEnabledExtensionNames	= (byte**)extensionNames,
                PEnabledFeatures		= &features,
            };

            Check(Vk.CreateDevice(_physicalDevice, in createInfo, null, out Device device), "create a device");
            return device;
        }
        finally
        {
            SilkMarshal.Free(extensionNames);
        }
    }

    private T GetDeviceExtension<T>() where T : NativeExtension<Vk>
    {
        if (!Vk.TryGetDeviceExtension(_instance, _device, out T extension))
        {
            throw new InvalidOperationException($"The Vulkan driver does not expose {typeof(T).Name}.");
        }

        return extension;
    }
}
