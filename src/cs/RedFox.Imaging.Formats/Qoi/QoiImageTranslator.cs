using System.Buffers.Binary;
using System.Text;
using RedFox.Imaging.IO;
using RedFox.Imaging.Primitives;

namespace RedFox.Imaging.Formats.Qoi;

/// <summary>
/// Reads and writes Quite OK Image (QOI) files.
/// </summary>
public sealed class QoiImageTranslator : ImageTranslator
{
    private const byte OpIndex = 0x00;
    private const byte OpDiff  = 0x40;
    private const byte OpLuma  = 0x80;
    private const byte OpRun   = 0xC0;
    private const byte OpRgb   = 0xFE;
    private const byte OpRgba  = 0xFF;
    private const byte Mask2   = 0xC0;

    /// <inheritdoc/>
    public override string Name => nameof(QoiImageTranslator);

    /// <inheritdoc/>
    public override bool CanRead => true;

    /// <inheritdoc/>
    public override bool CanWrite => true;

    /// <inheritdoc/>
    public override bool CanReadInfo => true;

    /// <inheritdoc/>
    public override IReadOnlyList<string> Extensions { get; } = [".qoi"];

    /// <inheritdoc/>
    public override ImageInfo ReadInfo(Stream stream)
    {
        using BinaryReader reader = new(stream, Encoding.UTF8, true);

        Span<byte> magic = stackalloc byte[4];
        stream.ReadExactly(magic);

        if (!magic.SequenceEqual("qoif"u8))
            throw new InvalidDataException("Invalid image signature.");

        uint width = BinaryPrimitives.ReverseEndianness(reader.ReadUInt32());
        uint height = BinaryPrimitives.ReverseEndianness(reader.ReadUInt32());
        byte channels = reader.ReadByte();
        byte colorspace = reader.ReadByte();

        if (width == 0 || height == 0 || width > int.MaxValue || height > int.MaxValue)
            throw new InvalidDataException("Invalid image dimensions.");
        if (channels is not (3 or 4) || colorspace > 1)
            throw new InvalidDataException("Invalid image channels or colorspace.");

        ImageInfo info = new((int)width, (int)height, ImageFormat.R8G8B8A8Unorm);
        info.Validate();

        return info;
    }

    /// <inheritdoc/>
    public override Image Read(Stream stream)
    {
        ImageInfo info = ReadInfo(stream);
        using BinaryReader reader = new(stream, Encoding.UTF8, true);

        Image image = new(info);
        Span<byte> pixels = image.PixelData;
        Span<byte> index = stackalloc byte[64 * 4];
        byte r = 0, g = 0, b = 0, a = 255;
        int run = 0;

        for (int i = 0; i < pixels.Length; i += 4)
        {
            if (run > 0)
            {
                run--;
            }
            else
            {
                byte op = reader.ReadByte();

                if (op == OpRgb)
                {
                    r = reader.ReadByte();
                    g = reader.ReadByte();
                    b = reader.ReadByte();
                }
                else if (op == OpRgba)
                {
                    r = reader.ReadByte();
                    g = reader.ReadByte();
                    b = reader.ReadByte();
                    a = reader.ReadByte();
                }
                else if ((op & Mask2) == OpIndex)
                {
                    int slot = op * 4;
                    r = index[slot];
                    g = index[slot + 1];
                    b = index[slot + 2];
                    a = index[slot + 3];
                }
                else if ((op & Mask2) == OpDiff)
                {
                    r += (byte)(((op >> 4) & 0x03) - 2);
                    g += (byte)(((op >> 2) & 0x03) - 2);
                    b += (byte)((op & 0x03) - 2);
                }
                else if ((op & Mask2) == OpLuma)
                {
                    byte next = reader.ReadByte();
                    int dg = (op & 0x3F) - 32;
                    g += (byte)dg;
                    r += (byte)(dg - 8 + ((next >> 4) & 0x0F));
                    b += (byte)(dg - 8 + (next & 0x0F));
                }
                else
                {
                    run = op & 0x3F;
                }

                int hash = HashSlot(r, g, b, a);
                index[hash]		= r;
                index[hash + 1]	= g;
                index[hash + 2]	= b;
                index[hash + 3]	= a;
            }

            pixels[i]		= r;
            pixels[i + 1]	= g;
            pixels[i + 2]	= b;
            pixels[i + 3]	= a;
        }

        return image;
    }

