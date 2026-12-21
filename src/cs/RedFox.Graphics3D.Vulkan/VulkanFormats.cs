using RedFox.Graphics3D.Rendering;
using RedFox.Imaging.Primitives;
using Silk.NET.Vulkan;

namespace RedFox.Graphics3D.Vulkan;

/// <summary>
/// Maps renderer formats to Vulkan formats.
/// </summary>
public static class VulkanFormats
{
    /// <summary>
    /// Gets the Vulkan format for a renderer image format.
    /// </summary>
    /// <param name="format">The renderer format.</param>
    /// <returns>The Vulkan format, or <see cref="Format.Undefined"/> when the format has no Vulkan equivalent.</returns>
    public static Format GetFormat(ImageFormat format) => format switch
    {
        ImageFormat.R8G8B8A8Unorm		=> Format.R8G8B8A8Unorm,
        ImageFormat.R8G8B8A8UnormSrgb	=> Format.R8G8B8A8Srgb,
        ImageFormat.B8G8R8A8Unorm		=> Format.B8G8R8A8Unorm,
        ImageFormat.B8G8R8A8UnormSrgb	=> Format.B8G8R8A8Srgb,
        ImageFormat.R8Unorm				=> Format.R8Unorm,
        ImageFormat.R16Float			=> Format.R16Sfloat,
        ImageFormat.R16G16Float			=> Format.R16G16Sfloat,
        ImageFormat.R16G16B16A16Float	=> Format.R16G16B16A16Sfloat,
        ImageFormat.R32Float			=> Format.R32Sfloat,
        ImageFormat.R32G32B32A32Float	=> Format.R32G32B32A32Sfloat,
        ImageFormat.R11G11B10Float		=> Format.B10G11R11UfloatPack32,
        ImageFormat.BC1Typeless			=> Format.BC1RgbaUnormBlock,
        ImageFormat.BC1Unorm			=> Format.BC1RgbaUnormBlock,
        ImageFormat.BC1UnormSrgb		=> Format.BC1RgbaSrgbBlock,
        ImageFormat.BC2Typeless			=> Format.BC2UnormBlock,
        ImageFormat.BC2Unorm			=> Format.BC2UnormBlock,
        ImageFormat.BC2UnormSrgb		=> Format.BC2SrgbBlock,
        ImageFormat.BC3Typeless			=> Format.BC3UnormBlock,
        ImageFormat.BC3Unorm			=> Format.BC3UnormBlock,
        ImageFormat.BC3UnormSrgb		=> Format.BC3SrgbBlock,
        ImageFormat.BC4Typeless			=> Format.BC4UnormBlock,
        ImageFormat.BC4Unorm			=> Format.BC4UnormBlock,
        ImageFormat.BC4Snorm			=> Format.BC4SNormBlock,
        ImageFormat.BC5Typeless			=> Format.BC5UnormBlock,
        ImageFormat.BC5Unorm			=> Format.BC5UnormBlock,
        ImageFormat.BC5Snorm			=> Format.BC5SNormBlock,
        ImageFormat.BC6HUF16			=> Format.BC6HUfloatBlock,
        ImageFormat.BC6HSF16			=> Format.BC6HSfloatBlock,
        ImageFormat.BC7Unorm			=> Format.BC7UnormBlock,
        ImageFormat.BC7UnormSrgb		=> Format.BC7SrgbBlock,
        ImageFormat.D32Float			=> Format.D32Sfloat,
        ImageFormat.D24UnormS8Uint		=> Format.D32Sfloat,
        _								=> Format.Undefined,
    };

