using RedFox.Graphics3D.Rendering;
using Silk.NET.Core.Native;
using Silk.NET.Shaderc;
using System.Runtime.InteropServices;

namespace RedFox.Graphics3D.Vulkan;

/// <summary>
/// Compiles Vulkan GLSL into SPIR-V.
/// </summary>
public static unsafe class VulkanShaderCompiler
{
    private static readonly Shaderc Api = Shaderc.GetApi();

    /// <summary>
    /// Compiles GLSL source into SPIR-V.
    /// </summary>
    /// <param name="source">The GLSL source with includes already resolved.</param>
    /// <param name="stage">The shader stage.</param>
    /// <param name="name">The shader name used in error messages.</param>
    /// <returns>The SPIR-V words.</returns>
    public static uint[] Compile(string source, ShaderStage stage, string name)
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

            result = Api.CompileIntoSpv(compiler, source, (nuint)System.Text.Encoding.UTF8.GetByteCount(source), kind, name, "main", options);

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