    /// <inheritdoc/>
    public override void Write(Stream stream, Image image)
    {
        ArgumentNullException.ThrowIfNull(image);

        byte[] rgba = Rgba8PixelConverter.Extract(image.GetSlice(0, 0, 0), image.Format, "QOI");
        using BinaryWriter writer = new(stream, Encoding.UTF8, true);

        writer.Write("qoif"u8);
        writer.Write(BinaryPrimitives.ReverseEndianness((uint)image.Width));
        writer.Write(BinaryPrimitives.ReverseEndianness((uint)image.Height));
        writer.Write((byte)4);
        writer.Write((byte)0);

        Span<byte> index = stackalloc byte[64 * 4];
        byte pr = 0, pg = 0, pb = 0, pa = 255;
        int run = 0;

        for (int i = 0; i < rgba.Length; i += 4)
        {
            byte r = rgba[i], g = rgba[i + 1], b = rgba[i + 2], a = rgba[i + 3];

            if (r == pr && g == pg && b == pb && a == pa)
            {
                run++;

                if (run == 62 || i + 4 == rgba.Length)
                {
                    writer.Write((byte)(OpRun | (run - 1)));
                    run = 0;
                }

                continue;
            }

            if (run > 0)
            {
                writer.Write((byte)(OpRun | (run - 1)));
                run = 0;
            }

            int hash = HashSlot(r, g, b, a);

            if (index[hash] == r && index[hash + 1] == g && index[hash + 2] == b && index[hash + 3] == a)
            {
                writer.Write((byte)(OpIndex | (hash / 4)));
            }
            else
            {
                index[hash]		= r;
                index[hash + 1]	= g;
                index[hash + 2]	= b;
                index[hash + 3]	= a;

                if (a == pa)
                {
                    int dr = (sbyte)(r - pr);
                    int dg = (sbyte)(g - pg);
                    int db = (sbyte)(b - pb);
                    int drdg = dr - dg;
                    int dbdg = db - dg;

                    if (dr is >= -2 and <= 1 && dg is >= -2 and <= 1 && db is >= -2 and <= 1)
                    {
                        writer.Write((byte)(OpDiff | ((dr + 2) << 4) | ((dg + 2) << 2) | (db + 2)));
                    }
                    else if (dg is >= -32 and <= 31 && drdg is >= -8 and <= 7 && dbdg is >= -8 and <= 7)
                    {
                        writer.Write((byte)(OpLuma | (dg + 32)));
                        writer.Write((byte)(((drdg + 8) << 4) | (dbdg + 8)));
                    }
                    else
                    {
                        writer.Write(OpRgb);
                        writer.Write(r);
                        writer.Write(g);
                        writer.Write(b);
                    }
                }
                else
                {
                    writer.Write(OpRgba);
                    writer.Write(r);
                    writer.Write(g);
                    writer.Write(b);
                    writer.Write(a);
                }
            }

            pr = r;
            pg = g;
            pb = b;
            pa = a;
        }

        writer.Write("\0\0\0\0\0\0\0\u0001"u8);
    }

    /// <inheritdoc/>
    public override bool IsValid(ReadOnlySpan<byte> header, string filePath, string extension) => header.StartsWith("qoif"u8);

    private static int HashSlot(byte r, byte g, byte b, byte a) => (r * 3 + g * 5 + b * 7 + a * 11) % 64 * 4;
}
