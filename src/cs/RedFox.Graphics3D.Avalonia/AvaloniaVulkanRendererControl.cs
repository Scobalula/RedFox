using Avalonia;
using Avalonia.Controls;
using Avalonia.Rendering;
using RedFox.Avalonia.Themes;
using RedFox.Graphics3D.Vulkan;
using RedFox.Graphics3D.Rendering;
using RedFox.Graphics3D.Rendering.Hosting;
using RedFox.Graphics3D.Rendering.Materials;
using System.Diagnostics;
using System.Numerics;

namespace RedFox.Graphics3D.Avalonia;

/// <summary>
/// Hosts the RedFox Vulkan scene renderer inside an Avalonia control, sharing frames with the Avalonia Vulkan compositor.
/// </summary>
public sealed class AvaloniaVulkanRendererControl : Control, ICustomHitTest
{
    /// <summary>
    /// Defines the <see cref="Scene"/> property.
    /// </summary>
    public static readonly StyledProperty<Scene?> SceneProperty =
        AvaloniaProperty.Register<AvaloniaVulkanRendererControl, Scene?>(nameof(Scene));

    /// <summary>
    /// Defines the <see cref="Camera"/> property.
    /// </summary>
    public static readonly StyledProperty<Camera?> CameraProperty =
        AvaloniaProperty.Register<AvaloniaVulkanRendererControl, Camera?>(nameof(Camera));

    /// <summary>
    /// Defines the <see cref="ViewportController"/> property.
    /// </summary>
    public static readonly StyledProperty<SceneViewportController?> ViewportControllerProperty =
        AvaloniaProperty.Register<AvaloniaVulkanRendererControl, SceneViewportController?>(nameof(ViewportController));

    /// <summary>
    /// Defines the <see cref="SelectedNode"/> property.
    /// </summary>
    public static readonly StyledProperty<SceneNode?> SelectedNodeProperty =
        AvaloniaProperty.Register<AvaloniaVulkanRendererControl, SceneNode?>(nameof(SelectedNode));

    /// <summary>
    /// Defines the <see cref="ClearColor"/> property.
    /// </summary>
    public static readonly StyledProperty<Vector4> ClearColorProperty =
        AvaloniaProperty.Register<AvaloniaVulkanRendererControl, Vector4>(nameof(ClearColor), RedFoxThemeColors.SceneBackgroundVector);

    /// <summary>
    /// Defines the <see cref="UseViewBasedLighting"/> property.
    /// </summary>
    public static readonly StyledProperty<bool> UseViewBasedLightingProperty =
        AvaloniaProperty.Register<AvaloniaVulkanRendererControl, bool>(nameof(UseViewBasedLighting));

    /// <summary>
    /// Defines the <see cref="UseFlatShading"/> property.
    /// </summary>
    public static readonly StyledProperty<bool> UseFlatShadingProperty = AvaloniaProperty.Register<AvaloniaVulkanRendererControl, bool>(nameof(UseFlatShading));

    /// <summary>
    /// Defines the <see cref="MaterialChannel"/> property.
    /// </summary>
    public static readonly StyledProperty<MaterialChannel> MaterialChannelProperty = AvaloniaProperty.Register<AvaloniaVulkanRendererControl, MaterialChannel>(nameof(MaterialChannel));

    /// <summary>
    /// Defines the <see cref="WireframeMode"/> property.
    /// </summary>
    public static readonly StyledProperty<WireframeMode> WireframeModeProperty = AvaloniaProperty.Register<AvaloniaVulkanRendererControl, WireframeMode>(nameof(WireframeMode));

    /// <summary>
    /// Defines the <see cref="WireframeColor"/> property.
    /// </summary>
    public static readonly StyledProperty<Vector4> WireframeColorProperty = AvaloniaProperty.Register<AvaloniaVulkanRendererControl, Vector4>(nameof(WireframeColor), new Vector4(0.78f, 0.84f, 0.94f, 1.0f));

