using System;
using System.Numerics;
using System.Runtime.CompilerServices;
using RedFox.Imaging.Codecs;
using RedFox.Imaging.Primitives;

namespace RedFox.Imaging.BlockCompression;

/// <summary>
/// Codec for BC6H (BPTC float) block-compressed HDR format.
/// Each 16-byte (128-bit) block encodes a 4×4 pixel block of unsigned or signed
/// half-precision RGB values using one of 14 modes with 1–2 subsets.
/// Supports both decoding and encoding.
/// </summary>
/// <param name="format">The image format (BC6HTypeless, BC6HUF16, or BC6HSF16).</param>
public sealed class BC6HCodec(ImageFormat format) : IPixelCodec
{
    private const int BytesPerBlock = 16;
    private const int FirstSingleSubsetMode = 10;
    private const int EndpointPasses = 2;
    private const int AxisIterations = 4;

    // 14 modes (0-indexed). Based on the D3D11/DirectXTex BC6H specification.
    // Modes 0-9: 2 subsets, 3-bit indices.
    // Modes 10-13: 1 subset, 4-bit indices.
    private static readonly BC6HModeDescriptor[] Modes =
    [
        new(2, true,  10, 5, 5, 5, 3), //  0: bits=00    (2-bit mode)
        new(2, true,   7, 6, 6, 6, 3), //  1: bits=01    (2-bit mode)
        new(2, true,  11, 5, 4, 4, 3), //  2: bits=00010
        new(2, true,  11, 4, 5, 4, 3), //  3: bits=00110
        new(2, true,  11, 4, 4, 5, 3), //  4: bits=01010
        new(2, true,   9, 5, 5, 5, 3), //  5: bits=01110
        new(2, true,   8, 6, 5, 5, 3), //  6: bits=10010
        new(2, true,   8, 5, 6, 5, 3), //  7: bits=10110
        new(2, true,   8, 5, 5, 6, 3), //  8: bits=11010
        new(2, false,  6, 6, 6, 6, 3), //  9: bits=11110 (non-transformed)
        new(1, false, 10,10,10,10, 4), // 10: bits=00011 (1 subset, non-transformed)
        new(1, true,  11, 9, 9, 9, 4), // 11: bits=00111
        new(1, true,  12, 8, 8, 8, 4), // 12: bits=01011
        new(1, true,  16, 4, 4, 4, 4), // 13: bits=01111
    ];

    private bool IsSigned => Format == ImageFormat.BC6HSF16;

    /// <inheritdoc/>
    public ImageFormat Format { get; } = format switch
    {
        ImageFormat.BC6HTypeless => format,
        ImageFormat.BC6HUF16 => format,
        ImageFormat.BC6HSF16 => format,
        _ => throw new ArgumentOutOfRangeException(nameof(format), format, "BC6HCodec supports only BC6HTypeless, BC6HUF16, and BC6HSF16."),
    };

    /// <inheritdoc/>
    public int BytesPerPixel => 0;

    /// <inheritdoc/>
    public void Decode(ReadOnlySpan<byte> source, Span<Vector4> destination, int width, int height)
    {
        bool signed = IsSigned;
        BlockProcessor.DecodeBlocks(source, destination, width, height, BytesPerBlock, (ReadOnlySpan<byte> block, Span<Vector4> pixels) => DecodeBlock(block, pixels, signed));
    }

    /// <inheritdoc/>
    public void Encode(ReadOnlySpan<Vector4> source, Span<byte> destination, int width, int height)
    {
        bool signed = IsSigned;
        BlockProcessor.EncodeBlocks(source, destination, width, height, BytesPerBlock, (ReadOnlySpan<Vector4> pixels, Span<byte> block) => EncodeBlock(pixels, block, signed));
    }

    /// <summary>
    /// Encodes pixels into BC6H using a reduced CPU search intended to favor throughput over quality.
    /// The fast path currently restricts encoding to the stable single-subset mode 10 candidate.
    /// </summary>
    /// <param name="source">The source HDR RGBA pixels to encode. Alpha is ignored.</param>
    /// <param name="destination">The destination span that receives BC6H blocks.</param>
    /// <param name="width">The image width in pixels.</param>
    /// <param name="height">The image height in pixels.</param>
    public void EncodeFast(ReadOnlySpan<Vector4> source, Span<byte> destination, int width, int height)
    {
        bool signed = IsSigned;
        BlockProcessor.EncodeBlocks(source, destination, width, height, BytesPerBlock, (ReadOnlySpan<Vector4> pixels, Span<byte> block) => EncodeBlockFast(pixels, block, signed));
    }

    /// <inheritdoc/>
    public Vector4 ReadPixel(ReadOnlySpan<byte> source, int pixelIndex) => throw new NotSupportedException("Block-compressed formats do not support per-pixel reads by flat index.");

    /// <inheritdoc/>
    public Vector4 ReadPixel(ReadOnlySpan<byte> source, int x, int y, int width)
    {
        int blocksX = Math.Max(1, (width + 3) / 4);
        int blockOffset = (y / 4 * blocksX + (x / 4)) * BytesPerBlock;
        Span<Vector4> blockPixels = stackalloc Vector4[16];
        DecodeBlock(source.Slice(blockOffset, BytesPerBlock), blockPixels, IsSigned);
        return blockPixels[(y % 4) * 4 + (x % 4)];
    }

