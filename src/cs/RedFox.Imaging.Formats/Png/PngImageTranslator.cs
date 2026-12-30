using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Numerics;
using System.Text;
using RedFox.Imaging.Codecs;
using RedFox.Imaging.IO;
using RedFox.Imaging.Primitives;

namespace RedFox.Imaging.Formats.Png;

/// <summary>
/// An <see cref="ImageTranslator"/> for PNG files.
/// Supports full PNG decode (all color types, legal bit depths, filter methods, Adam7 interlace)
/// and adaptive-filtered encoding from image data.
/// </summary>
public sealed class PngImageTranslator : ImageTranslator
{
    /// <inheritdoc/>
    public override string Name => "PNG";

    /// <inheritdoc/>
    public override bool CanRead => true;

    /// <inheritdoc/>
    public override bool CanWrite => true;

    /// <inheritdoc/>
    public override bool CanReadInfo => true;

    /// <inheritdoc/>
    public override IReadOnlyList<string> Extensions { get; } = [".png"];

    /// <inheritdoc/>
    public override ImageInfo ReadInfo(Stream stream)
    {
        PngFormatValidator.ValidateSignature(stream);

        PngChunk first = PngChunkReader.ReadChunk(stream);
        if (first.Type != "IHDR")
            throw new InvalidDataException("PNG must start with an IHDR chunk.");

        PngHeader header = PngFormatValidator.ParseHeader(first.Data);
        Span<byte> type = stackalloc byte[4];

        while (true)
        {
            int length = PngChunkReader.ReadChunkHeader(stream, type);

            if (type.SequenceEqual("sRGB"u8))
                return new ImageInfo(header.Width, header.Height, ImageFormat.R8G8B8A8UnormSrgb);
            if (type.SequenceEqual("IDAT"u8) || type.SequenceEqual("IEND"u8))
                return new ImageInfo(header.Width, header.Height, ImageFormat.R8G8B8A8Unorm);

            PngChunkReader.ReadChunkBody(stream, type, length);
        }
    }

    /// <inheritdoc/>
    public override Image Read(Stream stream)
    {
        PngFormatValidator.ValidateSignature(stream);

        PngHeader? header = null;
        byte[]? palette = null;
        byte[]? paletteAlpha = null;
        bool seenSrgb = false;
        bool seenIdat = false;

        using MemoryStream idat = new();

        while (true)
        {
            PngChunk chunk = PngChunkReader.ReadChunk(stream);

            switch (chunk.Type)
            {
                case "IHDR":
                    if (header.HasValue)
                    {
                        throw new InvalidDataException("PNG contains multiple IHDR chunks.");
                    }
                    header = PngFormatValidator.ParseHeader(chunk.Data);
                    break;
                case "PLTE":
                    if (!header.HasValue)
                    {
                        throw new InvalidDataException("PLTE chunk appeared before IHDR.");
                    }
                    palette = PngFormatValidator.ParsePalette(chunk.Data, header.Value);
                    break;
                case "tRNS":
                    if (!header.HasValue)
                    {
                        throw new InvalidDataException("tRNS chunk appeared before IHDR.");
                    }
                    paletteAlpha = PngFormatValidator.ParseTransparency(chunk.Data, header.Value, palette);
                    break;
                case "sRGB":
                    if (chunk.Data.Length != 1)
                    {
                        throw new InvalidDataException("Invalid sRGB chunk length.");
                    }
                    seenSrgb = true;
                    break;
                case "IDAT":
                    if (!header.HasValue)
                    {
                        throw new InvalidDataException("IDAT chunk appeared before IHDR.");
                    }
                    seenIdat = true;
                    idat.Write(chunk.Data);
                    break;
                case "IEND":
                    if (!header.HasValue)
                    {
                        throw new InvalidDataException("PNG is missing IHDR chunk.");
                    }
                    if (!seenIdat)
                    {
                        throw new InvalidDataException("PNG is missing IDAT chunk.");
                    }
                    byte[] decoded = PngScanlineProcessor.DecodePixels(header.Value, idat.ToArray(), palette, paletteAlpha);
                    ImageFormat format = seenSrgb ? ImageFormat.R8G8B8A8UnormSrgb : ImageFormat.R8G8B8A8Unorm;
                    return new Image(header.Value.Width, header.Value.Height, format, decoded);
                default:
                    if (PngFormatValidator.IsCriticalChunk(chunk.Type))
                    {
                        throw new NotSupportedException($"Unsupported critical PNG chunk '{chunk.Type}'.");
                    }
                    break;
            }
        }
    }

    /// <inheritdoc/>
    public override void Write(Stream stream, Image image)
    {
        WriteEncodedImage(stream, image, fastPathCompressionLevel: CompressionLevel.Fastest, adaptiveCompressionLevel: CompressionLevel.Optimal, allowPalette: true);
    }

    /// <inheritdoc/>
    public override void Write(Stream stream, Image image, ImageTranslatorOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        CompressionLevel compressionLevel = ResolveCompressionLevel(options.Compression, CompressionLevel.Optimal);
        CompressionLevel fastPathCompressionLevel = ResolveCompressionLevel(options.Compression, CompressionLevel.Fastest);
        WriteEncodedImage(stream, image, fastPathCompressionLevel, compressionLevel, options.AllowPalette);
    }