    /// <summary>
    /// Defines the <see cref="ShowNormals"/> property.
    /// </summary>
    public static readonly StyledProperty<bool> ShowNormalsProperty = AvaloniaProperty.Register<AvaloniaVulkanRendererControl, bool>(nameof(ShowNormals));

    /// <summary>
    /// Defines the <see cref="SkinningMode"/> property.
    /// </summary>
    public static readonly StyledProperty<SkinningMode> SkinningModeProperty =
        AvaloniaProperty.Register<AvaloniaVulkanRendererControl, SkinningMode>(nameof(SkinningMode), SkinningMode.Linear);

    public static readonly StyledProperty<int> AntiAliasingSamplesProperty =
        AvaloniaProperty.Register<AvaloniaVulkanRendererControl, int>(nameof(AntiAliasingSamples), 4);

    public static readonly StyledProperty<ShadowQuality> ShadowQualityProperty =
        AvaloniaProperty.Register<AvaloniaVulkanRendererControl, ShadowQuality>(nameof(ShadowQuality), ShadowQuality.High);

    public static readonly StyledProperty<float> ShadowSoftnessProperty =
        AvaloniaProperty.Register<AvaloniaVulkanRendererControl, float>(nameof(ShadowSoftness), 1.0f);

    public static readonly StyledProperty<float> ShadowStrengthProperty =
        AvaloniaProperty.Register<AvaloniaVulkanRendererControl, float>(nameof(ShadowStrength), 1.0f);

    public static readonly StyledProperty<AmbientOcclusionQuality> AmbientOcclusionQualityProperty = AvaloniaProperty.Register<AvaloniaVulkanRendererControl, AmbientOcclusionQuality>(nameof(AmbientOcclusionQuality), AmbientOcclusionQuality.High);

    public static readonly StyledProperty<float> AmbientOcclusionRadiusProperty = AvaloniaProperty.Register<AvaloniaVulkanRendererControl, float>(nameof(AmbientOcclusionRadius), 0.08f);

    public static readonly StyledProperty<float> AmbientOcclusionIntensityProperty = AvaloniaProperty.Register<AvaloniaVulkanRendererControl, float>(nameof(AmbientOcclusionIntensity), 1.5f);

    public static readonly StyledProperty<RayTracingQuality> RayTracingQualityProperty = AvaloniaProperty.Register<AvaloniaVulkanRendererControl, RayTracingQuality>(nameof(RayTracingQuality), RayTracingQuality.High);

    /// <summary>
    /// Defines the <see cref="IsAnimationPaused"/> property.
    /// </summary>
    public static readonly StyledProperty<bool> IsAnimationPausedProperty =
        AvaloniaProperty.Register<AvaloniaVulkanRendererControl, bool>(nameof(IsAnimationPaused));

    private readonly OrbitCamera _fallbackCamera = new("AvaloniaFallbackCamera");
    private AvaloniaCameraInputAdapter? _inputAdapter;
    private AvaloniaVulkanSurface? _surface;
    private ICommandList? _clearCommandList;
    private SceneRenderer? _renderer;
    private Scene? _subscribedScene;
    private DateTimeOffset _lastFrameTime = DateTimeOffset.UtcNow;
    private bool _framePending;

