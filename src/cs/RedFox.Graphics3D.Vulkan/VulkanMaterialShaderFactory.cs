using RedFox.Graphics3D.Rendering;
using RedFox.Graphics3D.Rendering.Materials;
using System.Text;

namespace RedFox.Graphics3D.Vulkan;

/// <summary>
/// Loads material shaders from the GLSL shader folder.
/// </summary>
internal sealed class VulkanMaterialShaderFactory : IMaterialShaderFactory
{
    internal static VulkanMaterialShaderFactory Instance { get; } = new();

    IGpuShader IMaterialShaderFactory.CreateShader(IGraphicsDevice graphicsDevice, string shaderName, ShaderStage stage)
    {
        string source = stage switch
        {
            ShaderStage.Vertex		=> VulkanShaderSourceLoader.LoadVertexSource(shaderName),
            ShaderStage.Fragment	=> VulkanShaderSourceLoader.LoadFragmentSource(shaderName),
            ShaderStage.Compute		=> VulkanShaderSourceLoader.LoadComputeSource(shaderName),
            _						=> throw new ArgumentOutOfRangeException(nameof(stage), stage, "Unsupported shader stage."),
        };

        return new VulkanShader(stage, $"{shaderName}/{stage}", VulkanShaderCompiler.Compile(source, stage, $"{shaderName}/{stage}"));
    }
}