    /// <inheritdoc/>
    public override bool IsValid(ReadOnlySpan<byte> header, string filePath, string extension)
    {
        if (!IsValid(filePath, extension))
            return false;

        return header.Length >= PngConstants.PngSignature.Length && header[..PngConstants.PngSignature.Length].SequenceEqual(PngConstants.PngSignature);
    }

    private static void WriteEncodedImage(Stream stream, Image image, CompressionLevel fastPathCompressionLevel, CompressionLevel adaptiveCompressionLevel, bool allowPalette)
    {
        ref readonly var slice = ref image.GetSlice(0, 0, 0);
        int width = slice.Width;
        int height = slice.Height;
        int pixelCount = checked(width * height);

        if (image.Format is ImageFormat.R16Unorm or ImageFormat.R16G16B16A16Unorm)
        {
            WriteSixteenBitImage(stream, slice, image.Format, width, height, adaptiveCompressionLevel);
            return;
        }

        var rgba = Rgba8PixelConverter.Extract(slice, image.Format, "PNG");

        if (pixelCount >= PngConstants.FastWriteModeMinPixels && fastPathCompressionLevel is (CompressionLevel.Fastest or CompressionLevel.NoCompression))
        {
            stream.Write(PngConstants.PngSignature);
            PngChunkWriter.WriteIHDR(stream, width, height, bitDepth: 8, colorType: 6, interlaceMethod: 0);

            if (ImageFormatInfo.IsSrgb(image.Format))
                PngChunkWriter.WriteSRGB(stream, renderingIntent: 0);

            PngChunkWriter.WriteCompressedIdatFilterNoneRgba(stream, rgba, width, height, fastPathCompressionLevel);
            PngChunkWriter.WriteChunk(stream, "IEND", []);
            return;
        }

        var model = PngPixelEncoder.AnalyzeColorModel(rgba, allowPaletteAnalysis: allowPalette && pixelCount <= PngConstants.PaletteAnalysisMaxPixels);
        var selection = PngPixelEncoder.SelectWriteMode(model);

        stream.Write(PngConstants.PngSignature);
        PngChunkWriter.WriteIHDR(stream, width, height, selection.BitDepth, selection.ColorType, interlaceMethod: 0);

        if (ImageFormatInfo.IsSrgb(image.Format))
            PngChunkWriter.WriteSRGB(stream, renderingIntent: 0);

        if (selection.ColorType == 3)
        {
            if (selection.Palette is null || selection.PaletteIndices is null)
                throw new InvalidOperationException("Palette write mode is missing palette buffers.");

            PngChunkWriter.WriteChunk(stream, "PLTE", selection.Palette);
            if (selection.PaletteAlpha is { Length: > 0 })
            {
                PngChunkWriter.WriteChunk(stream, "tRNS", selection.PaletteAlpha);
            }
        }

        var scanlineData = PngPixelEncoder.BuildScanlineData(rgba, width, height, selection);
        var filtered = PngScanlineProcessor.ApplyAdaptiveFiltering(scanlineData, width, height, selection.ColorType, selection.BitDepth);
        PngChunkWriter.WriteCompressedIdat(stream, filtered, adaptiveCompressionLevel);
        PngChunkWriter.WriteChunk(stream, "IEND", []);
    }

    private static void WriteSixteenBitImage(Stream stream, in ImageSlice slice, ImageFormat format, int width, int height, CompressionLevel compressionLevel)
    {
        ReadOnlySpan<byte> source	= slice.PixelSpan;
        int sourceChannels			= format == ImageFormat.R16Unorm ? 1 : 4;
        bool opaque					= sourceChannels == 1 || IsOpaque(source, slice.RowPitch, width, height);
        byte colorType				= sourceChannels == 1 ? (byte)0 : opaque ? (byte)2 : (byte)6;
        int channels				= PngFormatValidator.GetChannelCount(colorType);
        byte[] scanlines			= new byte[checked(width * height * channels * 2)];

        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                for (int c = 0; c < channels; c++)
                {
                    ushort value = BinaryPrimitives.ReadUInt16LittleEndian(source.Slice(y * slice.RowPitch + (x * sourceChannels + c) * 2));
                    BinaryPrimitives.WriteUInt16BigEndian(scanlines.AsSpan(((y * width + x) * channels + c) * 2), value);
                }
            }
        }

        stream.Write(PngConstants.PngSignature);
        PngChunkWriter.WriteIHDR(stream, width, height, bitDepth: 16, colorType, interlaceMethod: 0);
        PngChunkWriter.WriteCompressedIdat(stream, PngScanlineProcessor.ApplyAdaptiveFiltering(scanlines, width, height, colorType, 16), compressionLevel);
        PngChunkWriter.WriteChunk(stream, "IEND", []);
    }

    private static bool IsOpaque(ReadOnlySpan<byte> source, int rowPitch, int width, int height)
    {
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                if (BinaryPrimitives.ReadUInt16LittleEndian(source.Slice(y * rowPitch + x * 8 + 6)) != ushort.MaxValue)
                    return false;
            }
        }

        return true;
    }

    private static CompressionLevel ResolveCompressionLevel(ImageCompressionPreference compressionPreference, CompressionLevel defaultLevel)
    {
        return compressionPreference switch
        {
            ImageCompressionPreference.None => CompressionLevel.NoCompression,
            ImageCompressionPreference.Fast => CompressionLevel.Fastest,
            ImageCompressionPreference.Balanced => CompressionLevel.Optimal,
            ImageCompressionPreference.SmallestSize => CompressionLevel.SmallestSize,
            _ => defaultLevel,
        };
    }
}
