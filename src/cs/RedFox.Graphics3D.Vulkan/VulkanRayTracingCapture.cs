using System.Numerics;
using RedFox.Graphics3D.Rendering;
using Silk.NET.Vulkan;
using Silk.NET.Vulkan.Extensions.KHR;

namespace RedFox.Graphics3D.Vulkan;

/// <summary>
/// The world-space vertices a draw wrote during the ray tracing prepass and the bottom-level acceleration structure built from them.
/// </summary>
internal sealed unsafe class VulkanRayTracingCapture : IDisposable
{
    private const int VertexStride = 32;

    private readonly VulkanGraphicsDevice _device;
    private readonly KhrAccelerationStructure _accelerationStructure;
    private Silk.NET.Vulkan.Buffer _blasBuffer;
    private VulkanMemoryAllocation _blasAllocation;
    private int _frameCount;
    private (Matrix4x4 Model, Matrix4x4 SceneAxis, int Revision)? _staticGeometry;

    /// <summary>
    /// Gets the buffer the draw writes this frame.
    /// </summary>
    public VulkanBuffer Current { get; private set; }

    /// <summary>
    /// Gets the buffer the draw wrote last frame.
    /// </summary>
    public VulkanBuffer Previous { get; private set; }

    /// <summary>
    /// Gets a value indicating whether <see cref="Previous"/> holds last frame's vertices.
    /// </summary>
    public bool HasPrevious => _frameCount > 1;

    /// <summary>
    /// Gets the number of vertices captured.
    /// </summary>
    public int VertexCount { get; }

    /// <summary>
    /// Gets the bottom-level acceleration structure.
    /// </summary>
    public AccelerationStructureKHR Blas { get; private set; }

    /// <summary>
    /// Gets the device address of the bottom-level acceleration structure.
    /// </summary>
    public ulong BlasAddress { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the acceleration structure has been built once and can be refit.
    /// </summary>
    public bool IsBuilt { get; private set; }

    /// <summary>
    /// Gets or sets the shading data hits on this draw read.
    /// </summary>
    public VulkanRayTracingInstance Instance { get; set; }

    /// <summary>
    /// Gets the index buffer the draw used.
    /// </summary>
    public required VulkanBuffer IndexBuffer { get; init; }

    /// <summary>
    /// Gets the first index the draw used.
    /// </summary>
    public required int StartIndex { get; init; }

    /// <summary>
    /// Gets the number of indices the draw used.
    /// </summary>
    public required int IndexCount { get; init; }

    /// <summary>
    /// Gets the base vertex the draw used.
    /// </summary>
    public required int BaseVertex { get; init; }

    /// <summary>
    /// Gets the device address of this frame's first vertex the draw references.
    /// </summary>
    public ulong VertexAddress => _device.GetBufferAddress(Current.Handle) + (ulong)(BaseVertex * VertexStride);

    /// <summary>
    /// Initializes a new instance of the <see cref="VulkanRayTracingCapture"/> class.
    /// </summary>
    /// <param name="device">The graphics device.</param>
    /// <param name="accelerationStructure">The acceleration structure extension.</param>
    /// <param name="vertexCount">The number of vertices the draw can reference.</param>
    public VulkanRayTracingCapture(VulkanGraphicsDevice device, KhrAccelerationStructure accelerationStructure, int vertexCount)
    {
        _device					= device;
        _accelerationStructure	= accelerationStructure;
        VertexCount				= vertexCount;
        Current					= CreateVertexBuffer();
        Previous				= CreateVertexBuffer();
    }

    /// <summary>
    /// Swaps the current and previous buffers so the draw writes over the oldest frame.
    /// </summary>
    /// <param name="pipeline">The draw pipeline.</param>
    /// <param name="revision">The position buffer revision.</param>
    /// <returns>Whether the bottom-level structure needs updating.</returns>
    public bool Advance(VulkanPipelineState pipeline, int revision)
    {
        (Current, Previous) = (Previous, Current);
        _frameCount++;

        if (!pipeline.TryGetUniform("SkinInfluenceCount", out int skin) || skin > 0 || !pipeline.TryGetUniform("MorphTargetCount", out int morph) || morph > 0 || !pipeline.TryGetUniform("Model", out Matrix4x4 model) || !pipeline.TryGetUniform("SceneAxis", out Matrix4x4 sceneAxis))
        {
            _staticGeometry = null;
            return true;
        }

        bool changed	= !IsBuilt || _staticGeometry != (model, sceneAxis, revision);
        _staticGeometry	= (model, sceneAxis, revision);
        return changed;
    }

    /// <summary>
    /// Describes the triangles the draw wrote this frame.
    /// </summary>
    /// <returns>The geometry.</returns>
    public AccelerationStructureGeometryKHR CreateGeometry()
    {
        bool is16Bit = IndexBuffer.ElementType is GpuBufferElementType.UInt8 or GpuBufferElementType.UInt16;

        return new AccelerationStructureGeometryKHR
        {
            SType			= StructureType.AccelerationStructureGeometryKhr,
            GeometryType	= GeometryTypeKHR.TrianglesKhr,
            Flags			= GeometryFlagsKHR.OpaqueBitKhr,
            Geometry		= new AccelerationStructureGeometryDataKHR
            {
                Triangles = new AccelerationStructureGeometryTrianglesDataKHR
                {
                    SType			= StructureType.AccelerationStructureGeometryTrianglesDataKhr,
                    VertexFormat	= Format.R32G32B32Sfloat,
                    VertexData		= new DeviceOrHostAddressConstKHR { DeviceAddress = VertexAddress },
                    VertexStride	= VertexStride,
                    MaxVertex		= (uint)(VertexCount - 1 - BaseVertex),
                    IndexType		= is16Bit ? IndexType.Uint16 : IndexType.Uint32,
                    IndexData		= new DeviceOrHostAddressConstKHR { DeviceAddress = _device.GetBufferAddress(IndexBuffer.Handle) + (ulong)(StartIndex * (is16Bit ? 2 : 4)) },
                },
            },
        };
    }

    /// <summary>
    /// Creates the acceleration structure the first time it is built.
    /// </summary>
    /// <param name="size">The acceleration structure size in bytes.</param>
    public void EnsureBlas(ulong size)
    {
        if (Blas.Handle != 0)
        {
            return;
        }

        _blasBuffer	= _device.CreateRawBuffer((int)size, BufferUsageFlags.AccelerationStructureStorageBitKhr | BufferUsageFlags.ShaderDeviceAddressBit, MemoryPropertyFlags.DeviceLocalBit, out _blasAllocation);
        Blas		= _device.CreateAccelerationStructure(_accelerationStructure, _blasBuffer, size, AccelerationStructureTypeKHR.BottomLevelKhr);
        BlasAddress	= _device.GetAccelerationStructureAddress(_accelerationStructure, Blas);
    }

    /// <summary>
    /// Records that the acceleration structure was built.
    /// </summary>
    public void MarkBuilt()
    {
        IsBuilt = true;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Blas.Handle != 0)
        {
            _accelerationStructure.DestroyAccelerationStructure(_device.Context.Device, Blas, null);
            _device.Context.Vk.DestroyBuffer(_device.Context.Device, _blasBuffer, null);
            _device.Allocator.Free(_blasAllocation);
        }

        Current.Dispose();
        Previous.Dispose();
    }

    private VulkanBuffer CreateVertexBuffer()
    {
        return (VulkanBuffer)_device.CreateBuffer(VertexCount * VertexStride, VertexStride, BufferUsage.Vertex | BufferUsage.ShaderStorage);
    }
}
