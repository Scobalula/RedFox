using Silk.NET.Vulkan;

namespace RedFox.Graphics3D.Vulkan;

/// <summary>
/// The CPU copy of a stage's default uniform block, uploaded with every draw.
/// </summary>
/// <param name="Binding">The descriptor binding.</param>
/// <param name="Stage">The stage that reads the block.</param>
/// <param name="Members">The block members by name.</param>
/// <param name="Data">The block contents.</param>
public sealed record VulkanUniformBlock(int Binding, ShaderStageFlags Stage, Dictionary<string, VulkanUniformMember> Members, byte[] Data)
{
    /// <summary>
    /// Writes a uniform value when the block has it.
    /// </summary>
    /// <param name="name">The uniform name, optionally with an array index such as <c>Lights[2]</c>.</param>
    /// <param name="value">The value bytes.</param>
    /// <returns><see langword="true"/> when the block has the uniform.</returns>
    public bool TrySet(string name, ReadOnlySpan<byte> value)
    {
        int index		= 0;
        int bracket		= name.IndexOf('[');
        string baseName	= name;

        if (bracket > 0)
        {
            baseName	= name[..bracket];
            index		= int.Parse(name.AsSpan(bracket + 1, name.Length - bracket - 2));
        }

        if (!Members.TryGetValue(baseName, out VulkanUniformMember member))
        {
            return false;
        }

        int offset = member.Offset + index * member.ArrayStride;

        if (offset + value.Length > member.Offset + member.Size)
        {
            return false;
        }

        value.CopyTo(Data.AsSpan(offset));
        return true;
    }
}