    /// <summary>
    /// Gets the format of the 2D texture that stores a sampled buffer.
    /// </summary>
    /// <param name="stride">The byte size of one sampled element.</param>
    /// <param name="elementType">The component type.</param>
    /// <returns>The Vulkan format.</returns>
    public static Format GetSampledBufferFormat(int stride, GpuBufferElementType elementType)
    {
        int componentSize = elementType switch
        {
            GpuBufferElementType.Float16 or GpuBufferElementType.Int16 or GpuBufferElementType.UInt16	=> 2,
            GpuBufferElementType.Float32 or GpuBufferElementType.Int32 or GpuBufferElementType.UInt32	=> 4,
            GpuBufferElementType.Int8 or GpuBufferElementType.UInt8										=> 1,
            _																							=> 0,
        };

        int components = componentSize == 0 || stride % componentSize != 0 ? 0 : stride / componentSize;

        return (elementType, components) switch
        {
            (GpuBufferElementType.Float16, 1)	=> Format.R16Sfloat,
            (GpuBufferElementType.Float16, 2)	=> Format.R16G16Sfloat,
            (GpuBufferElementType.Float16, 4)	=> Format.R16G16B16A16Sfloat,
            (GpuBufferElementType.Float32, 1)	=> Format.R32Sfloat,
            (GpuBufferElementType.Float32, 2)	=> Format.R32G32Sfloat,
            (GpuBufferElementType.Float32, 4)	=> Format.R32G32B32A32Sfloat,
            (GpuBufferElementType.Int8, 1)		=> Format.R8Sint,
            (GpuBufferElementType.Int8, 4)		=> Format.R8G8B8A8Sint,
            (GpuBufferElementType.UInt8, 1)		=> Format.R8Uint,
            (GpuBufferElementType.UInt8, 4)		=> Format.R8G8B8A8Uint,
            (GpuBufferElementType.Int16, 1)		=> Format.R16Sint,
            (GpuBufferElementType.Int16, 4)		=> Format.R16G16B16A16Sint,
            (GpuBufferElementType.UInt16, 1)	=> Format.R16Uint,
            (GpuBufferElementType.UInt16, 4)	=> Format.R16G16B16A16Uint,
            (GpuBufferElementType.Int32, 1)		=> Format.R32Sint,
            (GpuBufferElementType.Int32, 4)		=> Format.R32G32B32A32Sint,
            (GpuBufferElementType.UInt32, 1)	=> Format.R32Uint,
            (GpuBufferElementType.UInt32, 4)	=> Format.R32G32B32A32Uint,
            _									=> throw new NotSupportedException($"Sampled buffers of '{elementType}' with a stride of {stride} bytes are not supported."),
        };
    }

    /// <summary>
    /// Gets the Vulkan vertex format for a vertex attribute.
    /// </summary>
    /// <param name="attribute">The vertex attribute.</param>
    /// <returns>The Vulkan format.</returns>
    public static Format GetVertexFormat(VertexAttribute attribute)
    {
        Format[] formats = attribute.Type switch
        {
            VertexAttributeType.Float32	=> [Format.R32Sfloat, Format.R32G32Sfloat, Format.R32G32B32Sfloat, Format.R32G32B32A32Sfloat],
            VertexAttributeType.Float16	=> [Format.R16Sfloat, Format.R16G16Sfloat, Format.R16G16B16Sfloat, Format.R16G16B16A16Sfloat],
            VertexAttributeType.Int32	=> [Format.R32Sint, Format.R32G32Sint, Format.R32G32B32Sint, Format.R32G32B32A32Sint],
            VertexAttributeType.UInt32	=> [Format.R32Uint, Format.R32G32Uint, Format.R32G32B32Uint, Format.R32G32B32A32Uint],
            VertexAttributeType.Int16	=> [Format.R16Sint, Format.R16G16Sint, Format.R16G16B16Sint, Format.R16G16B16A16Sint],
            VertexAttributeType.UInt16	=> [Format.R16Uint, Format.R16G16Uint, Format.R16G16B16Uint, Format.R16G16B16A16Uint],
            VertexAttributeType.Int8	=> [Format.R8Sint, Format.R8G8Sint, Format.R8G8B8Sint, Format.R8G8B8A8Sint],
            _							=> [Format.R8Uint, Format.R8G8Uint, Format.R8G8B8Uint, Format.R8G8B8A8Uint],
        };

        return formats[Math.Clamp(attribute.ComponentCount, 1, 4) - 1];
    }

    /// <summary>
    /// Gets whether a Vulkan format holds depth.
    /// </summary>
    /// <param name="format">The Vulkan format.</param>
    /// <returns><see langword="true"/> for depth formats.</returns>
    public static bool IsDepth(Format format) => format is Format.D32Sfloat or Format.D24UnormS8Uint or Format.D32SfloatS8Uint or Format.D16Unorm;
}
