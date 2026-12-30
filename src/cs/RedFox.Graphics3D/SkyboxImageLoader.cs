using System.Numerics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using RedFox.Imaging;
using RedFox.Imaging.IO;
using RedFox.Imaging.Primitives;

namespace RedFox.Graphics3D;

/// <summary>
/// Loads equirectangular panoramas as skyboxes, baking the blur levels and lights once and keeping the result as a KTX file.
/// A baked file can be shipped as the skybox itself, which loads without any processing.
/// </summary>
/// <param name="translators">The image formats used to read panoramas and baked files.</param>
/// <param name="cacheDirectory">The folder baked files are kept in.</param>
public sealed class SkyboxImageLoader(ImageTranslatorManager translators, string cacheDirectory) : ITextureLoader
{
    private const int MaxWidth = 4096;
    private const int RoughnessLevels = 7;
    private const string BakeVersion = "ggx-3";
    private const string VersionKey = "RedFox.SkyboxVersion";
    private const string BakedExtension = ".ktx";

    private readonly Lock _sync = new();

    /// <inheritdoc/>
    public Image? Load(Texture texture, ImageTranslatorManager translatorManager, MipType mipType)
    {
        lock (_sync)
        {
            return LoadBakedOrBake(texture.EffectiveFilePath);
        }
    }

    /// <summary>
    /// Bakes a panorama into a compressed skybox that loads without any processing once saved as a KTX file.
    /// </summary>
    /// <param name="panorama">The equirectangular panorama, twice as wide as it is tall.</param>
    /// <returns>The baked skybox.</returns>
    public static Image Bake(Image panorama)
    {
        return Compress(panorama, Prefilter(panorama));
    }

    private Image LoadBakedOrBake(string sourcePath)
    {
        string cachePath = GetCachePath(sourcePath);

        if (TryReadBaked(sourcePath) is { } shipped)
            return shipped;

        if (TryReadBaked(cachePath) is { } cached)
            return cached;

        Image source = translators.Read(sourcePath);
        Image baked = Prefilter(source);
        _ = Task.Run(() => SaveBaked(source, baked, cachePath));
        return baked;
    }

    private Image? TryReadBaked(string path)
    {
        if (!path.EndsWith(BakedExtension, StringComparison.OrdinalIgnoreCase) || !File.Exists(path))
            return null;

        Image image = translators.Read(path);
        return image.Metadata.TryGetValue(VersionKey, out byte[]? version) && version.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(BakeVersion)) ? image : null;
    }

    /// <summary>
    /// Saves the baked image for next time. A failed save only means baking again.
    /// </summary>
    private void SaveBaked(Image source, Image baked, string cachePath)
    {
        string temporaryPath = Path.Combine(cacheDirectory, Path.GetRandomFileName() + BakedExtension);
        Image compressed = Compress(source, baked);

        try
        {
            Directory.CreateDirectory(cacheDirectory);
            translators.Write(temporaryPath, compressed);
            File.Move(temporaryPath, cachePath, true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            File.Delete(temporaryPath);
        }
    }

    private string GetCachePath(string sourcePath)
    {
        FileInfo source = new(sourcePath);
        string key = $"{source.Name.ToUpperInvariant()}|{source.Length}|{source.LastWriteTimeUtc.Ticks}|{BakeVersion}";
        return Path.Combine(cacheDirectory, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)), 0, 8) + BakedExtension);
    }

    /// <summary>
    /// Compresses a copy of the baked image, as the renderer may be using the original.
    /// </summary>
    private static Image Compress(Image source, Image baked)
    {
        Image compressed = new(baked.Info, baked.PixelData.ToArray()) { Metadata = baked.Metadata };
        compressed.Convert(ImageFormat.BC6HUF16);

        if (source.Format == compressed.Format && source.Width == compressed.Width && source.Height == compressed.Height)
            source.GetSlice(0).PixelSpan.CopyTo(compressed.GetSlice(0).PixelSpan);

        return compressed;
    }

    private static Image Prefilter(Image source)
    {
        Image image = new(source.Info with { MipLevels = 1 }, source.GetSlice().PixelSpan.ToArray());
        image.Convert(ImageFormat.R16G16B16A16Float);

        while (image.Width > MaxWidth)
            image = EnvironmentPrefilter.Halve(image);

        int mipLevels = Math.Min(RoughnessLevels, BitOperations.Log2((uint)Math.Max(image.Width, image.Height)) + 1);
        Image baked = EnvironmentPrefilter.Prefilter(image, mipLevels);

        baked.Metadata = new Dictionary<string, byte[]>
        {
            [VersionKey] = Encoding.UTF8.GetBytes(BakeVersion),
            [EnvironmentLightExtractor.MetadataKey] = MemoryMarshal.AsBytes(EnvironmentLightExtractor.Extract(image).AsSpan()).ToArray(),
        };

        return baked;
    }
}
