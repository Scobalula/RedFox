using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.Logging;

namespace RedFox.GameExtraction;

/// <summary>
/// Coordinates source mounting, asset reads, and asset export operations.
/// </summary>
public sealed class AssetManager
{
    private const int DefaultHeaderLength = 4096;

    private readonly List<IAssetSourceReader> _sourceReaders = [];
    private readonly List<IAssetHandler> _handlers = [];
    private readonly List<IAssetSource> _sources = [];
    private readonly Dictionary<IAssetSource, AssetSourceRequest> _sourceRequests = [];
    private readonly List<Asset> _assets = [];
    private readonly Dictionary<Type, ServiceRegistration> _services = [];
    private readonly object _sourceLock = new();
    private readonly object _serviceLock = new();
    private readonly SemaphoreSlim _sourceMutationLock = new(1, 1);

    /// <summary>
    /// Initializes a new instance of the <see cref="AssetManager"/> class using the shared <see cref="GameExtractionLogging.Factory"/>.
    /// </summary>
    public AssetManager() : this(GameExtractionLogging.Factory)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="AssetManager"/> class using the supplied logger factory.
    /// </summary>
    /// <param name="loggerFactory">The logger factory used to record manager activity.</param>
    public AssetManager(ILoggerFactory loggerFactory)
    {
        ArgumentNullException.ThrowIfNull(loggerFactory);
        LoggerFactory = loggerFactory;
        Logger = loggerFactory.CreateLogger<AssetManager>();
    }

    /// <summary>
    /// Gets the logger factory supplied by the manager's creator.
    /// </summary>
    public ILoggerFactory LoggerFactory { get; }

    /// <summary>
    /// Gets the logger used by the manager, its source readers, and its asset handlers.
    /// </summary>
    public ILogger Logger { get; }

    /// <summary>
    /// Gets or sets a function that returns the directory, relative to the configured output directory, an asset is exported
    /// into when the export doesn't name one, such as a folder for its game and type. When unset, such assets are exported
    /// directly into the output directory.
    /// </summary>
    public Func<Asset, IAssetSource, string>? OutputDirectoryResolver { get; set; }

    /// <summary>
    /// Occurs after a source has been mounted successfully.
    /// </summary>
    public event EventHandler<SourceEventArgs>? SourceMounted;

    /// <summary>
    /// Occurs when mounting a source fails or is cancelled.
    /// </summary>
    public event EventHandler<AssetOperationFailedEventArgs>? SourceMountFailed;

    /// <summary>
    /// Occurs before a mounted source is unloaded.
    /// </summary>
    public event EventHandler<SourceEventArgs>? SourceUnloading;

    /// <summary>
    /// Occurs after a mounted source has been unloaded.
    /// </summary>
    public event EventHandler<SourceEventArgs>? SourceUnloaded;

    /// <summary>
    /// Occurs when an asset read is about to begin.
    /// </summary>
    public event EventHandler<AssetReadEventArgs>? AssetReadStarting;

    /// <summary>
    /// Occurs after an asset read completes successfully.
    /// </summary>
    public event EventHandler<AssetReadCompletedEventArgs>? AssetReadCompleted;

    /// <summary>
    /// Occurs when an asset export is about to begin.
    /// </summary>
    public event EventHandler<AssetExportEventArgs>? AssetExportStarting;

    /// <summary>
    /// Occurs after an asset export completes successfully or is skipped.
    /// </summary>
    public event EventHandler<AssetExportCompletedEventArgs>? AssetExportCompleted;

    /// <summary>
    /// Occurs when an asset fails during a batch export.
    /// </summary>
    public event EventHandler<AssetExportFailedEventArgs>? AssetExportFailed;

    /// <summary>
    /// Occurs when a manager operation fails.
    /// </summary>
    public event EventHandler<AssetOperationFailedEventArgs>? OperationFailed;

    /// <summary>
    /// Occurs when a status notification is raised for the user.
    /// </summary>
    public event EventHandler<StatusNotificationEventArgs>? StatusNotificationRaised;

    /// <summary>
    /// Gets the registered source readers in evaluation order.
    /// </summary>
    public IReadOnlyList<IAssetSourceReader> SourceReaders
    {
        get
        {
            lock (_sourceLock)
                return _sourceReaders.ToArray();
        }
    }

    /// <summary>
    /// Gets the registered asset handlers in evaluation order.
    /// </summary>
    public IReadOnlyList<IAssetHandler> Handlers
    {
        get
        {
            lock (_sourceLock)
                return _handlers.ToArray();
        }
    }

    /// <summary>
    /// Gets the currently mounted sources.
    /// </summary>
    public IReadOnlyList<IAssetSource> Sources
    {
        get
        {
            lock (_sourceLock)
                return _sources.ToArray();
        }
    }

    /// <summary>
    /// Gets all assets from all mounted sources.
    /// </summary>
    public IReadOnlyList<Asset> Assets
    {
        get
        {
            lock (_sourceLock)
                return _assets.ToArray();
        }
    }

    /// <summary>
    /// Raises a status notification for the user.
    /// </summary>
    /// <param name="kind">The kind of notification.</param>
    /// <param name="message">The notification message.</param>
    public void Notify(StatusNotificationKind kind, string message)
    {
        StatusNotificationRaised?.Invoke(this, new StatusNotificationEventArgs(kind, message));
    }

    /// <summary>
    /// Registers a source reader.
    /// </summary>
    /// <param name="reader">The source reader to register.</param>
    /// <remarks>Readers are evaluated in registration order, so more specific readers should be registered before generic fallbacks.</remarks>
    public void RegisterSourceReader(IAssetSourceReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        lock (_sourceLock)
            _sourceReaders.Add(reader);

        Logger.LogDebug("Registered source reader {Reader}", reader.GetType().Name);
    }

    /// <summary>
    /// Registers an asset handler.
    /// </summary>
    /// <param name="handler">The asset handler to register.</param>
    public void RegisterHandler(IAssetHandler handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        lock (_sourceLock)
            _handlers.Add(handler);

        Logger.LogDebug("Registered asset handler {Handler}", handler.GetType().Name);
    }

    /// <summary>
    /// Registers a service instance for later retrieval.
    /// </summary>
    /// <typeparam name="T">The service type.</typeparam>
    public void RegisterService<T>() where T : class, new() => RegisterService<T>(new T());

    /// <summary>
    /// Registers a service instance for later retrieval.
    /// </summary>
    /// <typeparam name="T">The service type.</typeparam>
    /// <param name="service">The service instance to register.</param>
    public void RegisterService<T>(T service) where T : class
    {
        ArgumentNullException.ThrowIfNull(service);
        lock (_serviceLock)
            _services[typeof(T)] = ServiceRegistration.FromInstance(service);
    }