    static AvaloniaVulkanRendererControl()
    {
        SceneProperty.Changed.AddClassHandler<AvaloniaVulkanRendererControl>((control, e) => control.OnScenePropertyChanged(e));
        CameraProperty.Changed.AddClassHandler<AvaloniaVulkanRendererControl>((control, _) => control.RequestFrame());
        ViewportControllerProperty.Changed.AddClassHandler<AvaloniaVulkanRendererControl>((control, e) => control.OnViewportControllerPropertyChanged(e));
        ClearColorProperty.Changed.AddClassHandler<AvaloniaVulkanRendererControl>((control, _) => control.ApplyRendererProperties());
        UseViewBasedLightingProperty.Changed.AddClassHandler<AvaloniaVulkanRendererControl>((control, _) => control.ApplyRendererProperties());
        UseFlatShadingProperty.Changed.AddClassHandler<AvaloniaVulkanRendererControl>((control, _) => control.ApplyRendererProperties());
        MaterialChannelProperty.Changed.AddClassHandler<AvaloniaVulkanRendererControl>((control, _) => control.ApplyRendererProperties());
        ShowNormalsProperty.Changed.AddClassHandler<AvaloniaVulkanRendererControl>((control, _) => control.ApplyRendererProperties());
        WireframeModeProperty.Changed.AddClassHandler<AvaloniaVulkanRendererControl>((control, _) => control.ApplyRendererProperties());
        WireframeColorProperty.Changed.AddClassHandler<AvaloniaVulkanRendererControl>((control, _) => control.ApplyRendererProperties());
        SkinningModeProperty.Changed.AddClassHandler<AvaloniaVulkanRendererControl>((control, _) => control.ApplyRendererProperties());
        AntiAliasingSamplesProperty.Changed.AddClassHandler<AvaloniaVulkanRendererControl>((control, _) => control.ApplyRendererProperties());
        ShadowQualityProperty.Changed.AddClassHandler<AvaloniaVulkanRendererControl>((control, _) => control.ApplyRendererProperties());
        ShadowSoftnessProperty.Changed.AddClassHandler<AvaloniaVulkanRendererControl>((control, _) => control.ApplyRendererProperties());
        ShadowStrengthProperty.Changed.AddClassHandler<AvaloniaVulkanRendererControl>((control, _) => control.ApplyRendererProperties());
        AmbientOcclusionQualityProperty.Changed.AddClassHandler<AvaloniaVulkanRendererControl>((control, _) => control.ApplyRendererProperties());
        AmbientOcclusionRadiusProperty.Changed.AddClassHandler<AvaloniaVulkanRendererControl>((control, _) => control.ApplyRendererProperties());
        AmbientOcclusionIntensityProperty.Changed.AddClassHandler<AvaloniaVulkanRendererControl>((control, _) => control.ApplyRendererProperties());
        RayTracingQualityProperty.Changed.AddClassHandler<AvaloniaVulkanRendererControl>((control, _) => control.ApplyRendererProperties());
        IsAnimationPausedProperty.Changed.AddClassHandler<AvaloniaVulkanRendererControl>((control, _) => control.RequestFrame());
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="AvaloniaVulkanRendererControl"/> class.
    /// </summary>
    public AvaloniaVulkanRendererControl()
    {
        Focusable = true;
        _fallbackCamera.Distance = 4.0f;
        _fallbackCamera.ApplyOrbit();
    }

    /// <summary>
    /// Occurs after a scene frame is rendered.
    /// </summary>
    public event EventHandler<AvaloniaRenderFrameEventArgs>? RenderFrame;

    /// <summary>
    /// Gets or sets the scene bound to the renderer control.
    /// </summary>
    public Scene? Scene
    {
        get => GetValue(SceneProperty);
        set => SetValue(SceneProperty, value);
    }

    /// <summary>
    /// Gets or sets the camera bound to the renderer control.
    /// </summary>
    public Camera? Camera
    {
        get => GetValue(CameraProperty);
        set => SetValue(CameraProperty, value);
    }

    /// <summary>
    /// Gets or sets the viewport controller used to update camera, scene, and render state.
    /// </summary>
    public SceneViewportController? ViewportController
    {
        get => GetValue(ViewportControllerProperty);
        set => SetValue(ViewportControllerProperty, value);
    }

    /// <summary>
    /// Gets or sets the selected scene node.
    /// </summary>
    public SceneNode? SelectedNode
    {
        get => GetValue(SelectedNodeProperty);
        set => SetValue(SelectedNodeProperty, value);
    }

    /// <summary>
    /// Gets or sets the clear color applied at frame start.
    /// </summary>
    public Vector4 ClearColor
    {
        get => GetValue(ClearColorProperty);
        set => SetValue(ClearColorProperty, value);
    }

    /// <summary>
    /// Gets or sets a value indicating whether view-based lighting is enabled.
    /// </summary>
    public bool UseViewBasedLighting
    {
        get => GetValue(UseViewBasedLightingProperty);
        set => SetValue(UseViewBasedLightingProperty, value);
    }

    /// <summary>
    /// Gets or sets a value indicating whether materials are drawn with their base color only, without lighting.
    /// </summary>
    public bool UseFlatShading
    {
        get => GetValue(UseFlatShadingProperty);
        set => SetValue(UseFlatShadingProperty, value);
    }

    /// <summary>
    /// Gets or sets which material channel surfaces are drawn with.
    /// </summary>
    public MaterialChannel MaterialChannel
    {
        get => GetValue(MaterialChannelProperty);
        set => SetValue(MaterialChannelProperty, value);
    }

    /// <summary>
    /// Gets or sets how mesh wireframes are drawn.
    /// </summary>
    public WireframeMode WireframeMode
    {
        get => GetValue(WireframeModeProperty);
        set => SetValue(WireframeModeProperty, value);
    }

    /// <summary>
    /// Gets or sets the color mesh wireframes are drawn with.
    /// </summary>
    public Vector4 WireframeColor
    {
        get => GetValue(WireframeColorProperty);
        set => SetValue(WireframeColorProperty, value);
    }

    /// <summary>
    /// Gets or sets whether vertex normal direction lines are shown.
    /// </summary>
    public bool ShowNormals
    {
        get => GetValue(ShowNormalsProperty);
        set => SetValue(ShowNormalsProperty, value);
    }

    /// <summary>
    /// Gets or sets the renderer skinning mode.
    /// </summary>
    public SkinningMode SkinningMode
    {
        get => GetValue(SkinningModeProperty);
        set => SetValue(SkinningModeProperty, value);
    }

    public int AntiAliasingSamples
    {
        get => GetValue(AntiAliasingSamplesProperty);
        set => SetValue(AntiAliasingSamplesProperty, value);
    }

    public ShadowQuality ShadowQuality
    {
        get => GetValue(ShadowQualityProperty);
        set => SetValue(ShadowQualityProperty, value);
    }

    public float ShadowSoftness
    {
        get => GetValue(ShadowSoftnessProperty);
        set => SetValue(ShadowSoftnessProperty, value);
    }

    public float ShadowStrength
    {
        get => GetValue(ShadowStrengthProperty);
        set => SetValue(ShadowStrengthProperty, value);
    }

    public AmbientOcclusionQuality AmbientOcclusionQuality
    {
        get => GetValue(AmbientOcclusionQualityProperty);
        set => SetValue(AmbientOcclusionQualityProperty, value);
    }

    public float AmbientOcclusionRadius
    {
        get => GetValue(AmbientOcclusionRadiusProperty);
        set => SetValue(AmbientOcclusionRadiusProperty, value);
    }

    public float AmbientOcclusionIntensity
    {
        get => GetValue(AmbientOcclusionIntensityProperty);
        set => SetValue(AmbientOcclusionIntensityProperty, value);
    }

    public RayTracingQuality RayTracingQuality
    {
        get => GetValue(RayTracingQualityProperty);
        set => SetValue(RayTracingQualityProperty, value);
    }

    /// <summary>
    /// Gets or sets a value indicating whether scene animation is paused.
    /// </summary>
    public bool IsAnimationPaused
    {
        get => GetValue(IsAnimationPausedProperty);
        set => SetValue(IsAnimationPausedProperty, value);
    }

    /// <summary>
    /// Gets or sets the renderer factory used when the Vulkan surface is initialized.
    /// </summary>
    public Func<IGraphicsDevice, SceneRenderer>? RendererFactory { get; set; }

    /// <summary>
    /// Gets the active scene renderer, when initialized.
    /// </summary>
    public SceneRenderer? Renderer => _renderer;

    /// <summary>
    /// Requests a render after external scene graph mutation.
    /// </summary>
    public void InvalidateScene() => RequestFrame();

    /// <inheritdoc/>
    protected override async void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);

