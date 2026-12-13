namespace RedFox.Graphics3D.Vulkan;

/// <summary>
/// Identifies a captured draw across frames.
/// </summary>
/// <param name="Positions">The position buffer.</param>
/// <param name="Indices">The index buffer.</param>
/// <param name="IndexRevision">The index buffer revision.</param>
/// <param name="StartIndex">The first index drawn.</param>
/// <param name="IndexCount">The number of indices drawn.</param>
/// <param name="BaseVertex">The base vertex.</param>
/// <param name="Occurrence">How many identical draws came before this one in the frame.</param>
internal readonly record struct VulkanRayTracingCaptureKey(VulkanBuffer Positions, VulkanBuffer Indices, int IndexRevision, int StartIndex, int IndexCount, int BaseVertex, int Occurrence);
