using RedFox.Imaging;
using RedFox.Imaging.Formats.RedFoxImage;
using RedFox.Imaging.Primitives;
using RedFox.Tests.Compression;

namespace RedFox.Tests.Imaging;

public sealed class RedFoxImageTranslatorTests
{
    [Fact]
    public void RoundTrip_PreservesAllSupportedStorageAndVolumeArrays()
    {
        RedFoxImageTranslator translator = new();
        foreach (ImageFormat format in Enum.GetValues<ImageFormat>())
        {
            if (!ImageFormatInfo.IsBlockCompressed(format) && !ImageFormatInfo.TryGetBitsPerPixel(format, out _))
                continue;
            Image source = new(7, 5, 3, 2, 3, format);
            new Random(42).NextBytes(source.PixelData);
            using MemoryStream stream = new();
            translator.Write(stream, source);
            Assert.Equal(36 + source.PixelData.Length, stream.Length);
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
        byte[] fixture = [82, 70, 73, 77, 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 61, 0, 0, 0, 0, 0, 0, 0, 123];

        RedFoxImageTranslator translator = new();
        using MemoryStream stream = new([0, .. fixture, 99]);
        stream.Position = 1;
        Assert.Equal(new ImageInfo(1, 1, ImageFormat.R8Unorm), translator.ReadInfo(stream));
        Assert.Equal(37, stream.Position);
        stream.Position = 1;
        Assert.Equal(123, translator.Read(stream).PixelData[0]);
        Assert.Equal(38, stream.Position);
        using MemoryStream output = new();
        translator.Write(output, new Image(1, 1, ImageFormat.R8Unorm, [123]));
        Assert.Equal(fixture, output.ToArray());
        fixture[4] = 2;
        Assert.Throws<NotSupportedException>(() => translator.Read(new MemoryStream(fixture)));
        Assert.Throws<EndOfStreamException>(() => translator.Read(new MemoryStream(new byte[3])));
    }
}
