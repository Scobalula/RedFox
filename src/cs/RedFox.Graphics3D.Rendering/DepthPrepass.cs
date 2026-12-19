using RedFox.Imaging.Primitives;

namespace RedFox.Graphics3D.Rendering;

internal sealed class DepthPrepass(IGraphicsDevice graphicsDevice, IReadOnlyList<IRenderHandle> handles, IReadOnlyList<IRenderHandle> rayTracingHandles) : RenderPass
{
    private const string SceneDepthMapName = "SceneDepthMap";

    private IGpuTexture?		_depthTexture;
    private IGpuTexture?		_surfaceTexture;
    private IGpuRenderTarget?	_renderTarget;
    private int					_width	= 1;
    private int					_height	= 1;

    public override RenderPassPhase Phase => RenderPassPhase.Prepass;

    public bool CaptureSurfaces { get; set; }

    public IGpuTexture? DepthTexture => _depthTexture;

    public IGpuTexture? SurfaceTexture => _surfaceTexture;

    public override void Resize(int width, int height)
    {
        if (_width != width || _height != height)
        {
            ReleaseTargets();
        }

        _width	= width;
        _height	= height;
    }

    protected override void ExecutePass(RenderFrameContext context)
    {
        ICommandList	commandList	= context.GetRequired<ICommandList>();
        CameraView		view		= context.View;

        if (_renderTarget is not null && CaptureSurfaces != (_surfaceTexture is not null))
        {
            ReleaseTargets();
        }

        if (_renderTarget is null)
        {
            _depthTexture	= graphicsDevice.CreateTexture(_width, _height, ImageFormat.D32Float, TextureUsage.DepthStencil | TextureUsage.Sampled);
            _surfaceTexture	= CaptureSurfaces ? graphicsDevice.CreateTexture(_width, _height, ImageFormat.R32G32B32A32Float, TextureUsage.RenderTarget | TextureUsage.Sampled) : null;
            _renderTarget	= graphicsDevice.CreateRenderTarget(_surfaceTexture, _depthTexture);
        }

        commandList.SetViewport(_width, _height);
        commandList.SetRenderTarget(_renderTarget);
        commandList.ClearRenderTarget(0.0f, 0.0f, 0.0f, 0.0f, depth: 1.0f);
        IReadOnlyList<IRenderHandle> meshes = CaptureSurfaces ? rayTracingHandles : handles;
        SceneTraversal.Render(meshes, commandList, RenderFlags.DepthPrepass, view.ViewMatrix, view.ProjectionMatrix, SceneRenderer.GetSceneAxisMatrix(context.Scene.UpAxis), view.Position, context.ViewportSize);
        commandList.SetGlobalTexture(SceneDepthMapName, _depthTexture);
    }

    protected override void DisposeResources()
    {
        ReleaseTargets();
    }

    private void ReleaseTargets()
    {
        _renderTarget?.Dispose();
        _renderTarget = null;
        _depthTexture?.Dispose();
        _depthTexture = null;
        _surfaceTexture?.Dispose();
        _surfaceTexture = null;
    }
}
