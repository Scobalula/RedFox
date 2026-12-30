using System;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;

namespace RedFox.Imaging.Formats.Png;

internal static class PngChunkWriter
{
    public static void WriteCompressedIdat(Stream stream, ReadOnlySpan<byte> data, CompressionLevel compressionLevel)
    {
        if (compressionLevel == CompressionLevel.SmallestSize && OperatingSystem.IsWindows() && RuntimeInformation.ProcessArchitecture == Architecture.X64)
        {
            WriteSmallestIdat(stream, data);
            return;
        }

        ZLibCompressionOptions options = new()
        {
            CompressionLevel	= GetZLibLevel(compressionLevel),
            CompressionStrategy	= ZLibCompressionStrategy.Filtered,
        };

        using MemoryStream compressed = new();
        using (ZLibStream zlib = new(compressed, options, leaveOpen: true))
        {
            zlib.Write(data);
        }
        if (compressed.TryGetBuffer(out ArraySegment<byte> segment) && segment.Array is not null)
        {
            WriteChunkSplit(stream, "IDAT", segment.Array.AsSpan(segment.Offset, (int)compressed.Length));
        }
        else
        {
            WriteChunkSplit(stream, "IDAT", compressed.ToArray());
        }
    }

    public static void WriteCompressedIdatFilterNoneRgba(Stream stream, ReadOnlySpan<byte> rgba, int width, int height, CompressionLevel compressionLevel)
    {
        using MemoryStream compressed = new();
        using (ZLibStream zlib = new(compressed, compressionLevel, leaveOpen: true))
        {
            int rowBytes = width * 4;
            byte[] rowBuffer = new byte[rowBytes + 1];
            rowBuffer[0] = 0;
            for (int y = 0; y < height; y++)
            {
                rgba.Slice(y * rowBytes, rowBytes).CopyTo(rowBuffer.AsSpan(1));
                zlib.Write(rowBuffer);
            }
        }
        if (compressed.TryGetBuffer(out ArraySegment<byte> segment) && segment.Array is not null)
        {
            WriteChunkSplit(stream, "IDAT", segment.Array.AsSpan(segment.Offset, (int)compressed.Length));
        }
        else
        {
            WriteChunkSplit(stream, "IDAT", compressed.ToArray());
        }
    }

    public static void WriteChunkSplit(Stream stream, string type, ReadOnlySpan<byte> data)
    {
        int offset = 0;
        while (offset < data.Length)
        {
            int length = Math.Min(PngConstants.MaxChunkWriteSize, data.Length - offset);
            WriteChunk(stream, type, data.Slice(offset, length));
            offset += length;
        }
    }

    public static void WriteChunk(Stream stream, string type, ReadOnlySpan<byte> data)
    {
        Span<byte> typeBytes = [(byte)type[0], (byte)type[1], (byte)type[2], (byte)type[3]];
        Span<byte> lengthBytes = stackalloc byte[4];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(lengthBytes, (uint)data.Length);
        stream.Write(lengthBytes);
        stream.Write(typeBytes);
        if (!data.IsEmpty)
        {
            stream.Write(data);
        }
        uint crc = PngCrc.ComputeCrc(typeBytes, data);
        Span<byte> crcBytes = stackalloc byte[4];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(crcBytes, crc);
        stream.Write(crcBytes);
    }

    public static void WriteIHDR(Stream stream, int width, int height, byte bitDepth, byte colorType, byte interlaceMethod)
    {
        Span<byte> data = stackalloc byte[13];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(data[0..4], (uint)width);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(data[4..8], (uint)height);
        data[8] = bitDepth;
        data[9] = colorType;
        data[10] = 0;
        data[11] = 0;
        data[12] = interlaceMethod;
        WriteChunk(stream, "IHDR", data);
    }

    public static void WriteSRGB(Stream stream, byte renderingIntent)
    {
        Span<byte> data = [renderingIntent];
        WriteChunk(stream, "sRGB", data);
    }

    private static void WriteSmallestIdat(Stream stream, ReadOnlySpan<byte> data)
    {
        nint compressor = LibDeflateInterop.AllocateCompressor(12);
        if (compressor == 0)
        {
            throw new OutOfMemoryException("Could not allocate a libdeflate compressor.");
        }

        try
        {
            byte[] compressed	= new byte[checked((int)LibDeflateInterop.GetZLibBound(compressor, (nuint)data.Length))];
            nuint length		= LibDeflateInterop.CompressZLib(compressor, data, (nuint)data.Length, compressed, (nuint)compressed.Length);
            if (length == 0)
            {
                throw new InvalidOperationException("Could not compress the PNG image data.");
            }

            WriteChunkSplit(stream, "IDAT", compressed.AsSpan(0, (int)length));
        }
        finally
        {
            LibDeflateInterop.FreeCompressor(compressor);
        }
    }

    private static int GetZLibLevel(CompressionLevel compressionLevel)
    {
        return compressionLevel switch
        {
            CompressionLevel.NoCompression	=> 0,
            CompressionLevel.Fastest		=> 1,
            CompressionLevel.SmallestSize	=> 9,
            _								=> 6,
        };
    }
}
