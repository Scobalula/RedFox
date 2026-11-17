using System.Text;
using RedFox.Imaging.IO;
using RedFox.Imaging.Primitives;

namespace RedFox.Imaging.Formats.RedFoxImage;

/// <summary>
/// Reads and writes native RedFox image files.
/// </summary>
public sealed class RedFoxImageTranslator : ImageTranslator
{
    private const uint Version = 1;

    /// <inheritdoc/>
    public override string Name => "RedFoxImage";

    /// <inheritdoc/>
    public override bool CanRead => true;

    /// <inheritdoc/>
    public override bool CanWrite => true;

    /// <inheritdoc/>
    public override bool CanReadInfo => true;

    /// <inheritdoc/>
    public override IReadOnlyList<string> Extensions { get; } = [".rfimage"];

    /// <inheritdoc/>
    public override ImageInfo ReadInfo(Stream stream)
    {
        using BinaryReader reader = new(stream, Encoding.UTF8, true);

        Span<byte> magic = stackalloc byte[4];
        stream.ReadExactly(magic);

        if (!magic.SequenceEqual("RFIM"u8))
            throw new InvalidDataException("Invalid image signature.");
        if (reader.ReadUInt32() != Version)
            throw new NotSupportedException("Unsupported image version.");

        var width			= reader.ReadInt32();
        var height			= reader.ReadInt32();
        var depth			= reader.ReadInt32();
        var arraySize		= reader.ReadInt32();
        var mipLevels		= reader.ReadInt32();
        var format	        = (ImageFormat)reader.ReadUInt32();
        var cubemap		    = reader.ReadUInt32();

        if (cubemap > 1)
            throw new InvalidDataException("Invalid image cubemap value.");

        ImageInfo info = new(width, height, depth, arraySize, mipLevels, format, cubemap == 1);
        info.Validate();

        return info;
    }

    /// <inheritdoc/>
    public override Image Read(Stream stream)
    {
        ImageInfo info = ReadInfo(stream);

        if (stream.CanSeek && stream.Length - stream.Position < info.CalculateTotalByteCount())
            throw new InvalidDataException("RedFox image pixel data is truncated.");

        Image image = new(info);
        stream.ReadExactly(image.PixelData);

        return image;
    }

    /// <inheritdoc/>
    public override void Write(Stream stream, Image image)
    {
        ArgumentNullException.ThrowIfNull(image);

        using BinaryWriter writer = new(stream, Encoding.UTF8, true);

        writer.Write("RFIM"u8);
        writer.Write(Version);
        writer.Write(image.Width);
        writer.Write(image.Height);
        writer.Write(image.Depth);
        writer.Write(image.ArraySize);
        writer.Write(image.MipLevels);
        writer.Write((uint)image.Format);
        writer.Write(image.IsCubemap ? 1u : 0u);
        writer.Write(image.PixelData);
    }

    /// <inheritdoc/>
    public override bool IsValid(ReadOnlySpan<byte> header, string filePath, string extension) => header.StartsWith("RFIM"u8);
}