    /// <summary>
    /// Registers a lazy service factory.
    /// </summary>
    /// <typeparam name="T">The service type.</typeparam>
    /// <param name="factory">The factory used to create the service instance.</param>
    public void RegisterServiceFactory<T>(Func<T> factory) where T : class
    {
        ArgumentNullException.ThrowIfNull(factory);
        RegisterServiceFactory(_ => factory());
    }

    /// <summary>
    /// Registers a lazy service factory that can access the manager.
    /// </summary>
    /// <typeparam name="T">The service type.</typeparam>
    /// <param name="factory">The factory used to create the service instance.</param>
    public void RegisterServiceFactory<T>(Func<AssetManager, T> factory) where T : class
    {
        ArgumentNullException.ThrowIfNull(factory);
        lock (_serviceLock)
            _services[typeof(T)] = ServiceRegistration.FromFactory(manager => factory(manager));
    }

    /// <summary>
    /// Attempts to resolve a previously registered service.
    /// </summary>
    /// <typeparam name="T">The service type.</typeparam>
    /// <param name="service">The resolved service when one is available.</param>
    /// <returns><see langword="true"/> when the service is registered; otherwise, <see langword="false"/>.</returns>
    public bool TryGetService<T>([NotNullWhen(true)] out T? service) where T : class
    {
        ServiceRegistration? registration;
        lock (_serviceLock)
            _services.TryGetValue(typeof(T), out registration);

        service = null;
        if (registration is not null && registration.TryResolve(this, out object? resolved) && resolved is T typedService)
        {
            service = typedService;
            return true;
        }

        service = null;
        return false;
    }

    /// <summary>
    /// Resolves a previously registered service or throws when none is available.
    /// </summary>
    /// <typeparam name="T">The service type.</typeparam>
    /// <returns>The resolved service instance.</returns>
    /// <exception cref="InvalidOperationException">Thrown when the service has not been registered.</exception>
    public T GetRequiredService<T>() where T : class
    {
        if (TryGetService<T>(out T? service))
        {
            return service;
        }

        throw new InvalidOperationException($"No service of type '{typeof(T).FullName}' has been registered.");
    }

    /// <summary>
    /// Finds the first registered source reader that can open the supplied request.
    /// </summary>
    /// <param name="request">The source request to inspect.</param>
    /// <returns>The matching source reader, or <see langword="null"/> when none can open the request.</returns>
    public IAssetSourceReader? FindSourceReader(AssetSourceRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        request.Header = ReadHeader(request);

        IAssetSourceReader[] readers;
        lock (_sourceLock)
            readers = _sourceReaders.ToArray();

        foreach (IAssetSourceReader reader in readers)
        {
            if (reader.CanOpen(request))
            {
                Logger.LogDebug("Selected source reader {Reader} for {Description}", reader.GetType().Name, request.Description);
                return reader;
            }
        }

        Logger.LogDebug("No source reader can open {Description}", request.Description);
        return null;
    }

    /// <summary>
    /// Finds the first registered handler that can process the supplied asset with the provided configuration.
    /// </summary>
    /// <param name="asset">The asset to inspect.</param>
    /// <param name="configuration">The shared settings and options to consider.</param>
    /// <returns>The matching handler, or <see langword="null"/> when none can process the asset.</returns>
    public IAssetHandler? FindHandler(Asset asset, GameExtractionConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(asset);
        ArgumentNullException.ThrowIfNull(configuration);

        if (asset.Handler is not null)
            return asset.Handler;

        IAssetHandler[] handlers;
        lock (_sourceLock)
            handlers = _handlers.ToArray();

        foreach (IAssetHandler handler in handlers)
        {
            if (handler.CanHandle(asset, configuration))
            {
                Logger.LogDebug("Selected handler {Handler} for asset {Asset}", handler.GetType().Name, asset.Name);
                return handler;
            }
        }

        Logger.LogDebug("No registered handler can process asset {Asset}", asset.Name);
        return null;
    }

    /// <summary>
    /// Attempts to retrieve the request that was used to mount a source.
    /// </summary>
    /// <param name="source">The mounted source.</param>
    /// <param name="request">The source request when one is found.</param>
    /// <returns><see langword="true"/> when the request is available; otherwise, <see langword="false"/>.</returns>
    public bool TryGetSourceRequest(IAssetSource source, [NotNullWhen(true)] out AssetSourceRequest? request)
    {
        ArgumentNullException.ThrowIfNull(source);
        lock (_sourceLock)
            return _sourceRequests.TryGetValue(source, out request);
    }

    /// <summary>
    /// Mounts a file-backed source request.
    /// </summary>
    /// <param name="path">The file to mount.</param>
    /// <returns>The mounted source.</returns>
    public Task<IAssetSource> MountFileAsync(string path) =>
        MountFileAsync(path, null, null, CancellationToken.None);

    /// <summary>
    /// Mounts a file-backed source request.
    /// </summary>
    /// <param name="path">The file to mount.</param>
    /// <param name="options">Optional per-mount options.</param>
    /// <returns>The mounted source.</returns>
    public Task<IAssetSource> MountFileAsync(string path, IReadOnlyDictionary<string, object?> options) =>
        MountFileAsync(path, options, null, CancellationToken.None);

    /// <summary>
    /// Mounts a file-backed source request.
    /// </summary>
    /// <param name="path">The file to mount.</param>
    /// <param name="progress">An optional progress sink.</param>
    /// <returns>The mounted source.</returns>
    public Task<IAssetSource> MountFileAsync(string path, IProgress<string> progress) =>
        MountFileAsync(path, null, progress, CancellationToken.None);

    /// <summary>
    /// Mounts a file-backed source request.
    /// </summary>
    /// <param name="path">The file to mount.</param>
    /// <param name="options">Optional per-mount options.</param>
    /// <param name="progress">An optional progress sink.</param>
    /// <param name="cancellationToken">The cancellation token for the operation.</param>
    /// <returns>The mounted source.</returns>
    public Task<IAssetSource> MountFileAsync(string path, IReadOnlyDictionary<string, object?>? options, IProgress<string>? progress, CancellationToken cancellationToken) =>
        MountAsync(AssetSourceRequest.ForFile(path, options), progress, cancellationToken);

    /// <summary>
    /// Mounts a directory-backed source request.
    /// </summary>
    /// <param name="path">The directory to mount.</param>
    /// <returns>The mounted source.</returns>
    public Task<IAssetSource> MountDirectoryAsync(string path) =>
        MountDirectoryAsync(path, null, null, CancellationToken.None);

    /// <summary>
    /// Mounts a directory-backed source request.
    /// </summary>
    /// <param name="path">The directory to mount.</param>
    /// <param name="options">Optional per-mount options.</param>
    /// <returns>The mounted source.</returns>
    public Task<IAssetSource> MountDirectoryAsync(string path, IReadOnlyDictionary<string, object?> options) =>
        MountDirectoryAsync(path, options, null, CancellationToken.None);