    /// <inheritdoc/>
    public void DecodeRows(ReadOnlySpan<byte> source, Span<Vector4> destination, int startRow, int rowCount, int width, int height)
    {
        bool signed = IsSigned;
        BlockProcessor.DecodeRows(source, destination, startRow, rowCount, width, height, BytesPerBlock, (ReadOnlySpan<byte> block, Span<Vector4> pixels) => DecodeBlock(block, pixels, signed));
    }

    /// <inheritdoc/>
    public void WritePixel(Vector4 pixel, Span<byte> destination, int pixelIndex) => throw new NotSupportedException("Block-compressed formats do not support per-pixel writes.");

    /// <inheritdoc/>
    public void DecodeTo(ReadOnlySpan<byte> source, IPixelCodec targetCodec, Span<byte> destination, int width, int height)
    {
        bool signed = IsSigned;
        BlockProcessor.DecodeBlocksTo(source, targetCodec, destination, width, height, BytesPerBlock, (ReadOnlySpan<byte> block, Span<Vector4> pixels) => DecodeBlock(block, pixels, signed));
    }

    /// <inheritdoc/>
    public void ConvertFrom(ReadOnlySpan<byte> source, IPixelCodec sourceCodec, Span<byte> destination, int width, int height)
    {
        Vector4[] pixels = new Vector4[width * height];
        sourceCodec.Decode(source, pixels, width, height);

        bool signed = IsSigned;
        BlockProcessor.EncodeBlocks(pixels, destination, width, height, BytesPerBlock, (ReadOnlySpan<Vector4> pixels, Span<byte> block) => EncodeBlock(pixels, block, signed));
    }

    /// <summary>
    /// Decodes a single 16-byte BC6H block into 16 HDR <see cref="Vector4"/> pixels.
    /// </summary>
    /// <param name="block">The 16-byte compressed block.</param>
    /// <param name="pixels">The destination span for 16 decoded pixels (RGBA, alpha = 1).</param>
    /// <param name="signed">True for signed half-float (BC6H_SF16), false for unsigned (BC6H_UF16).</param>
    public static void DecodeBlock(ReadOnlySpan<byte> block, Span<Vector4> pixels, bool signed)
    {
        int mode = DetermineMode(block);

        if (mode < 0 || mode > 13)
        {
            for (int i = 0; i < 16; i++) pixels[i] = new Vector4(0, 0, 0, 1);
            return;
        }

        var info = Modes[mode];

        Span<int> r = stackalloc int[4];
        Span<int> g = stackalloc int[4];
        Span<int> b = stackalloc int[4];
        int partition = ExtractEndpoints(block, mode, r, g, b);

        int epCount = info.NumSubsets * 2;
        if (info.Transformed)
        {
            r[1] = SignExtend(r[1], info.DeltaBitsR);
            g[1] = SignExtend(g[1], info.DeltaBitsG);
            b[1] = SignExtend(b[1], info.DeltaBitsB);
            if (epCount > 2)
            {
                r[2] = SignExtend(r[2], info.DeltaBitsR);
                g[2] = SignExtend(g[2], info.DeltaBitsG);
                b[2] = SignExtend(b[2], info.DeltaBitsB);
                r[3] = SignExtend(r[3], info.DeltaBitsR);
                g[3] = SignExtend(g[3], info.DeltaBitsG);
                b[3] = SignExtend(b[3], info.DeltaBitsB);
            }
            int mask = (1 << info.EndpointBits) - 1;
            for (int i = 1; i < epCount; i++)
            {
                r[i] = (r[i] + r[0]) & mask;
                g[i] = (g[i] + g[0]) & mask;
                b[i] = (b[i] + b[0]) & mask;
            }
            if (signed)
                for (int i = 0; i < epCount; i++)
                {
                    r[i] = SignExtend(r[i], info.EndpointBits);
                    g[i] = SignExtend(g[i], info.EndpointBits);
                    b[i] = SignExtend(b[i], info.EndpointBits);
                }
        }
        else if (signed)
        {
            for (int i = 0; i < epCount; i++)
            {
                r[i] = SignExtend(r[i], info.EndpointBits);
                g[i] = SignExtend(g[i], info.EndpointBits);
                b[i] = SignExtend(b[i], info.EndpointBits);
            }
        }

        for (int i = 0; i < epCount; i++)
        {
            r[i] = Unquantize(r[i], info.EndpointBits, signed);
            g[i] = Unquantize(g[i], info.EndpointBits, signed);
            b[i] = Unquantize(b[i], info.EndpointBits, signed);
        }

        var reader = new BcnBitReader(block);
        int totalIdxBits = info.IndexBits * 16 - (info.NumSubsets == 1 ? 1 : 2);
        int idxStart = 128 - totalIdxBits;
        var wt = info.IndexBits == 3 ? BC6HPartitionTable.Weights3 : BC6HPartitionTable.Weights4;
        Span<float> rSubset0 = stackalloc float[16];
        Span<float> gSubset0 = stackalloc float[16];
        Span<float> bSubset0 = stackalloc float[16];
        Span<float> rSubset1 = stackalloc float[16];
        Span<float> gSubset1 = stackalloc float[16];
        Span<float> bSubset1 = stackalloc float[16];

        for (int j = 0; j < wt.Length; j++)
        {
            int w = wt[j];
            rSubset0[j] = HalfToFloat((ushort)FinishUnquantize(InterpolateHalf(r[0], r[1], w), signed));
            gSubset0[j] = HalfToFloat((ushort)FinishUnquantize(InterpolateHalf(g[0], g[1], w), signed));
            bSubset0[j] = HalfToFloat((ushort)FinishUnquantize(InterpolateHalf(b[0], b[1], w), signed));

            if (info.NumSubsets > 1)
            {
                rSubset1[j] = HalfToFloat((ushort)FinishUnquantize(InterpolateHalf(r[2], r[3], w), signed));
                gSubset1[j] = HalfToFloat((ushort)FinishUnquantize(InterpolateHalf(g[2], g[3], w), signed));
                bSubset1[j] = HalfToFloat((ushort)FinishUnquantize(InterpolateHalf(b[2], b[3], w), signed));
            }
        }

        Span<float> outR = stackalloc float[16];
        Span<float> outG = stackalloc float[16];
        Span<float> outB = stackalloc float[16];

        int bp = idxStart;
        for (int i = 0; i < 16; i++)
        {
            bool anchor = info.NumSubsets == 1 ? i == 0 : i == 0 || i == BC6HPartitionTable.AnchorTable[partition];
            int nbits = anchor ? info.IndexBits - 1 : info.IndexBits;
            int paletteIndex = reader.Bits(bp, nbits);
            bp += nbits;

            int subset = info.NumSubsets == 1 ? 0 : (BC6HPartitionTable.Partitions2[partition] >> i) & 1;
            if (subset == 0)
            {
                outR[i] = rSubset0[paletteIndex];
                outG[i] = gSubset0[paletteIndex];
                outB[i] = bSubset0[paletteIndex];
            }
            else
            {
                outR[i] = rSubset1[paletteIndex];
                outG[i] = gSubset1[paletteIndex];
                outB[i] = bSubset1[paletteIndex];
            }
        }

        BcSimd.StoreRgbFloatWithAlphaOne(outR, outG, outB, pixels);
    }

