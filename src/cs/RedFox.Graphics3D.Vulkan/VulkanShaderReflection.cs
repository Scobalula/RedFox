using Silk.NET.SPIRV.Reflect;
using Silk.NET.Core.Native;

namespace RedFox.Graphics3D.Vulkan;

/// <summary>
/// The uniform blocks, samplers, storage buffers and vertex inputs a SPIR-V shader declares.
/// </summary>
public sealed unsafe class VulkanShaderReflection
{
    private static readonly Reflect Api = Reflect.GetApi();

    /// <summary>
    /// Gets the uniform blocks.
    /// </summary>
    public List<VulkanUniformBlock> UniformBlocks { get; } = [];

    /// <summary>
    /// Gets the samplers.
    /// </summary>
    public List<VulkanSamplerBinding> Samplers { get; } = [];

    /// <summary>
    /// Gets the storage buffer bindings.
    /// </summary>
    public List<int> StorageBufferBindings { get; } = [];

    /// <summary>
    /// Gets the vertex input locations by name.
    /// </summary>
    public Dictionary<string, int> InputLocations { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Initializes a new instance of the <see cref="VulkanShaderReflection"/> class.
    /// </summary>
    /// <param name="words">The SPIR-V words.</param>
    /// <param name="stage">The shader stage.</param>
    /// <param name="name">The shader name used in error messages.</param>
    public VulkanShaderReflection(uint[] words, Silk.NET.Vulkan.ShaderStageFlags stage, string name)
    {
        ReflectShaderModule module;

        fixed (uint* code = words)
        {
            if (Api.CreateShaderModule((nuint)(words.Length * sizeof(uint)), code, &module) != Result.Success)
            {
                throw new InvalidOperationException($"Failed to reflect shader '{name}'.");
            }
        }

        try
        {
            for (int i = 0; i < module.DescriptorBindingCount; i++)
            {
                AddBinding(module.DescriptorBindings[i], stage, name);
            }

            if (stage == Silk.NET.Vulkan.ShaderStageFlags.VertexBit)
            {
                for (int i = 0; i < module.InputVariableCount; i++)
                {
                    InterfaceVariable* input = module.InputVariables[i];

                    if (input->BuiltIn < 0)
                    {
                        InputLocations[SilkMarshal.PtrToString((nint)input->Name)!] = (int)input->Location;
                    }
                }
            }
        }
        finally
        {
            Api.DestroyShaderModule(&module);
        }
    }

    private void AddBinding(DescriptorBinding binding, Silk.NET.Vulkan.ShaderStageFlags stage, string name)
    {
        switch (binding.DescriptorType)
        {
            case DescriptorType.UniformBuffer:
                UniformBlocks.Add(new VulkanUniformBlock((int)binding.Binding, stage, ReadMembers(binding.Block), new byte[binding.Block.PaddedSize]));
                break;
            case DescriptorType.CombinedImageSampler:
                VulkanImageType imageType = new((int)binding.Image.Dim, binding.Image.Arrayed != 0, binding.Image.Depth == 1, (binding.TypeDescription->TypeFlags & (uint)TypeFlagBits.Int) != 0);
                Samplers.Add(new VulkanSamplerBinding(SilkMarshal.PtrToString((nint)binding.Name)!, (int)binding.Binding, imageType) { Stages = stage });
                break;
            case DescriptorType.StorageBuffer:
                StorageBufferBindings.Add((int)binding.Binding);
                break;
            default:
                throw new NotSupportedException($"Shader '{name}' declares a {binding.DescriptorType} at binding {binding.Binding}, which material shaders do not support.");
        }
    }

    private static Dictionary<string, VulkanUniformMember> ReadMembers(BlockVariable block)
    {
        Dictionary<string, VulkanUniformMember> members = new(StringComparer.Ordinal);

        for (int i = 0; i < block.MemberCount; i++)
        {
            BlockVariable member = block.Members[i];
            members[SilkMarshal.PtrToString((nint)member.Name)!] = new VulkanUniformMember((int)member.Offset, (int)member.Size, (int)member.Array.Stride);
        }

        return members;
    }
}
