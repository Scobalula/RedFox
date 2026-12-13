using System.Numerics;
using System.Runtime.InteropServices;

namespace RedFox.Graphics3D.Vulkan;

/// <summary>
/// The per-instance data ray traced hits read, laid out to match the trace shader.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct VulkanRayTracingInstance
{
    public Matrix4x4 DiffuseTransform;
    public Vector4 DiffuseBias;
    public Vector4 BaseColor;
    public Vector4 Emissive;
    public Matrix4x4 EmissiveTransform;
    public Vector4 EmissiveBias;
    public Vector2 Tiling;
    public int EmissiveIndex;
    public uint EmissiveDecodeSrgb;
    public ulong Vertices;
    public ulong Indices;
    public uint FirstIndex;
    public uint IndexIs16;
    public int TextureIndex;
    public uint DecodeSrgb;
}