    /// <summary>
    /// Mounts a directory-backed source request.
    /// </summary>
    /// <param name="path">The directory to mount.</param>
    /// <param name="progress">An optional progress sink.</param>
    /// <returns>The mounted source.</returns>
    public Task<IAssetSource> MountDirectoryAsync(string path, IProgress<string> progress) =>
        MountDirectoryAsync(path, null, progress, CancellationToken.None);

    /// <summary>
    /// Mounts a directory-backed source request.
    /// </summary>
    /// <param name="path">The directory to mount.</param>
    /// <param name="options">Optional per-mount options.</param>
    /// <param name="progress">An optional progress sink.</param>
    /// <param name="cancellationToken">The cancellation token for the operation.</param>
    /// <returns>The mounted source.</returns>
    public Task<IAssetSource> MountDirectoryAsync(string path, IReadOnlyDictionary<string, object?>? options, IProgress<string>? progress, CancellationToken cancellationToken) =>
        MountAsync(AssetSourceRequest.ForDirectory(path, options), progress, cancellationToken);

    /// <summary>
    /// Mounts a process-backed source request using a process identifier.
    /// </summary>
    /// <param name="processId">The process identifier to mount.</param>
    /// <returns>The mounted source.</returns>
    public Task<IAssetSource> MountProcessAsync(int processId) =>
        MountProcessAsync(processId, null, null, CancellationToken.None);

    /// <summary>
    /// Mounts a process-backed source request using a process identifier.
    /// </summary>
    /// <param name="processId">The process identifier to mount.</param>
    /// <param name="options">Optional per-mount options.</param>
    /// <returns>The mounted source.</returns>
    public Task<IAssetSource> MountProcessAsync(int processId, IReadOnlyDictionary<string, object?> options) =>
        MountProcessAsync(processId, options, null, CancellationToken.None);

    /// <summary>
    /// Mounts a process-backed source request using a process identifier.
    /// </summary>
    /// <param name="processId">The process identifier to mount.</param>
    /// <param name="progress">An optional progress sink.</param>
    /// <returns>The mounted source.</returns>
    public Task<IAssetSource> MountProcessAsync(int processId, IProgress<string> progress) =>
        MountProcessAsync(processId, null, progress, CancellationToken.None);

    /// <summary>
    /// Mounts a process-backed source request using a process identifier.
    /// </summary>
    /// <param name="processId">The process identifier to mount.</param>
    /// <param name="options">Optional per-mount options.</param>
    /// <param name="progress">An optional progress sink.</param>
    /// <param name="cancellationToken">The cancellation token for the operation.</param>
    /// <returns>The mounted source.</returns>
    public Task<IAssetSource> MountProcessAsync(int processId, IReadOnlyDictionary<string, object?>? options, IProgress<string>? progress, CancellationToken cancellationToken) =>
        MountAsync(AssetSourceRequest.ForProcess(processId, options), progress, cancellationToken);

    /// <summary>
    /// Mounts a process-backed source request using a process name.
    /// </summary>
    /// <param name="processName">The process name to mount.</param>
    /// <returns>The mounted source.</returns>
    public Task<IAssetSource> MountProcessAsync(string processName) =>
        MountProcessAsync(processName, null, null, CancellationToken.None);

    /// <summary>
    /// Mounts a process-backed source request using a process name.
    /// </summary>
    /// <param name="processName">The process name to mount.</param>
    /// <param name="options">Optional per-mount options.</param>
    /// <returns>The mounted source.</returns>
    public Task<IAssetSource> MountProcessAsync(string processName, IReadOnlyDictionary<string, object?> options) =>
        MountProcessAsync(processName, options, null, CancellationToken.None);

    /// <summary>
    /// Mounts a process-backed source request using a process name.
    /// </summary>
    /// <param name="processName">The process name to mount.</param>
    /// <param name="progress">An optional progress sink.</param>
    /// <returns>The mounted source.</returns>
    public Task<IAssetSource> MountProcessAsync(string processName, IProgress<string> progress) =>
        MountProcessAsync(processName, null, progress, CancellationToken.None);

    /// <summary>
    /// Mounts a process-backed source request using a process name.
    /// </summary>
    /// <param name="processName">The process name to mount.</param>
    /// <param name="options">Optional per-mount options.</param>
    /// <param name="progress">An optional progress sink.</param>
    /// <param name="cancellationToken">The cancellation token for the operation.</param>
    /// <returns>The mounted source.</returns>
    public Task<IAssetSource> MountProcessAsync(string processName, IReadOnlyDictionary<string, object?>? options, IProgress<string>? progress, CancellationToken cancellationToken) =>
        MountAsync(AssetSourceRequest.ForProcess(processName, options), progress, cancellationToken);

    /// <summary>
    /// Mounts a source request using the first compatible registered reader.
    /// </summary>
    /// <param name="request">The source request to mount.</param>
    /// <returns>The mounted source.</returns>
    public Task<IAssetSource> MountAsync(AssetSourceRequest request) =>
        MountAsync(request, null, CancellationToken.None);

    /// <summary>
    /// Mounts a source request using the first compatible registered reader.
    /// </summary>
    /// <param name="request">The source request to mount.</param>
    /// <param name="progress">An optional progress sink.</param>
    /// <param name="cancellationToken">The cancellation token for the operation.</param>
    /// <returns>The mounted source.</returns>
    public async Task<IAssetSource> MountAsync(AssetSourceRequest request, IProgress<string>? progress, CancellationToken cancellationToken)
    {
        await _sourceMutationLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await MountSourceAsync(request, progress, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _sourceMutationLock.Release();
        }
    }

    /// <summary>
    /// Unloads a mounted source and removes its assets.
    /// </summary>
    /// <param name="source">The source to unload.</param>
    /// <returns><see langword="true"/> when the source was unloaded; otherwise, <see langword="false"/>.</returns>
    public Task<bool> UnloadAsync(IAssetSource source) => UnloadAsync(source, CancellationToken.None);

    /// <summary>
    /// Unloads a mounted source and removes its assets.
    /// </summary>
    /// <param name="source">The source to unload.</param>
    /// <param name="cancellationToken">The cancellation token for the operation.</param>
    /// <returns><see langword="true"/> when the source was unloaded; otherwise, <see langword="false"/>.</returns>
    public async Task<bool> UnloadAsync(IAssetSource source, CancellationToken cancellationToken)
    {
        await _sourceMutationLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await UnloadSourceAsync(source, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _sourceMutationLock.Release();
        }
    }

    /// <summary>
    /// Reads an asset using the first compatible registered handler.
    /// </summary>
    /// <param name="asset">The asset to read.</param>
    /// <returns>The handler-produced read result.</returns>
    public Task<AssetReadResult> ReadAsync(Asset asset) =>
        ReadAsync(asset, parentContext: null, configuration: new GameExtractionConfiguration(), userData: null, CancellationToken.None);

