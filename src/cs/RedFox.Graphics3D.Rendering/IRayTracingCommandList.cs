using System.Numerics;

namespace RedFox.Graphics3D.Rendering;

/// <summary>
/// A command list that can ray trace GI, reflections and shadows from the geometry drawn in the depth prepass.
/// </summary>
public interface IRayTracingCommandList
{
    /// <summary>
    /// Gets a value indicating whether the GPU supports ray tracing.
    /// </summary>
    bool SupportsRayTracing { get; }

    /// <summary>
    /// Starts capturing the geometry and surface data of the depth prepass draws that follow.
    /// </summary>
    /// <param name="viewProjection">The view-projection matrix of this frame.</param>
    void BeginRayTracingCapture(Matrix4x4 viewProjection);

    /// <summary>
    /// Ends the capture, traces the lighting and sets it as global textures for the forward pass.
    /// </summary>
    /// <param name="depthTexture">The depth prepass depth.</param>
    /// <param name="surfaceTexture">The depth prepass surface data.</param>
    /// <param name="cameraPosition">The camera position.</param>
    /// <param name="quality">The ray tracing quality.</param>
    void TraceLighting(IGpuTexture depthTexture, IGpuTexture surfaceTexture, Vector3 cameraPosition, RayTracingQuality quality);
}
