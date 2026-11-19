using System.IO.Compression;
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
    public override string Name => nameof(RedFoxImageTranslator);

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
        using BinaryReader reader = new(stream, Encoding.UTF8, true);
        int compressedLength = reader.ReadInt32();

        if (compressedLength < 0 || compressedLength > ZstandardEncoder.GetMaxCompressedLength(info.CalculateTotalByteCount()))
            throw new InvalidDataException("Invalid image compressed length.");

        long payloadLength = compressedLength == 0 ? info.CalculateTotalByteCount() : compressedLength;

        if (stream.CanSeek && stream.Length - stream.Position < payloadLength)
            throw new InvalidDataException("Image pixel data is truncated.");

        Image image = new(info);

        if (compressedLength == 0)
        {
            stream.ReadExactly(image.PixelData);
            return image;
        }

        byte[] compressed = new byte[compressedLength];
        stream.ReadExactly(compressed);

        if (!ZstandardDecoder.TryDecompress(compressed, image.PixelData, out int written) || written != image.PixelData.Length)
            throw new InvalidDataException("Invalid image compressed pixel data.");

        return image;
    }

    /// <inheritdoc/>
    public override void Write(Stream stream, Image image) => Write(stream, image, new ImageTranslatorOptions());

    /// <inheritdoc/>
    public override void Write(Stream stream, Image image, ImageTranslatorOptions options)
    {
        ArgumentNullException.ThrowIfNull(image);
        ArgumentNullException.ThrowIfNull(options);

        int quality = options.Compression switch
        {
            ImageCompressionPreference.Default	    => 0,
            ImageCompressionPreference.None         => 0,
            ImageCompressionPreference.Fast         => 1,
            ImageCompressionPreference.Balanced	    => 3,
            ImageCompressionPreference.SmallestSize	=> 19,
            _                                       => 0
        };

        int compressedLength = 0;
        ReadOnlySpan<byte> payload	= image.PixelData;

        if (quality != 0)
        {
            byte[] compressed = new byte[checked((int)ZstandardEncoder.GetMaxCompressedLength(image.PixelData.Length))];

            if (!ZstandardEncoder.TryCompress(image.PixelData, compressed, out compressedLength, quality, windowLog2: 0))
                throw new InvalidOperationException("Image compression failed.");

            payload = compressed.AsSpan(0, compressedLength);
        }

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
        writer.Write(compressedLength);
        writer.Write(payload);
    }

    /// <inheritdoc/>
    public override bool IsValid(ReadOnlySpan<byte> header, string filePath, string extension) => header.StartsWith("RFIM"u8) && Extensions.Contains(extension);
}