    /// <summary>
    /// Reads an asset using the first compatible registered handler.
    /// </summary>
    /// <param name="asset">The asset to read.</param>
    /// <param name="cancellationToken">The cancellation token for the operation.</param>
    /// <returns>The handler-produced read result.</returns>
    public Task<AssetReadResult> ReadAsync(Asset asset, CancellationToken cancellationToken) =>
        ReadAsync(asset, parentContext: null, configuration: new GameExtractionConfiguration(), userData: null, cancellationToken);

    /// <summary>
    /// Reads an asset using the first compatible registered handler and the supplied shared configuration.
    /// </summary>
    /// <param name="asset">The asset to read.</param>
    /// <param name="configuration">The settings and operation options made available to the handler.</param>
    /// <param name="cancellationToken">The cancellation token for the operation.</param>
    /// <returns>The handler-produced read result.</returns>
    public Task<AssetReadResult> ReadAsync(Asset asset, GameExtractionConfiguration configuration, CancellationToken cancellationToken) =>
        ReadAsync(asset, parentContext: null, configuration, userData: null, cancellationToken);

    /// <summary>
    /// Reads an asset using the first compatible registered handler, carrying optional user-defined data through the read context.
    /// </summary>
    /// <param name="asset">The asset to read.</param>
    /// <param name="userData">Optional user-defined data attached to the read operation.</param>
    /// <param name="cancellationToken">The cancellation token for the operation.</param>
    /// <returns>The handler-produced read result.</returns>
    public Task<AssetReadResult> ReadAsync(Asset asset, object? userData, CancellationToken cancellationToken) =>
        ReadAsync(asset, parentContext: null, configuration: new GameExtractionConfiguration(), userData, cancellationToken);

    /// <summary>
    /// Reads an asset using the first compatible registered handler, recording the result as a reference on the supplied parent context.
    /// </summary>
    /// <param name="asset">The asset to read.</param>
    /// <param name="parentContext">
    /// The parent read context to which the result should be appended as a reference, or <see langword="null"/>
    /// when no tracking is required. When a handler calls <see cref="AssetReadContext.ReadAsync(Asset, CancellationToken)"/>
    /// on its own context, the manager uses that context as the parent and the result lands in
    /// <see cref="AssetReadContext.References"/>.
    /// </param>
    /// <param name="cancellationToken">The cancellation token for the operation.</param>
    /// <returns>The handler-produced read result.</returns>
    public Task<AssetReadResult> ReadAsync(Asset asset, AssetReadContext? parentContext, CancellationToken cancellationToken) =>
        ReadAsync(asset, parentContext, configuration: parentContext?.Configuration ?? new GameExtractionConfiguration(), userData: null, cancellationToken);

    /// <summary>
    /// Reads an asset and records it as a reference on the supplied parent context using the supplied configuration.
    /// </summary>
    /// <param name="asset">The asset to read.</param>
    /// <param name="parentContext">The parent context that receives the result as a reference.</param>
    /// <param name="configuration">The settings and operation options made available to the handler.</param>
    /// <param name="cancellationToken">The cancellation token for the operation.</param>
    /// <returns>The handler-produced read result.</returns>
    public Task<AssetReadResult> ReadAsync(Asset asset, AssetReadContext? parentContext, GameExtractionConfiguration configuration, CancellationToken cancellationToken) =>
        ReadAsync(asset, parentContext, configuration, userData: null, cancellationToken);

    /// <summary>
    /// Reads an asset using the first compatible registered handler, recording the result as a reference on the supplied parent context.
    /// </summary>
    /// <param name="asset">The asset to read.</param>
    /// <param name="parentContext">
    /// The parent read context to which the result should be appended as a reference, or <see langword="null"/>
    /// when no tracking is required. When a handler calls <see cref="AssetReadContext.ReadAsync(Asset, CancellationToken)"/>
    /// on its own context, the manager uses that context as the parent and the result lands in
    /// <see cref="AssetReadContext.References"/> and, after the handler returns, in
    /// <see cref="AssetReadResult.References"/>.
    /// </param>
    /// <param name="userData">Optional user-defined data attached to the read operation.</param>
    /// <param name="cancellationToken">The cancellation token for the operation.</param>
    /// <returns>The handler-produced read result.</returns>
    public Task<AssetReadResult> ReadAsync(Asset asset, AssetReadContext? parentContext, object? userData, CancellationToken cancellationToken) =>
        ReadAsync(asset, parentContext, configuration: parentContext?.Configuration ?? new GameExtractionConfiguration(), userData, cancellationToken);

    /// <summary>
    /// Reads an asset with shared configuration and optional user data.
    /// </summary>
    /// <param name="asset">The asset to read.</param>
    /// <param name="parentContext">The parent context that receives the result as a reference.</param>
    /// <param name="configuration">The settings and operation options made available to the handler.</param>
    /// <param name="userData">Optional user-defined data attached to the operation.</param>
    /// <param name="cancellationToken">The cancellation token for the operation.</param>
    /// <returns>The handler-produced read result.</returns>
    public Task<AssetReadResult> ReadAsync(Asset asset, AssetReadContext? parentContext, GameExtractionConfiguration configuration, object? userData, CancellationToken cancellationToken) => ReadAsync(asset, parentContext, configuration, userData, AssetReadPurpose.General, cancellationToken);

    public Task<AssetReadResult> ReadAsync(Asset asset, AssetReadPurpose purpose) => ReadAsync(asset, purpose, CancellationToken.None);

    public Task<AssetReadResult> ReadAsync(Asset asset, AssetReadPurpose purpose, CancellationToken cancellationToken) => ReadAsync(asset, null, new GameExtractionConfiguration(), null, purpose, cancellationToken);

    public Task<AssetReadResult> ReadAsync(Asset asset, GameExtractionConfiguration configuration, AssetReadPurpose purpose, CancellationToken cancellationToken) => ReadAsync(asset, null, configuration, null, purpose, cancellationToken);

