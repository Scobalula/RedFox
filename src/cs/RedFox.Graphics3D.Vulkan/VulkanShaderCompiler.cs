using RedFox.Graphics3D.Rendering;
using Silk.NET.Core.Native;
using Silk.NET.Shaderc;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace RedFox.Graphics3D.Vulkan;

/// <summary>
/// Compiles Vulkan GLSL into SPIR-V.
/// </summary>
public static unsafe class VulkanShaderCompiler
{
    private const string CacheVersion = "vulkan13-1";

    private static readonly Shaderc Api = Shaderc.GetApi();
    private static readonly string CacheDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RedFox", "Shaders");

    /// <summary>
    /// Loads the SPIR-V for GLSL source from the disk cache, compiling it the first time.
    /// </summary>
    /// <param name="source">The GLSL source with includes already resolved.</param>
    /// <param name="stage">The shader stage.</param>
    /// <param name="name">The shader name used in error messages.</param>
    /// <returns>The SPIR-V words.</returns>
    public static uint[] Compile(string source, ShaderStage stage, string name)
    {
        string key			= Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{CacheVersion}|{stage}|{source}")));
        string cachePath	= Path.Combine(CacheDirectory, $"{key}.spv");

        if (File.Exists(cachePath))
        {
            return MemoryMarshal.Cast<byte, uint>(File.ReadAllBytes(cachePath)).ToArray();
        }

        uint[] words = CompileSource(source, stage, name);
        WriteCache(cachePath, words);
        return words;
    }

    private static void WriteCache(string cachePath, uint[] words)
    {
        string temporaryPath = $"{cachePath}.{Guid.NewGuid():N}.tmp";

        try
        {
            Directory.CreateDirectory(CacheDirectory);
            File.WriteAllBytes(temporaryPath, MemoryMarshal.AsBytes(words.AsSpan()));
            File.Move(temporaryPath, cachePath, true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }

    private static uint[] CompileSource(string source, ShaderStage stage, string name)
    {
        ShaderKind kind = stage switch
        {
            ShaderStage.Vertex		=> ShaderKind.VertexShader,
            ShaderStage.Fragment	=> ShaderKind.FragmentShader,
            ShaderStage.Compute		=> ShaderKind.ComputeShader,
            _						=> throw new ArgumentOutOfRangeException(nameof(stage), stage, "Unsupported shader stage."),
        };

        Compiler* compiler		= Api.CompilerInitialize();
        CompileOptions* options	= Api.CompileOptionsInitialize();
        CompilationResult* result = null;

        try
        {
            Api.CompileOptionsSetSourceLanguage(options, SourceLanguage.Glsl);
            Api.CompileOptionsSetTargetEnv(options, TargetEnv.Vulkan, (uint)EnvVersion.Vulkan13);
            Api.CompileOptionsSetOptimizationLevel(options, OptimizationLevel.Zero);

            result = Api.CompileIntoSpv(compiler, source, (nuint)Encoding.UTF8.GetByteCount(source), kind, name, "main", options);

            if (Api.ResultGetCompilationStatus(result) != CompilationStatus.Success)
            {
                throw new InvalidOperationException($"Failed to compile shader '{name}' for Vulkan: {Api.ResultGetErrorMessageS(result)}");
            }

            ReadOnlySpan<byte> bytes = new(Api.ResultGetBytes(result), (int)Api.ResultGetLength(result));
            return MemoryMarshal.Cast<byte, uint>(bytes).ToArray();
        }
        finally
        {
            Api.ResultRelease(result);
            Api.CompileOptionsRelease(options);
            Api.CompilerRelease(compiler);
        }
    }
}
