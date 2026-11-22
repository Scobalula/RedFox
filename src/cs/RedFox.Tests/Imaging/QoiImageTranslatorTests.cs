using RedFox.Imaging;
using RedFox.Imaging.Formats.Qoi;
using RedFox.Imaging.Primitives;

namespace RedFox.Tests.Imaging;

public sealed class QoiImageTranslatorTests
{
    [Fact]
    public void RoundTrip_PreservesRgbaPixels()
    {
        Image source = new(37, 19, ImageFormat.R8G8B8A8Unorm);
        Span<byte> pixels = source.PixelData;
        Random random = new(42);

        for (int i = 0; i < pixels.Length; i += 4)
        {
            int pattern = i / 4 % 200;

            if (pattern < 70)
            {
                pixels[i]		= 10;
                pixels[i + 1]	= 20;
                pixels[i + 2]	= 30;
                pixels[i + 3]	= 255;
            }
            else if (pattern < 120)
            {
                pixels[i]		= (byte)(pattern + 1);
                pixels[i + 1]	= (byte)(pattern * 2);
                pixels[i + 2]	= (byte)(pattern - 1);
                pixels[i + 3]	= 255;
            }
            else
            {
                random.NextBytes(pixels.Slice(i, 4));
            }
        }

        QoiImageTranslator translator = new();
        using MemoryStream stream = new();
        translator.Write(stream, source);
        stream.Position = 0;

        Image loaded = translator.Read(stream);

        Assert.Equal(source.Info, loaded.Info);
        Assert.Equal(source.PixelData.ToArray(), loaded.PixelData.ToArray());
        Assert.Equal(stream.Length - 8, stream.Position);
    }
}