    public async Task<AssetReadResult> ReadAsync(Asset asset, AssetReadContext? parentContext, GameExtractionConfiguration configuration, object? userData, AssetReadPurpose purpose, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(asset);
        ArgumentNullException.ThrowIfNull(configuration);
        cancellationToken.ThrowIfCancellationRequested();

        IAssetSource source = GetRequiredSource(asset);
        IAssetHandler handler = GetRequiredHandler(asset, parentContext?.Configuration ?? configuration);
        AssetSourceRequest sourceRequest = GetRequiredSourceRequest(source);
        AssetReadStarting?.Invoke(this, new AssetReadEventArgs(asset, source));

        Logger.LogDebug("Reading asset {Asset} from source {Source}", asset.Name, source.Name);
        Stopwatch stopwatch = Stopwatch.StartNew();

        try
        {
            AssetReadContext context = new(this, source, sourceRequest, parentContext?.Configuration ?? configuration, userData, parentContext?.Purpose ?? purpose, cancellationToken);
            AssetReadResult result = await handler.ReadAsync(asset, context, cancellationToken).ConfigureAwait(false);

            foreach (AssetReadResult reference in context.References)
            {
                result.AddReference(reference);
            }

            parentContext?.AddReference(result);

            AssetReadCompleted?.Invoke(this, new AssetReadCompletedEventArgs(asset, source, result));

            Logger.LogInformation("Read asset {Asset} with {Handler} in {ElapsedMilliseconds} ms", asset.Name, handler.GetType().Name, stopwatch.Elapsed.TotalMilliseconds);
            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Failed to read asset {Asset} from source {Source}", asset.Name, source.Name);
            OperationFailed?.Invoke(this, new AssetOperationFailedEventArgs(AssetOperationKind.Read, ex, source, asset, null));
            throw;
        }
    }

    /// <summary>
    /// Exports a single asset.
    /// </summary>
    /// <param name="asset">The asset to export.</param>
    /// <param name="configuration">The shared configuration to apply.</param>
    /// <returns>A task that completes when the export finishes.</returns>
    public Task ExportAsync(Asset asset, GameExtractionConfiguration configuration) =>
        ExportAsync(asset, configuration, null, CancellationToken.None);

    /// <summary>
    /// Exports a single asset.
    /// </summary>
    /// <param name="asset">The asset to export.</param>
    /// <param name="configuration">The shared configuration to apply.</param>
    /// <param name="progress">An optional progress sink.</param>
    public Task ExportAsync(Asset asset, GameExtractionConfiguration configuration, IProgress<string> progress) =>
        ExportAsync(asset, configuration, progress, CancellationToken.None);

    /// <summary>
    /// Exports a single asset.
    /// </summary>
    /// <param name="asset">The asset to export.</param>
    /// <param name="configuration">The shared configuration to apply.</param>
    /// <param name="cancellationToken">The cancellation token for the operation.</param>
    public Task ExportAsync(Asset asset, GameExtractionConfiguration configuration, CancellationToken cancellationToken) =>
        ExportAsync(asset, configuration, null, cancellationToken);

    /// <summary>
    /// Exports a single asset.
    /// </summary>
    /// <param name="asset">The asset to export.</param>
    /// <param name="configuration">The shared configuration to apply.</param>
    /// <param name="progress">An optional progress sink.</param>
    /// <param name="cancellationToken">The cancellation token for the operation.</param>
    public Task ExportAsync(Asset asset, GameExtractionConfiguration configuration, IProgress<string>? progress, CancellationToken cancellationToken) =>
        ExportAsync(asset, string.Empty, configuration, progress, cancellationToken);

    /// <summary>
    /// Exports a single asset using a pre-computed read result, bypassing the manager's read step.
    /// </summary>
    /// <param name="asset">The asset to export.</param>
    /// <param name="result">A read result whose <see cref="AssetReadResult.Asset"/> matches <paramref name="asset"/>.</param>
    /// <param name="configuration">The shared configuration to apply.</param>
    public Task ExportAsync(Asset asset, AssetReadResult result, GameExtractionConfiguration configuration) =>
        ExportAsync(asset, result, configuration, null, CancellationToken.None);

    /// <summary>
    /// Exports a single asset using a pre-computed read result, bypassing the manager's read step.
    /// </summary>
    /// <param name="asset">The asset to export.</param>
    /// <param name="result">A read result whose <see cref="AssetReadResult.Asset"/> matches <paramref name="asset"/>.</param>
    /// <param name="configuration">The shared configuration to apply.</param>
    /// <param name="progress">An optional progress sink.</param>
    public Task ExportAsync(Asset asset, AssetReadResult result, GameExtractionConfiguration configuration, IProgress<string> progress) =>
        ExportAsync(asset, result, configuration, progress, CancellationToken.None);

    /// <summary>
    /// Exports a single asset using a pre-computed read result, bypassing the manager's read step.
    /// </summary>
    /// <param name="asset">The asset to export.</param>
    /// <param name="result">A read result whose <see cref="AssetReadResult.Asset"/> matches <paramref name="asset"/>.</param>
    /// <param name="configuration">The shared configuration to apply.</param>
    /// <param name="cancellationToken">The cancellation token for the operation.</param>
    public Task ExportAsync(Asset asset, AssetReadResult result, GameExtractionConfiguration configuration, CancellationToken cancellationToken) =>
        ExportAsync(asset, result, configuration, null, cancellationToken);

