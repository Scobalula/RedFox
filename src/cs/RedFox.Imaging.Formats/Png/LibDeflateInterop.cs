using System.Runtime.InteropServices;

namespace RedFox.Imaging.Formats.Png;

internal static partial class LibDeflateInterop
{
    [LibraryImport("libdeflate", EntryPoint = "libdeflate_alloc_compressor")]
    internal static partial nint AllocateCompressor(int level);

    [LibraryImport("libdeflate", EntryPoint = "libdeflate_free_compressor")]
    internal static partial void FreeCompressor(nint compressor);

    [LibraryImport("libdeflate", EntryPoint = "libdeflate_zlib_compress_bound")]
    internal static partial nuint GetZLibBound(nint compressor, nuint sourceSize);

    [LibraryImport("libdeflate", EntryPoint = "libdeflate_zlib_compress")]
    internal static partial nuint CompressZLib(nint compressor, ReadOnlySpan<byte> source, nuint sourceSize, Span<byte> destination, nuint destinationSize);
}
