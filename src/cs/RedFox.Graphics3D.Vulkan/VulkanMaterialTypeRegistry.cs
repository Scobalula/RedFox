using RedFox.Graphics3D.Rendering.Materials;

namespace RedFox.Graphics3D.Vulkan;

/// <summary>
/// The material type registry with the built-in material types for Vulkan.
/// </summary>
internal sealed class VulkanMaterialTypeRegistry() : MaterialTypeRegistry(VulkanMaterialShaderFactory.Instance, BuiltInMaterialTypes.CreateDefinitions(VulkanMaterialShaderFactory.Instance))
{
}