        AvaloniaVulkanSurface surface = await AvaloniaVulkanSurface.CreateAsync(this);
        VulkanGraphicsDevice graphicsDevice = surface.GraphicsDevice;

        ((MaterialTypeRegistry)graphicsDevice.MaterialTypes).KeepUnusedPipelines = true;

        _surface			= surface;
        _clearCommandList	= graphicsDevice.CreateCommandList();
        _renderer			= RendererFactory?.Invoke(graphicsDevice) ?? CreateDefaultRenderer(graphicsDevice);
        _inputAdapter		= new AvaloniaCameraInputAdapter(this);

        _renderer.Initialize();
        _inputAdapter.InputChanged += OnInputChanged;

        SubscribeScene(GetActiveScene());
        ApplyRendererProperties();
        RequestFrame();
    }

    /// <inheritdoc/>
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);

        if (_surface == null)
        {
            return;
        }

        if (_renderer is not null && _subscribedScene is not null)
        {
            _renderer.ReleaseResources(_subscribedScene);
        }

        UnsubscribeScene();

        if (_inputAdapter is not null)
        {
            _inputAdapter.InputChanged -= OnInputChanged;
            _inputAdapter.Dispose();
        }

        _surface.GraphicsDevice.FlushUploads();
        _renderer?.Dispose();
        (_surface.GraphicsDevice.MaterialTypes as MaterialTypeRegistry)?.ReleaseUnusedPipelines();
        _surface.Dispose();

        _inputAdapter		= null;
        _renderer			= null;
        _clearCommandList	= null;
        _surface			= null;
    }

    /// <inheritdoc/>
    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        _surface?.Resize(e.NewSize);
        RequestFrame();
    }

    private static SceneRenderer CreateDefaultRenderer(IGraphicsDevice graphicsDevice)
    {
        return new SceneRenderer(graphicsDevice, RedFoxThemeColors.SceneBackgroundVector, new Vector3(0.13f, 0.13f, 0.16f), new Vector3(-0.4f, -1.0f, -0.2f), Vector3.One, 0.8f, false, SkinningMode.Linear);
    }

    private void OnScenePropertyChanged(AvaloniaPropertyChangedEventArgs e)
    {
        Scene? oldScene = e.OldValue as Scene;
        if (_renderer is not null && oldScene is not null && !ReferenceEquals(oldScene, GetActiveScene()))
        {
            _renderer.ReleaseResources(oldScene);
        }

        UnsubscribeScene();
        SubscribeScene(GetActiveScene());
        RequestFrame();
    }

    private void OnViewportControllerPropertyChanged(AvaloniaPropertyChangedEventArgs e)
    {
        Scene? oldScene = (e.OldValue as SceneViewportController)?.Scene ?? Scene;
        Scene? newScene = GetActiveScene();
        if (_renderer is not null && oldScene is not null && !ReferenceEquals(oldScene, newScene))
        {
            _renderer.ReleaseResources(oldScene);
        }

        UnsubscribeScene();
        SubscribeScene(newScene);
        RequestFrame();
    }

    private Scene? GetActiveScene() => ViewportController?.Scene ?? Scene;

    private void SubscribeScene(Scene? scene)
    {
        if (scene is null || ReferenceEquals(scene, _subscribedScene))
        {
            return;
        }

        _subscribedScene = scene;
        _subscribedScene.Changed += OnSceneChanged;
    }

    private void UnsubscribeScene()
    {
        if (_subscribedScene is null)
        {
            return;
        }

        _subscribedScene.Changed -= OnSceneChanged;
        _subscribedScene = null;
    }

    private void OnSceneChanged(object? sender, SceneChangedEventArgs e)
    {
        if (e.Kind == SceneChangeKind.NodeRemoved && e.Node is not null)
        {
            _renderer?.ReleaseResources(e.Node);
        }

        RequestFrame();
    }

    private void OnInputChanged(object? sender, EventArgs e) => RequestFrame();

    private void ApplyRendererProperties()
    {
        if (_renderer is null)
        {
            return;
        }

        _renderer.ClearColor				= ClearColor;
        _renderer.UseViewBasedLighting		= UseViewBasedLighting;
        _renderer.UseFlatShading			= UseFlatShading;
        _renderer.MaterialChannel			= MaterialChannel;
        _renderer.WireframeMode				= WireframeMode;
        _renderer.WireframeColor			= WireframeColor;
        _renderer.ShowNormals				= ShowNormals;
        _renderer.SkinningMode				= SkinningMode;
        _renderer.AntiAliasingSamples		= Math.Max(AntiAliasingSamples, 1);
        _renderer.ShadowQuality				= ShadowQuality;
        _renderer.ShadowSoftness			= ShadowSoftness;
        _renderer.ShadowStrength			= ShadowStrength;
        _renderer.AmbientOcclusionQuality	= AmbientOcclusionQuality;
        _renderer.AmbientOcclusionRadius	= AmbientOcclusionRadius;
        _renderer.AmbientOcclusionIntensity	= AmbientOcclusionIntensity;
        _renderer.RayTracingQuality			= RayTracingQuality;
        RequestFrame();
    }

    private void RequestFrame()
    {
        if (_framePending || _surface == null)
        {
            return;
        }

        _framePending = true;
        TopLevel.GetTopLevel(this)?.RequestAnimationFrame(_ => RenderNextFrame());
    }

    private async void RenderNextFrame()
    {
        _framePending = false;

        AvaloniaVulkanSurface? surface = _surface;
        SceneRenderer? renderer = _renderer;

        if (surface == null || renderer == null)
        {
            return;
        }

        double renderScaling = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1.0;
        int width = Math.Max(1, (int)Math.Ceiling(Bounds.Width * renderScaling));
        int height = Math.Max(1, (int)Math.Ceiling(Bounds.Height * renderScaling));

        await surface.PresentAsync(width, height, () => RenderScene(renderer, width, height));
        RequestFrame();
    }

    private void RenderScene(SceneRenderer renderer, int width, int height)
    {
        SceneViewportController? viewportController = ViewportController;
        Scene? scene = viewportController?.Scene ?? Scene;
        DateTimeOffset now = DateTimeOffset.UtcNow;
        float deltaTime = Math.Clamp((float)(now - _lastFrameTime).TotalSeconds, 0.0f, 0.25f);

        _lastFrameTime = now;
        renderer.ExternalAntiAliasingSamples = 1;
        renderer.Resize(width, height);

        if (scene is null)
        {
            ICommandList commandList = _clearCommandList!;
            Vector4 color = ClearColor;

            commandList.Reset();
            commandList.SetRenderTarget(null);
            commandList.SetViewport(width, height);
            commandList.ClearRenderTarget(color.X, color.Y, color.Z, color.W, 1.0f);
            _surface!.GraphicsDevice.Submit(commandList);
            return;
        }

        Camera camera = viewportController?.Camera ?? Camera ?? _fallbackCamera;
        camera.AspectRatio = (float)width / height;
        _inputAdapter ??= new AvaloniaCameraInputAdapter(this);
        scene.IsAnimationPaused = IsAnimationPaused;
        long renderStartTimestamp = Stopwatch.GetTimestamp();

        if (viewportController is not null)
        {
            viewportController.ResizeViewport(width, height);
            viewportController.UpdateAndRender(renderer, _inputAdapter, deltaTime);
        }
        else
        {
            camera.UpdateInput(deltaTime, _inputAdapter.ReadInput());
            scene.Update(deltaTime);
            renderer.Render(scene, camera.GetView(), deltaTime);
        }

        TimeSpan renderDuration = Stopwatch.GetElapsedTime(renderStartTimestamp);
        RenderFrame?.Invoke(this, new AvaloniaRenderFrameEventArgs(renderer, scene, camera, TimeSpan.FromSeconds(deltaTime), renderDuration));
    }

    bool ICustomHitTest.HitTest(Point point)
    {
        return new Rect(Bounds.Size).Contains(point);
    }
}