    /// <summary>
    /// Encodes 16 HDR <see cref="Vector4"/> pixels into a single 16-byte BC6H block.
    /// Tries every single-subset mode, from 10 to 16 bits of endpoint precision, and keeps the one with the lowest error.
    /// </summary>
    /// <param name="pixels">The 16 source RGBA pixels (alpha is ignored).</param>
    /// <param name="block">The destination 16-byte span for the compressed block.</param>
    /// <param name="signed">True for signed half-float encoding, false for unsigned.</param>
    public static void EncodeBlock(ReadOnlySpan<Vector4> pixels, Span<byte> block, bool signed)
    {
        EncodeBlock(pixels, block, signed, fastMode: false);
    }

    /// <summary>
    /// Encodes 16 HDR <see cref="Vector4"/> pixels into a single 16-byte BC6H block using a
    /// reduced CPU search intended to favor throughput over quality.
    /// </summary>
    /// <param name="pixels">The 16 source RGBA pixels (alpha is ignored).</param>
    /// <param name="block">The destination 16-byte span for the compressed block.</param>
    /// <param name="signed">True for signed half-float encoding, false for unsigned.</param>
    public static void EncodeBlockFast(ReadOnlySpan<Vector4> pixels, Span<byte> block, bool signed)
    {
        EncodeBlock(pixels, block, signed, fastMode: true);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int SignExtend(int v, int bits) => (v << (32 - bits)) >> (32 - bits);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Unquantize(int v, int epBits, bool signed)
    {
        if (epBits >= 15) return v;
        if (signed)
        {
            bool neg = v < 0;
            int m = neg ? -v : v;
            if (m == 0) return 0;
            int u = m >= ((1 << (epBits - 1)) - 1) ? 0x7FFF : ((m << 15) + 0x4000) >> (epBits - 1);
            return neg ? -u : u;
        }
        if (v == 0) return 0;
        if (v >= ((1 << epBits) - 1)) return 0xFFFF;
        return ((v << 15) + 0x4000) >> (epBits - 1);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int FinishUnquantize(int v, bool signed)
    {
        if (signed)
        {
            int s = v < 0 ? 0x8000 : 0;
            int m = v < 0 ? -v : v;
            return s | ((m * 31) >> 5);
        }
        return (v * 31) >> 6;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int InterpolateHalf(int e0, int e1, int w) => ((64 - w) * e0 + w * e1 + 32) >> 6;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float HalfToFloat(ushort h)
    {
        int s = (h >> 15) & 1;
        int e = (h >> 10) & 0x1F;
        int m = h & 0x3FF;
        if (e == 0)
        {
            if (m == 0) return BitConverter.Int32BitsToSingle(s << 31);
            while ((m & 0x400) == 0) { m <<= 1; e--; }
            e++; m &= 0x3FF;
            return BitConverter.Int32BitsToSingle((s << 31) | ((e + 112) << 23) | (m << 13));
        }
        if (e == 31)
            return BitConverter.Int32BitsToSingle((s << 31) | 0x7F800000 | (m << 13));
        return BitConverter.Int32BitsToSingle((s << 31) | ((e + 112) << 23) | (m << 13));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ushort FloatToHalf(float f)
    {
        uint bits = BitConverter.SingleToUInt32Bits(f);
        uint s = (bits >> 16) & 0x8000;
        int exp = (int)((bits >> 23) & 0xFF) - 127;
        uint mantissa = bits & 0x7FFFFF;
        if (exp > 15) return (ushort)(s | 0x7C00);
        if (exp < -14) return (ushort)s;
        return (ushort)(s | (uint)((exp + 15) << 10) | (mantissa >> 13));
    }

    private static int DetermineMode(ReadOnlySpan<byte> block)
    {
        int b0 = block[0];
        if ((b0 & 2) == 0)
            return b0 & 1;
        int high3 = (b0 >> 2) & 7;
        if ((b0 & 1) == 0)
            return high3 + 2;
        return high3 <= 3 ? high3 + 10 : -1;
    }

    private static int ExtractEndpoints(ReadOnlySpan<byte> block, int mode, Span<int> r, Span<int> g, Span<int> b)
    {
        var reader = new BcnBitReader(block);
        return mode switch
        {
             0 => Extract0(reader, r, g, b),
             1 => Extract1(reader, r, g, b),
             2 => Extract2(reader, r, g, b),
             3 => Extract3(reader, r, g, b),
             4 => Extract4(reader, r, g, b),
             5 => Extract5(reader, r, g, b),
             6 => Extract6(reader, r, g, b),
             7 => Extract7(reader, r, g, b),
             8 => Extract8(reader, r, g, b),
             9 => Extract9(reader, r, g, b),
            10 => Extract10(reader, r, g, b),
            11 => Extract11(reader, r, g, b),
            12 => Extract12(reader, r, g, b),
            13 => Extract13(reader, r, g, b),
             _ => 0,
        };
    }

    // Mode 0: 2-bit mode (00), 10:5:5:5, 2 subsets, transformed
    private static int Extract0(BcnBitReader d, Span<int> r, Span<int> g, Span<int> b)
    {
        r[0] = d.Bits(5, 10);
        r[1] = d.Bits(35, 5);
        r[2] = d.Bits(65, 5);
        r[3] = d.Bits(71, 5);
        g[0] = d.Bits(15, 10);
        g[1] = d.Bits(45, 5);
        g[2] = d.Bits(41, 4) | (d.Bit(2) << 4);
        g[3] = d.Bits(51, 4) | (d.Bit(40) << 4);
        b[0] = d.Bits(25, 10);
        b[1] = d.Bits(55, 5);
        b[2] = d.Bits(61, 4) | (d.Bit(3) << 4);
        b[3] = d.Bit(50) | (d.Bit(60) << 1) | (d.Bit(70) << 2) | (d.Bit(76) << 3) | (d.Bit(4) << 4);
        return d.Bits(77, 5);
    }

    // Mode 1: 2-bit mode (01), 7:6:6:6, 2 subsets, transformed
    private static int Extract1(BcnBitReader d, Span<int> r, Span<int> g, Span<int> b)
    {
        r[0] = d.Bits(5, 7);
        r[1] = d.Bits(35, 6);
        r[2] = d.Bits(65, 6);
        r[3] = d.Bits(71, 6);
        g[0] = d.Bits(15, 7);
        g[1] = d.Bits(45, 6);
        g[2] = d.Bits(41, 4) | (d.Bit(24) << 4) | (d.Bit(2) << 5);
        g[3] = d.Bits(51, 4) | (d.Bit(3) << 4) | (d.Bit(4) << 5);
        b[0] = d.Bits(25, 7);
        b[1] = d.Bits(55, 6);
        b[2] = d.Bits(61, 4) | (d.Bit(14) << 4) | (d.Bit(22) << 5);
        b[3] = d.Bit(12) | (d.Bit(13) << 1) | (d.Bit(23) << 2) | (d.Bit(32) << 3) | (d.Bit(34) << 4) | (d.Bit(33) << 5);
        return d.Bits(77, 5);
    }

    // Mode 2: 5-bit mode (00010), 11:5:4:4, 2 subsets, transformed
    private static int Extract2(BcnBitReader d, Span<int> r, Span<int> g, Span<int> b)
    {
        r[0] = d.Bits(5, 10) | (d.Bit(40) << 10);
        r[1] = d.Bits(35, 5);
        r[2] = d.Bits(65, 5);
        r[3] = d.Bits(71, 5);
        g[0] = d.Bits(15, 10) | (d.Bit(49) << 10);
        g[1] = d.Bits(45, 4);
        g[2] = d.Bits(41, 4);
        g[3] = d.Bits(51, 4);
        b[0] = d.Bits(25, 10) | (d.Bit(59) << 10);
        b[1] = d.Bits(55, 4);
        b[2] = d.Bits(61, 4);
        b[3] = d.Bit(50) | (d.Bit(60) << 1) | (d.Bit(70) << 2) | (d.Bit(76) << 3);
        return d.Bits(77, 5);
    }

    // Mode 3: 5-bit mode (00110), 11:4:5:4, 2 subsets, transformed
    private static int Extract3(BcnBitReader d, Span<int> r, Span<int> g, Span<int> b)
    {
        r[0] = d.Bits(5, 10) | (d.Bit(39) << 10);
        r[1] = d.Bits(35, 4);
        r[2] = d.Bits(65, 4);
        r[3] = d.Bits(71, 4);
        g[0] = d.Bits(15, 10) | (d.Bit(50) << 10);
        g[1] = d.Bits(45, 5);
        g[2] = d.Bits(41, 4) | (d.Bit(75) << 4);
        g[3] = d.Bits(51, 4) | (d.Bit(40) << 4);
        b[0] = d.Bits(25, 10) | (d.Bit(59) << 10);
        b[1] = d.Bits(55, 4);
        b[2] = d.Bits(61, 4);
        b[3] = d.Bit(69) | (d.Bit(60) << 1) | (d.Bit(70) << 2) | (d.Bit(76) << 3);
        return d.Bits(77, 5);
    }

    // Mode 4: 5-bit mode (01010), 11:4:4:5, 2 subsets, transformed
    private static int Extract4(BcnBitReader d, Span<int> r, Span<int> g, Span<int> b)
    {
        r[0] = d.Bits(5, 10) | (d.Bit(39) << 10);
        r[1] = d.Bits(35, 4);
        r[2] = d.Bits(65, 4);
        r[3] = d.Bits(71, 4);
        g[0] = d.Bits(15, 10) | (d.Bit(49) << 10);
        g[1] = d.Bits(45, 4);
        g[2] = d.Bits(41, 4);
        g[3] = d.Bits(51, 4);
        b[0] = d.Bits(25, 10) | (d.Bit(60) << 10);
        b[1] = d.Bits(55, 5);
        b[2] = d.Bits(61, 4) | (d.Bit(40) << 4);
        b[3] = d.Bit(50) | (d.Bit(69) << 1) | (d.Bit(70) << 2) | (d.Bit(76) << 3) | (d.Bit(75) << 4);
        return d.Bits(77, 5);
    }

    // Mode 5: 5-bit mode (01110), 9:5:5:5, 2 subsets, transformed
    private static int Extract5(BcnBitReader d, Span<int> r, Span<int> g, Span<int> b)
    {
        r[0] = d.Bits(5, 9);
        r[1] = d.Bits(35, 5);
        r[2] = d.Bits(65, 5);
        r[3] = d.Bits(71, 5);
        g[0] = d.Bits(15, 9);
        g[1] = d.Bits(45, 5);
        g[2] = d.Bits(41, 4) | (d.Bit(24) << 4);
        g[3] = d.Bits(51, 4) | (d.Bit(40) << 4);
        b[0] = d.Bits(25, 9);
        b[1] = d.Bits(55, 5);
        b[2] = d.Bits(61, 4) | (d.Bit(14) << 4);
        b[3] = d.Bit(50) | (d.Bit(60) << 1) | (d.Bit(70) << 2) | (d.Bit(76) << 3) | (d.Bit(34) << 4);
        return d.Bits(77, 5);
    }

    // Mode 6: 5-bit mode (10010), 8:6:5:5, 2 subsets, transformed
    private static int Extract6(BcnBitReader d, Span<int> r, Span<int> g, Span<int> b)
    {
        r[0] = d.Bits(5, 8);
        r[1] = d.Bits(35, 6);
        r[2] = d.Bits(65, 6);
        r[3] = d.Bits(71, 6);
        g[0] = d.Bits(15, 8);
        g[1] = d.Bits(45, 5);
        g[2] = d.Bits(41, 4) | (d.Bit(24) << 4);
        g[3] = d.Bits(51, 4) | (d.Bit(13) << 4);
        b[0] = d.Bits(25, 8);
        b[1] = d.Bits(55, 5);
        b[2] = d.Bits(61, 4) | (d.Bit(14) << 4);
        b[3] = d.Bit(50) | (d.Bit(60) << 1) | (d.Bit(23) << 2) | (d.Bit(33) << 3) | (d.Bit(34) << 4);
        return d.Bits(77, 5);
    }

    // Mode 7: 5-bit mode (10110), 8:5:6:5, 2 subsets, transformed
    private static int Extract7(BcnBitReader d, Span<int> r, Span<int> g, Span<int> b)
    {
        r[0] = d.Bits(5, 8);
        r[1] = d.Bits(35, 5);
        r[2] = d.Bits(65, 5);
        r[3] = d.Bits(71, 5);
        g[0] = d.Bits(15, 8);
        g[1] = d.Bits(45, 6);
        g[2] = d.Bits(41, 4) | (d.Bit(24) << 4) | (d.Bit(23) << 5);
        g[3] = d.Bits(51, 4) | (d.Bit(40) << 4) | (d.Bit(33) << 5);
        b[0] = d.Bits(25, 8);
        b[1] = d.Bits(55, 5);
        b[2] = d.Bits(61, 4) | (d.Bit(14) << 4);
        b[3] = d.Bit(13) | (d.Bit(60) << 1) | (d.Bit(70) << 2) | (d.Bit(76) << 3) | (d.Bit(34) << 4);
        return d.Bits(77, 5);
    }

    // Mode 8: 5-bit mode (11010), 8:5:5:6, 2 subsets, transformed
    private static int Extract8(BcnBitReader d, Span<int> r, Span<int> g, Span<int> b)
    {
        r[0] = d.Bits(5, 8);
        r[1] = d.Bits(35, 5);
        r[2] = d.Bits(65, 5);
        r[3] = d.Bits(71, 5);
        g[0] = d.Bits(15, 8);
        g[1] = d.Bits(45, 5);
        g[2] = d.Bits(41, 4) | (d.Bit(24) << 4);
        g[3] = d.Bits(51, 4) | (d.Bit(40) << 4);
        b[0] = d.Bits(25, 8);
        b[1] = d.Bits(55, 6);
        b[2] = d.Bits(61, 4) | (d.Bit(14) << 4) | (d.Bit(23) << 5);
        b[3] = d.Bit(50) | (d.Bit(13) << 1) | (d.Bit(70) << 2) | (d.Bit(76) << 3) | (d.Bit(34) << 4) | (d.Bit(33) << 5);
        return d.Bits(77, 5);
    }

    // Mode 9: 5-bit mode (11110), 6:6:6:6, 2 subsets, NON-transformed
    private static int Extract9(BcnBitReader d, Span<int> r, Span<int> g, Span<int> b)
    {
        r[0] = d.Bits(5, 6);
        r[1] = d.Bits(35, 6);
        r[2] = d.Bits(65, 6);
        r[3] = d.Bits(71, 6);
        g[0] = d.Bits(15, 6);
        g[1] = d.Bits(45, 6);
        g[2] = d.Bits(41, 4) | (d.Bit(24) << 4) | (d.Bit(21) << 5);
        g[3] = d.Bits(51, 4) | (d.Bit(11) << 4) | (d.Bit(31) << 5);
        b[0] = d.Bits(25, 6);
        b[1] = d.Bits(55, 6);
        b[2] = d.Bits(61, 4) | (d.Bit(14) << 4) | (d.Bit(22) << 5);
        b[3] = d.Bit(12) | (d.Bit(13) << 1) | (d.Bit(23) << 2) | (d.Bit(32) << 3) | (d.Bit(34) << 4) | (d.Bit(33) << 5);
        return d.Bits(77, 5);
    }

    // Mode 10: 5-bit mode (00011), 10:10:10:10, 1 subset, NON-transformed
    private static int Extract10(BcnBitReader d, Span<int> r, Span<int> g, Span<int> b)
    {
        r[0] = d.Bits(5, 10);
        r[1] = d.Bits(35, 10);
        g[0] = d.Bits(15, 10);
        g[1] = d.Bits(45, 10);
        b[0] = d.Bits(25, 10);
        b[1] = d.Bits(55, 10);
        return 0;
    }

    // Mode 11: 5-bit mode (00111), 11:9:9:9, 1 subset, transformed
    private static int Extract11(BcnBitReader d, Span<int> r, Span<int> g, Span<int> b)
    {
        r[0] = d.Bits(5, 10) | (d.Bit(44) << 10);
        r[1] = d.Bits(35, 9);
        g[0] = d.Bits(15, 10) | (d.Bit(54) << 10);
        g[1] = d.Bits(45, 9);
        b[0] = d.Bits(25, 10) | (d.Bit(64) << 10);
        b[1] = d.Bits(55, 9);
        return 0;
    }

    // Mode 12: 5-bit mode (01011), 12:8:8:8, 1 subset, transformed
    private static int Extract12(BcnBitReader d, Span<int> r, Span<int> g, Span<int> b)
    {
        r[0] = d.Bits(5, 10) | (d.Bit(44) << 10) | (d.Bit(43) << 11);
        r[1] = d.Bits(35, 8);
        g[0] = d.Bits(15, 10) | (d.Bit(54) << 10) | (d.Bit(53) << 11);
        g[1] = d.Bits(45, 8);
        b[0] = d.Bits(25, 10) | (d.Bit(64) << 10) | (d.Bit(63) << 11);
        b[1] = d.Bits(55, 8);
        return 0;
    }

    // Mode 13: 5-bit mode (01111), 16:4:4:4, 1 subset, transformed
    private static int Extract13(BcnBitReader d, Span<int> r, Span<int> g, Span<int> b)
    {
        r[0] = d.Bits(5, 10) | (d.Bit(44) << 10) | (d.Bit(43) << 11) | (d.Bit(42) << 12) | (d.Bit(41) << 13) | (d.Bit(40) << 14) | (d.Bit(39) << 15);
        r[1] = d.Bits(35, 4);
        g[0] = d.Bits(15, 10) | (d.Bit(54) << 10) | (d.Bit(53) << 11) | (d.Bit(52) << 12) | (d.Bit(51) << 13) | (d.Bit(50) << 14) | (d.Bit(49) << 15);
        g[1] = d.Bits(45, 4);
        b[0] = d.Bits(25, 10) | (d.Bit(64) << 10) | (d.Bit(63) << 11) | (d.Bit(62) << 12) | (d.Bit(61) << 13) | (d.Bit(60) << 14) | (d.Bit(59) << 15);
        b[1] = d.Bits(55, 4);
        return 0;
    }

    private static void EncodeBlock(ReadOnlySpan<Vector4> pixels, Span<byte> block, bool signed, bool fastMode)
    {
        Span<ushort> rHalf = stackalloc ushort[16];
        Span<ushort> gHalf = stackalloc ushort[16];
        Span<ushort> bHalf = stackalloc ushort[16];
        ConvertToHalf(pixels, rHalf, gHalf, bHalf, signed);

        Span<Vector3> points = stackalloc Vector3[16];

        for (int i = 0; i < points.Length; i++)
            points[i] = new Vector3(ExpandToInterpolationDomain(rHalf[i], signed), ExpandToInterpolationDomain(gHalf[i], signed), ExpandToInterpolationDomain(bHalf[i], signed));

        Span<int> indices = stackalloc int[16];
        int lastMode = fastMode ? FirstSingleSubsetMode : Modes.Length - 1;
        float bestError = float.PositiveInfinity;
        (Vector3 start, Vector3 end) = FindEndpoints(points);

        for (int pass = 0; pass < EndpointPasses; pass++)
        {
            for (int mode = FirstSingleSubsetMode; mode <= lastMode; mode++)
                bestError = TryEncodeSingleSubset(mode, rHalf, gHalf, bHalf, start, end, signed, bestError, indices, block);

            (start, end) = RefineEndpoints(points, indices, start, end);
        }
    }

    /// <summary>
    /// Finds the ends of the line that best follows the block's colors.
    /// </summary>
    private static (Vector3 Start, Vector3 End) FindEndpoints(ReadOnlySpan<Vector3> points)
    {
        Vector3 mean = Vector3.Zero;

        foreach (Vector3 point in points)
            mean += point / points.Length;

        Vector3 axis = Vector3.Zero;

        foreach (Vector3 point in points)
        {
            if ((point - mean).LengthSquared() > axis.LengthSquared())
                axis = point - mean;
        }

        if (axis == Vector3.Zero)
            return (mean, mean);

        for (int iteration = 0; iteration < AxisIterations; iteration++)
        {
            Vector3 next = Vector3.Zero;
            axis = Vector3.Normalize(axis);

            foreach (Vector3 point in points)
                next += (point - mean) * Vector3.Dot(point - mean, axis);

            axis = next;
        }

        axis = Vector3.Normalize(axis);
        float minimum = 0.0f;
        float maximum = 0.0f;

        foreach (Vector3 point in points)
        {
            float distance = Vector3.Dot(point - mean, axis);
            minimum = MathF.Min(minimum, distance);
            maximum = MathF.Max(maximum, distance);
        }

        return (mean + (axis * minimum), mean + (axis * maximum));
    }

    /// <summary>
    /// Finds the endpoints with the least squared error for the chosen indices.
    /// </summary>
    private static (Vector3 Start, Vector3 End) RefineEndpoints(ReadOnlySpan<Vector3> points, ReadOnlySpan<int> indices, Vector3 start, Vector3 end)
    {
        float startStart = 0.0f;
        float startEnd = 0.0f;
        float endEnd = 0.0f;
        Vector3 startSum = Vector3.Zero;
        Vector3 endSum = Vector3.Zero;

        for (int i = 0; i < points.Length; i++)
        {
            float endWeight = BC6HPartitionTable.Weights4[indices[i]] / 64.0f;
            float startWeight = 1.0f - endWeight;

            startStart += startWeight * startWeight;
            startEnd += startWeight * endWeight;
            endEnd += endWeight * endWeight;
            startSum += points[i] * startWeight;
            endSum += points[i] * endWeight;
        }

        float determinant = (startStart * endEnd) - (startEnd * startEnd);

        if (determinant < 0.0001f)
            return (start, end);

        return (((startSum * endEnd) - (endSum * startEnd)) / determinant, ((endSum * startStart) - (startSum * startEnd)) / determinant);
    }

    private static void ConvertToHalf(ReadOnlySpan<Vector4> pixels, Span<ushort> rHalf, Span<ushort> gHalf, Span<ushort> bHalf, bool signed)
    {
        for (int i = 0; i < 16; i++)
        {
            float rv = pixels[i].X;
            float gv = pixels[i].Y;
            float bv = pixels[i].Z;

            if (!signed)
            {
                rv = MathF.Max(0, rv);
                gv = MathF.Max(0, gv);
                bv = MathF.Max(0, bv);
            }

            rHalf[i] = FloatToHalf(rv);
            gHalf[i] = FloatToHalf(gv);
            bHalf[i] = FloatToHalf(bv);
        }
    }

    /// <summary>
    /// Quantizes a value to a given number of bits.
    /// For unsigned, input is a 16-bit value (0..0xFFFF for unsigned BC6H after unquantize).
    /// For signed, input is a signed 16-bit quantity.
    /// We need to reverse the Unquantize process.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Quantize(int value, int epBits, bool signed)
    {
        if (epBits >= 15) return value;
        if (signed)
        {
            bool neg = value < 0;
            int m = neg ? -value : value;
            int q = m >> (16 - epBits);
            return neg ? -q : q;
        }
        return value >> (16 - epBits);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int HalfToQuantized(ushort h, int epBits, bool signed)
    {
        return Quantize(ExpandToInterpolationDomain(h, signed), epBits, signed);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int ExpandToInterpolationDomain(ushort halfValue, bool signed)
    {
        if (signed)
        {
            int magnitude = halfValue & 0x7FFF;
            int expandedMagnitude = (magnitude * 32 + 30) / 31;
            return (halfValue & 0x8000) != 0 ? -expandedMagnitude : expandedMagnitude;
        }

        return (halfValue * 64 + 30) / 31;
    }

    private static float MeasureBlockError(ReadOnlySpan<ushort> rHalf, ReadOnlySpan<ushort> gHalf, ReadOnlySpan<ushort> bHalf, int rE0, int rE1, int gE0, int gE1, int bE0, int bE1, int epBits, bool transformed, bool signed, ReadOnlySpan<byte> weights, Span<int> bestIndices)
    {
        int rU0 = Unquantize(rE0, epBits, signed);
        int rU1 = Unquantize(rE1, epBits, signed);
        int gU0 = Unquantize(gE0, epBits, signed);
        int gU1 = Unquantize(gE1, epBits, signed);
        int bU0 = Unquantize(bE0, epBits, signed);
        int bU1 = Unquantize(bE1, epBits, signed);

        Span<float> rOriginal = stackalloc float[16];
        Span<float> gOriginal = stackalloc float[16];
        Span<float> bOriginal = stackalloc float[16];

        for (int i = 0; i < 16; i++)
        {
            rOriginal[i] = HalfToFloat(rHalf[i]);
            gOriginal[i] = HalfToFloat(gHalf[i]);
            bOriginal[i] = HalfToFloat(bHalf[i]);
        }

        Span<float> rCandidates = stackalloc float[16];
        Span<float> gCandidates = stackalloc float[16];
        Span<float> bCandidates = stackalloc float[16];

        for (int j = 0; j < weights.Length; j++)
        {
            int w = weights[j];
            rCandidates[j] = HalfToFloat((ushort)FinishUnquantize(InterpolateHalf(rU0, rU1, w), signed));
            gCandidates[j] = HalfToFloat((ushort)FinishUnquantize(InterpolateHalf(gU0, gU1, w), signed));
            bCandidates[j] = HalfToFloat((ushort)FinishUnquantize(InterpolateHalf(bU0, bU1, w), signed));
        }

        return BcSimd.FindBestIndices3Channel(rOriginal, gOriginal, bOriginal, rCandidates[..weights.Length], gCandidates[..weights.Length], bCandidates[..weights.Length], bestIndices);
    }

    /// <summary>
    /// Encodes the block with one of the single-subset modes and keeps it when it beats the best error so far.
    /// </summary>
    private static float TryEncodeSingleSubset(int mode, ReadOnlySpan<ushort> rHalf, ReadOnlySpan<ushort> gHalf, ReadOnlySpan<ushort> bHalf, Vector3 start, Vector3 end, bool signed, float bestError, Span<int> bestIndices, Span<byte> block)
    {
        BC6HModeDescriptor info = Modes[mode];
        Span<int> startValues = stackalloc int[3];
        Span<int> endValues = stackalloc int[3];
        int minimum = signed ? -short.MaxValue : 0;
        int maximum = signed ? short.MaxValue : ushort.MaxValue;
        int deltaLimit = (1 << (info.DeltaBitsR - 1)) - 1;

        for (int channel = 0; channel < 3; channel++)
        {
            startValues[channel] = Quantize(Math.Clamp((int)MathF.Round(start[channel]), minimum, maximum), info.EndpointBits, signed);
            endValues[channel] = Quantize(Math.Clamp((int)MathF.Round(end[channel]), minimum, maximum), info.EndpointBits, signed);

            if (info.Transformed && Math.Abs(endValues[channel] - startValues[channel]) > deltaLimit)
                return bestError;
        }

        Span<int> indices = stackalloc int[16];
        float error = MeasureBlockError(rHalf, gHalf, bHalf, startValues[0], endValues[0], startValues[1], endValues[1], startValues[2], endValues[2], info.EndpointBits, info.Transformed, signed, BC6HPartitionTable.Weights4, indices);

        if (error >= bestError)
            return bestError;

        // The first index is stored without its top bit, so the endpoints swap when it would be set.
        if (indices[0] >= 8)
        {
            Span<int> swapped = startValues;
            startValues = endValues;
            endValues = swapped;

            for (int i = 0; i < indices.Length; i++)
                indices[i] = 15 - indices[i];
        }

        indices.CopyTo(bestIndices);
        block.Clear();

        BcnBitWriter writer = new(block);
        writer.SetBits(0, 0b00011 | ((mode - FirstSingleSubsetMode) << 2), 5);

        for (int channel = 0; channel < 3; channel++)
        {
            int second = info.Transformed ? endValues[channel] - startValues[channel] : endValues[channel];
            writer.SetBits(5 + (channel * 10), startValues[channel], 10);
            writer.SetBits(35 + (channel * 10), second, info.DeltaBitsR);

            // Base bits above the tenth are stored in reverse, ending at the top of the second endpoint's field.
            for (int bit = 10; bit < info.EndpointBits; bit++)
                writer.SetBit(54 + (channel * 10) - bit, startValues[channel] >> bit);
        }

        writer.SetBits(65, indices[0], 3);

        for (int i = 1; i < indices.Length; i++)
            writer.SetBits(64 + (i * 4), indices[i], 4);

        return error;
    }
}
