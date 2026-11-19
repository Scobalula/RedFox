using RedFox.Imaging;
using RedFox.Imaging.Formats.RedFoxImage;
using RedFox.Imaging.IO;
using RedFox.Imaging.Primitives;
using RedFox.Tests.Compression;

namespace RedFox.Tests.Imaging;

public sealed class RedFoxImageTranslatorTests
{
    [Theory]
    [InlineData(ImageCompressionPreference.None)]
    [InlineData(ImageCompressionPreference.Fast)]
    public void RoundTrip_PreservesAllSupportedStorageAndVolumeArrays(ImageCompressionPreference compression)
    {
        ImageTranslatorOptions options = new()
        {
            Compression = compression
        };

        RedFoxImageTranslator translator = new();
        foreach (ImageFormat format in Enum.GetValues<ImageFormat>())
        {
            if (!ImageFormatInfo.IsBlockCompressed(format) && !ImageFormatInfo.TryGetBitsPerPixel(format, out _))
                continue;
            Image source = new(7, 5, 3, 2, 3, format);
            new Random(42).NextBytes(source.PixelData);
            using MemoryStream stream = new();
            translator.Write(stream, source, options);
            Assert.True(stream.Length > 40);
            using ShortReadStream input = new(stream.ToArray());
            Image loaded = translator.Read(input);
            Assert.Equal(source.Info, loaded.Info);
            Assert.Equal(source.PixelData.ToArray(), loaded.PixelData.ToArray());
            Assert.Equal(source.SliceCount, loaded.SliceCount);
        }
    }

    [Fact]
    public void VersionOneFixture_ProbesAndReadsAtOffset()
    {
        byte[] fixture = [82, 70, 73, 77, 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 61, 0, 0, 0, 0, 0, 0, 0, 10, 0, 0, 0, 40, 181, 47, 253, 32, 1, 9, 0, 0, 123];

        RedFoxImageTranslator translator = new();
        using MemoryStream stream = new([0, .. fixture, 99]);
        stream.Position = 1;
        Assert.Equal(new ImageInfo(1, 1, ImageFormat.R8Unorm), translator.ReadInfo(stream));
        Assert.Equal(37, stream.Position);
        stream.Position = 1;
        Assert.Equal(123, translator.Read(stream).PixelData[0]);
        Assert.Equal(51, stream.Position);
        fixture[4] = 2;
        Assert.Throws<NotSupportedException>(() => translator.Read(new MemoryStream(fixture)));
        Assert.Throws<EndOfStreamException>(() => translator.Read(new MemoryStream(new byte[3])));
    }

    [Theory]
    [InlineData(ImageCompressionPreference.Default)]
    [InlineData(ImageCompressionPreference.None)]
    [InlineData(ImageCompressionPreference.Fast)]
    [InlineData(ImageCompressionPreference.Balanced)]
    [InlineData(ImageCompressionPreference.SmallestSize)]
    public void RoundTrip_RespectsCompressionPreference(ImageCompressionPreference compression)
    {
        ImageTranslatorOptions options = new()
        {
            Compression = compression
        };

        RedFoxImageTranslator translator = new();

        Image source = new(256, 256, ImageFormat.R8Unorm);
        source.PixelData.Fill(123);

        using MemoryStream stream = new();
        translator.Write(stream, source, options);

        if (compression is ImageCompressionPreference.Default or ImageCompressionPreference.None)
        {
            Assert.Equal(40 + source.PixelData.Length, stream.Length);
            Assert.Equal(source.PixelData.ToArray(), stream.ToArray()[40..]);
        }
        else
        {
            Assert.True(stream.Length < source.PixelData.Length / 10);
        }

        stream.Position = 0;
        Image loaded = translator.Read(stream);
        Assert.Equal(source.PixelData.ToArray(), loaded.PixelData.ToArray());
    }

    [Fact]
    public void Read_RejectsInvalidCompressedPayloads()
    {
        ImageTranslatorOptions options = new()
        {
            Compression = ImageCompressionPreference.Fast
        };

        RedFoxImageTranslator translator = new();
        using MemoryStream stream = new();
        translator.Write(stream, new Image(1, 1, ImageFormat.R8Unorm, [123]), options);
        byte[] file = stream.ToArray();

        Assert.Throws<InvalidDataException>(() => translator.Read(new MemoryStream(file[..^1])));
        using ShortReadStream truncated = new(file[..^1]);
        Assert.Throws<EndOfStreamException>(() => translator.Read(truncated));

        byte[] invalidLength = (byte[])file.Clone();
        BitConverter.GetBytes(-1).CopyTo(invalidLength, 36);
        Assert.Throws<InvalidDataException>(() => translator.Read(new MemoryStream(invalidLength)));

        byte[] wrongSize = (byte[])file.Clone();
        BitConverter.GetBytes(2).CopyTo(wrongSize, 8);
        Assert.Throws<InvalidDataException>(() => translator.Read(new MemoryStream(wrongSize)));

        file[40] = 0;
        Assert.Throws<InvalidDataException>(() => translator.Read(new MemoryStream(file)));
    }
}