    /// <summary>
    /// Exports a single asset using a pre-computed read result, bypassing the manager's read step.
    /// </summary>
    /// <param name="asset">The asset to export.</param>
    /// <param name="result">A read result whose <see cref="AssetReadResult.Asset"/> matches <paramref name="asset"/>.</param>
    /// <param name="configuration">The shared configuration to apply.</param>
    /// <param name="progress">An optional progress sink.</param>
    /// <param name="cancellationToken">The cancellation token for the operation.</param>
    public async Task ExportAsync(Asset asset, AssetReadResult result, GameExtractionConfiguration configuration, IProgress<string>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(asset);
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(configuration);

        if (!ReferenceEquals(result.Asset, asset))
        {
            throw new ArgumentException($"The supplied result belongs to '{result.Asset.Name}' but the asset being exported is '{asset.Name}'.", nameof(result));
        }

        await ExportAsync(asset, result, string.Empty, configuration, progress, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Exports an asset identified by its read result, bypassing the manager's read step.
    /// </summary>
    /// <param name="result">The read result to export. The asset is taken from <see cref="AssetReadResult.Asset"/>.</param>
    /// <param name="configuration">The shared configuration to apply.</param>
    public Task ExportAsync(AssetReadResult result, GameExtractionConfiguration configuration) =>
        ExportAsync(result, string.Empty, configuration, null, CancellationToken.None);

    /// <summary>
    /// Exports an asset identified by its read result, bypassing the manager's read step.
    /// </summary>
    /// <param name="result">The read result to export. The asset is taken from <see cref="AssetReadResult.Asset"/>.</param>
    /// <param name="configuration">The shared configuration to apply.</param>
    /// <param name="progress">An optional progress sink.</param>
    public Task ExportAsync(AssetReadResult result, GameExtractionConfiguration configuration, IProgress<string> progress) =>
        ExportAsync(result, string.Empty, configuration, progress, CancellationToken.None);

    /// <summary>
    /// Exports an asset identified by its read result, bypassing the manager's read step.
    /// </summary>
    /// <param name="result">The read result to export. The asset is taken from <see cref="AssetReadResult.Asset"/>.</param>
    /// <param name="configuration">The shared configuration to apply.</param>
    /// <param name="cancellationToken">The cancellation token for the operation.</param>
    public Task ExportAsync(AssetReadResult result, GameExtractionConfiguration configuration, CancellationToken cancellationToken) =>
        ExportAsync(result, string.Empty, configuration, null, cancellationToken);

    /// <summary>
    /// Exports an asset identified by its read result, bypassing the manager's read step.
    /// </summary>
    /// <param name="result">The read result to export. The asset is taken from <see cref="AssetReadResult.Asset"/>.</param>
    /// <param name="configuration">The shared configuration to apply.</param>
    /// <param name="progress">An optional progress sink.</param>
    /// <param name="cancellationToken">The cancellation token for the operation.</param>
    public Task ExportAsync(AssetReadResult result, GameExtractionConfiguration configuration, IProgress<string>? progress, CancellationToken cancellationToken) =>
        ExportAsync(result, string.Empty, configuration, progress, cancellationToken);

    /// <summary>
    /// Exports an asset identified by its read result into a relative output directory, bypassing the manager's read step.
    /// </summary>
    /// <param name="result">The read result to export. The asset is taken from <see cref="AssetReadResult.Asset"/>.</param>
    /// <param name="relativeOutputDirectory">The relative output directory rooted at the configuration's output directory.</param>
    /// <param name="configuration">The shared configuration to apply.</param>
    /// <param name="progress">An optional progress sink.</param>
    /// <param name="cancellationToken">The cancellation token for the operation.</param>
    public Task ExportAsync(AssetReadResult result, string relativeOutputDirectory, GameExtractionConfiguration configuration, IProgress<string>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(result);
        return ExportAsync(result.Asset, result, relativeOutputDirectory, configuration, progress, cancellationToken);
    }

    /// <summary>
    /// Exports a collection of assets.
    /// </summary>
    /// <param name="assets">The assets to export.</param>
    /// <param name="configuration">The shared configuration to apply.</param>
    public Task ExportAsync(IEnumerable<Asset> assets, GameExtractionConfiguration configuration) =>
        ExportAsync(assets, configuration, null, CancellationToken.None);

    /// <summary>
    /// Exports a collection of assets.
    /// </summary>
    /// <param name="assets">The assets to export.</param>
    /// <param name="configuration">The shared configuration to apply.</param>
    /// <param name="progress">An optional progress sink.</param>
    public Task ExportAsync(IEnumerable<Asset> assets, GameExtractionConfiguration configuration, IProgress<string> progress) =>
        ExportAsync(assets, configuration, progress, CancellationToken.None);

    /// <summary>
    /// Exports a collection of assets.
    /// </summary>
    /// <param name="assets">The assets to export.</param>
    /// <param name="configuration">The shared configuration to apply.</param>
    /// <param name="cancellationToken">The cancellation token for the operation.</param>
    public Task ExportAsync(IEnumerable<Asset> assets, GameExtractionConfiguration configuration, CancellationToken cancellationToken) =>
        ExportAsync(assets, configuration, null, cancellationToken);

    /// <summary>
    /// Exports a collection of assets.
    /// </summary>
    /// <param name="assets">The assets to export.</param>
    /// <param name="configuration">The shared configuration to apply.</param>
    /// <param name="progress">An optional progress sink.</param>
    /// <param name="cancellationToken">The cancellation token for the operation.</param>
    public async Task ExportAsync(IEnumerable<Asset> assets, GameExtractionConfiguration configuration, IProgress<string>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(assets);
        ArgumentNullException.ThrowIfNull(configuration);

        Asset[] assetArray = [.. assets];
        string outputDirectory = Path.GetFullPath(configuration.GetOption("OutputDirectory", GameExtractionSettings.GetDefaultOutputDirectory()));
        Stopwatch stopwatch = Stopwatch.StartNew();
        int failedCount = 0;

        Logger.LogInformation("Exporting {AssetCount} assets to {OutputDirectory}", assetArray.Length, outputDirectory);

        foreach (Asset asset in assetArray)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await ExportAsync(asset, string.Empty, configuration, progress, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                failedCount++;
                AssetExportFailed?.Invoke(this, new AssetExportFailedEventArgs(asset, exception));
            }
        }

        Logger.LogInformation("Exported {ExportedCount} of {AssetCount} assets ({FailedCount} failed) to {OutputDirectory} in {ElapsedMilliseconds} ms", assetArray.Length - failedCount, assetArray.Length, failedCount, outputDirectory, stopwatch.Elapsed.TotalMilliseconds);
    }

    /// <summary>
    /// Per-asset export pipeline called by every public <see cref="ExportAsync(Asset, GameExtractionConfiguration)"/>
    /// overload and by <see cref="AssetExportContext"/> for recursive exports. Reads the asset via the handler.
    /// </summary>
    /// <param name="asset">The asset to export.</param>
    /// <param name="relativeOutputDirectory">The relative output directory rooted at the configuration's output directory.</param>
    /// <param name="configuration">The shared configuration to apply.</param>
    /// <param name="progress">An optional progress sink.</param>
    /// <param name="cancellationToken">The cancellation token for the operation.</param>
    public Task ExportAsync(Asset asset, string relativeOutputDirectory, GameExtractionConfiguration configuration, IProgress<string>? progress, CancellationToken cancellationToken) =>
        ExportAsync(asset, relativeOutputDirectory, configuration, progress, cancellationToken, null);

    /// <summary>
    /// Per-asset export pipeline called by every public <see cref="ExportAsync(Asset, GameExtractionConfiguration)"/>
    /// overload and by <see cref="AssetExportContext"/> for recursive exports. Reads the asset via the handler.
    /// </summary>
    /// <param name="asset">The asset to export.</param>
    /// <param name="relativeOutputDirectory">The relative output directory rooted at the configuration's output directory.</param>
    /// <param name="configuration">The shared configuration to apply.</param>
    /// <param name="progress">An optional progress sink.</param>
    /// <param name="cancellationToken">The cancellation token for the operation.</param>
    /// <param name="userData">Optional user-defined data attached to the export operation.</param>
    public Task ExportAsync(Asset asset, string relativeOutputDirectory, GameExtractionConfiguration configuration, IProgress<string>? progress, CancellationToken cancellationToken, object? userData) =>
        ExportAssetAsync(asset, null, relativeOutputDirectory, configuration, progress, cancellationToken, userData);

    private async Task ExportAssetAsync(Asset asset, AssetReadResult? result, string relativeOutputDirectory, GameExtractionConfiguration configuration, IProgress<string>? progress, CancellationToken cancellationToken, object? userData)
    {
        ArgumentNullException.ThrowIfNull(asset);
        ArgumentNullException.ThrowIfNull(configuration);

        cancellationToken.ThrowIfCancellationRequested();

        IAssetSource source = GetRequiredSource(asset);
        string normalizedDir = NormalizeRelativeOutputDirectory(string.IsNullOrWhiteSpace(relativeOutputDirectory) && OutputDirectoryResolver is { } resolver ? resolver(asset, source) : relativeOutputDirectory);
        IAssetHandler handler = GetRequiredHandler(asset, configuration);
        AssetSourceRequest sourceRequest = GetRequiredSourceRequest(source);
        AssetExportContext exportContext = new(this, source, sourceRequest, configuration, normalizedDir, progress, cancellationToken, userData);

        AssetExportStarting?.Invoke(this, new AssetExportEventArgs(asset, source, configuration, normalizedDir));

        bool shouldExport = await handler.ShouldExportAsync(asset, exportContext, cancellationToken).ConfigureAwait(false);

        if (!shouldExport)
        {
            Logger.LogInformation("Skipped asset {Asset}", asset.Name);
            progress?.Report(string.IsNullOrWhiteSpace(normalizedDir) ? $"Skipped {asset.Name}" : $"Skipped {asset.Name} -> {normalizedDir}");
            AssetExportCompleted?.Invoke(this, new AssetExportCompletedEventArgs(asset, source, configuration, normalizedDir, skipped: true));
            return;
        }

        AssetReadResult exportResult = result ?? await ReadAsync(asset, parentContext: null, configuration, userData, AssetReadPurpose.Export, cancellationToken).ConfigureAwait(false);

        Logger.LogDebug("Exporting asset {Asset} to {OutputDirectory}", asset.Name, normalizedDir);
        Stopwatch stopwatch = Stopwatch.StartNew();
        progress?.Report(string.IsNullOrWhiteSpace(normalizedDir) ? $"Exporting {asset.Name}" : $"Exporting {asset.Name} -> {normalizedDir}");

        try
        {
            await handler.ExportAsync(exportResult, exportContext, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Failed to export asset {Asset}", asset.Name);
            OperationFailed?.Invoke(this, new AssetOperationFailedEventArgs(AssetOperationKind.Export, ex, source, asset, normalizedDir));
            throw;
        }

        AssetExportCompleted?.Invoke(this, new AssetExportCompletedEventArgs(asset, source, configuration, normalizedDir, skipped: false));

        Logger.LogInformation("Exported asset {Asset} with {Handler} in {ElapsedMilliseconds} ms", asset.Name, handler.GetType().Name, stopwatch.Elapsed.TotalMilliseconds);
    }

    /// <summary>
    /// Exports a single asset using a pre-read result, skipping the read step.
    /// </summary>
    /// <param name="asset">The asset to export.</param>
    /// <param name="result">The already-read result to export.</param>
    /// <param name="relativeOutputDirectory">The relative output directory rooted at the configuration's output directory.</param>
    /// <param name="configuration">The shared configuration to apply.</param>
    /// <param name="progress">An optional progress sink.</param>
    /// <param name="cancellationToken">The cancellation token for the operation.</param>
    public Task ExportAsync(Asset asset, AssetReadResult result, string relativeOutputDirectory, GameExtractionConfiguration configuration, IProgress<string>? progress, CancellationToken cancellationToken) =>
        ExportAsync(asset, result, relativeOutputDirectory, configuration, progress, cancellationToken, null);

    /// <summary>
    /// Exports a single asset using a pre-read result, skipping the read step.
    /// </summary>
    /// <param name="asset">The asset to export.</param>
    /// <param name="result">The already-read result to export.</param>
    /// <param name="relativeOutputDirectory">The relative output directory rooted at the configuration's output directory.</param>
    /// <param name="configuration">The shared configuration to apply.</param>
    /// <param name="progress">An optional progress sink.</param>
    /// <param name="cancellationToken">The cancellation token for the operation.</param>
    /// <param name="userData">Optional user-defined data attached to the export operation.</param>
    public Task ExportAsync(Asset asset, AssetReadResult result, string relativeOutputDirectory, GameExtractionConfiguration configuration, IProgress<string>? progress, CancellationToken cancellationToken, object? userData)
    {
        ArgumentNullException.ThrowIfNull(asset);
        ArgumentNullException.ThrowIfNull(result);
        return ExportAssetAsync(asset, result, relativeOutputDirectory, configuration, progress, cancellationToken, userData);
    }

    internal static string NormalizeVirtualPath(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string[] parts = SplitAndValidateRelativePath(path, nameof(path), "Asset paths");

        if (parts.Length == 0)
        {
            throw new ArgumentException("The supplied path does not contain any valid segments.", nameof(path));
        }

        return Path.Combine(parts);
    }

    internal static string NormalizeRelativeOutputDirectory(string? relativeOutputDirectory)
    {
        if (string.IsNullOrWhiteSpace(relativeOutputDirectory))
        {
            return string.Empty;
        }

        string[] parts = SplitAndValidateRelativePath(relativeOutputDirectory, nameof(relativeOutputDirectory), "Output directories");

        return parts.Length == 0 ? string.Empty : Path.Combine(parts);
    }

    private static string[] SplitAndValidateRelativePath(string path, string argumentName, string pathKind)
    {
        if (Path.IsPathRooted(path))
            throw new ArgumentException($"{pathKind} must be relative.", argumentName);

        string[] parts = path.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Any(part => part is "." or ".."))
            throw new ArgumentException($"{pathKind} cannot contain dot segments.", argumentName);

        return parts;
    }

    internal static string CombineRelativePaths(string first, string second)
    {
        string normalizedFirst = NormalizeRelativeOutputDirectory(first);
        string normalizedSecond = NormalizeRelativeOutputDirectory(second);

        if (string.IsNullOrWhiteSpace(normalizedFirst))
        {
            return normalizedSecond;
        }

        if (string.IsNullOrWhiteSpace(normalizedSecond))
        {
            return normalizedFirst;
        }

        return Path.Combine(normalizedFirst, normalizedSecond);
    }

    /// <summary>
    /// Returns the mounted source that owns the supplied asset, or throws when it is not available.
    /// </summary>
    /// <param name="asset">The asset whose source to retrieve.</param>
    /// <returns>The mounted source that owns <paramref name="asset"/>.</returns>
    /// <exception cref="InvalidOperationException">Thrown when the asset has no attached source or the source is not mounted.</exception>
    public IAssetSource GetRequiredSource(Asset asset)
    {
        IAssetSource source = asset.Owner ?? throw new InvalidOperationException($"The asset '{asset.Name}' is not attached to a mounted source.");

        lock (_sourceLock)
        {
            if (_sources.Contains(source))
                return source;
        }

        throw new InvalidOperationException($"The source for asset '{asset.Name}' is not mounted.");
    }

    /// <summary>
    /// Returns the first registered handler that can process the supplied asset with the provided configuration, or throws when none is available.
    /// </summary>
    /// <param name="asset">The asset to process.</param>
    /// <param name="configuration">The shared settings and options to consider.</param>
    /// <returns>The matching handler.</returns>
    /// <exception cref="NotSupportedException">Thrown when no registered handler can process the asset.</exception>
    public IAssetHandler GetRequiredHandler(Asset asset, GameExtractionConfiguration configuration) =>
        FindHandler(asset, configuration) ?? throw new NotSupportedException($"No registered asset handler can process '{asset.Name}'.");

    /// <summary>
    /// Returns the request that was used to mount the supplied source, or throws when none is associated.
    /// </summary>
    /// <param name="source">The mounted source.</param>
    /// <returns>The source request associated with <paramref name="source"/>.</returns>
    /// <exception cref="InvalidOperationException">Thrown when the source has no associated request.</exception>
    public AssetSourceRequest GetRequiredSourceRequest(IAssetSource source)
    {
        lock (_sourceLock)
        {
            if (_sourceRequests.TryGetValue(source, out AssetSourceRequest? request))
                return request;
        }

        throw new InvalidOperationException($"No request is associated with the source '{source.Name}'.");
    }

    private static void ValidateAssets(IReadOnlyList<Asset> assets)
    {
        Dictionary<string, HashSet<string>> seenPathsByType = new(StringComparer.OrdinalIgnoreCase);

        foreach (Asset asset in assets)
        {
            if (!seenPathsByType.TryGetValue(asset.Type, out HashSet<string>? seenPaths))
            {
                seenPaths = new(StringComparer.OrdinalIgnoreCase);
                seenPathsByType[asset.Type] = seenPaths;
            }

            if (!seenPaths.Add(NormalizeVirtualPath(asset.Name)))
            {
                throw new InvalidOperationException($"An asset of type '{asset.Type}' with the path '{asset.Name}' has already been registered for this source.");
            }
        }
    }

    private void RegisterSource(IAssetSource source, AssetSourceRequest request)
    {
        lock (_sourceLock)
        {
            _sources.Add(source);
            _sourceRequests[source] = request;

            foreach (Asset asset in source.Assets)
            {
                asset.AttachSource(source);
                _assets.Add(asset);

            }
        }
    }

    private void UnregisterSource(IAssetSource source)
    {
        lock (_sourceLock)
        {
            _sourceRequests.Remove(source);
            _sources.Remove(source);

            int writeIndex = 0;
            for (int readIndex = 0; readIndex < _assets.Count; readIndex++)
            {
                Asset asset = _assets[readIndex];
                if (ReferenceEquals(asset.Owner, source))
                    asset.DetachSource();
                else
                    _assets[writeIndex++] = asset;
            }

            _assets.RemoveRange(writeIndex, _assets.Count - writeIndex);
        }
    }

    private static byte[] ReadHeader(AssetSourceRequest request)
    {
        if (request.Kind != AssetSourceKind.File || string.IsNullOrWhiteSpace(request.Location))
        {
            return [];
        }

        try
        {
            using FileStream stream = File.OpenRead(request.Location);
            int length = (int)Math.Min(stream.Length, DefaultHeaderLength);
            if (length <= 0)
            {
                return [];
            }

            byte[] buffer = GC.AllocateUninitializedArray<byte>(length);
            int read = stream.Read(buffer, 0, length);
            return read <= 0 ? [] : read == length ? buffer : buffer[..read];
        }
        catch (IOException)
        {
            return [];
        }
        catch (UnauthorizedAccessException)
        {
            return [];
        }
        catch (NotSupportedException)
        {
            return [];
        }
    }

    private async Task<IAssetSource> MountSourceAsync(AssetSourceRequest request, IProgress<string>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        Logger.LogDebug("Mounting source {Kind} {Location}", request.Kind, request.Location);

        IAssetSourceReader reader = FindSourceReader(request) ?? throw new NotSupportedException($"No registered source reader can open {request.Description}.");

        IAssetSource source;
        Stopwatch stopwatch = Stopwatch.StartNew();
        try
        {
            source = await reader.OpenAsync(request, this, progress, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException exception) when (cancellationToken.IsCancellationRequested)
        {
            SourceMountFailed?.Invoke(this, new AssetOperationFailedEventArgs(AssetOperationKind.Mount, exception));
            throw;
        }
        catch (Exception exception)
        {
            Logger.LogError(exception, "Failed to mount source {Kind} {Location}", request.Kind, request.Location);

            AssetOperationFailedEventArgs args = new(AssetOperationKind.Mount, exception);
            OperationFailed?.Invoke(this, args);
            SourceMountFailed?.Invoke(this, args);
            throw;
        }

        bool sourceRegistrationAttempted = false;
        try
        {
            ValidateAssets(source.Assets);
            sourceRegistrationAttempted = true;
            RegisterSource(source, request);

            GameExtractionConfiguration configuration = new();
            foreach (Asset asset in source.Assets)
            {
                asset.Handler ??= FindHandler(asset, configuration);

                if (asset.Handler?.GetMetadata(asset) is not { } metadata)
                {
                    continue;
                }

                var merged = new Dictionary<string, object?>(asset.Metadata, StringComparer.OrdinalIgnoreCase);

                foreach (var pair in metadata)
                {
                    merged[pair.Key] = pair.Value;
                }

                asset.Metadata		= merged;
                asset.Information	= string.Join(", ", metadata.Select(pair => $"{pair.Key}: {pair.Value}"));
            }

            SourceMounted?.Invoke(this, new SourceEventArgs(source));

            Logger.LogInformation("Mounted source {Source} with {AssetCount} assets in {ElapsedMilliseconds} ms", source.Name, source.Assets.Count, stopwatch.Elapsed.TotalMilliseconds);
            return source;
        }
        catch (Exception exception)
        {
            Logger.LogError(exception, "Failed to register mounted source {Source}", source.Name);

            if (sourceRegistrationAttempted)
                UnregisterSource(source);

            SourceMountFailed?.Invoke(this, new AssetOperationFailedEventArgs(AssetOperationKind.Mount, exception, source, null, null));
            await source.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private async Task<bool> UnloadSourceAsync(IAssetSource source, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        cancellationToken.ThrowIfCancellationRequested();

        lock (_sourceLock)
        {
            if (!_sources.Contains(source))
                return false;
        }

        Logger.LogDebug("Unloading source {Source}", source.Name);
        SourceUnloading?.Invoke(this, new SourceEventArgs(source));

        try
        {
            await source.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            Logger.LogError(exception, "Failed to unload source {Source}", source.Name);
            OperationFailed?.Invoke(this, new AssetOperationFailedEventArgs(AssetOperationKind.Unload, exception, source, null, null));
            throw;
        }

        UnregisterSource(source);
        SourceUnloaded?.Invoke(this, new SourceEventArgs(source));

        Logger.LogInformation("Unloaded source {Source}", source.Name);
        return true;
    }
}
