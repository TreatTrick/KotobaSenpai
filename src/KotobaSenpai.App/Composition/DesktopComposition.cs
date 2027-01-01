using System.Windows;
using KotobaSenpai.App.Localization;
using KotobaSenpai.App.Startup;
using KotobaSenpai.App.ViewModels;
using KotobaSenpai.Core.Assets;
using KotobaSenpai.Core.Localization;
using KotobaSenpai.Core.Logging;
using KotobaSenpai.Core.Ocr;
using KotobaSenpai.Core.TargetWindow;
using KotobaSenpai.Core.Tokenization;
using KotobaSenpai.Platform.Windows.Capture;
using KotobaSenpai.Platform.Windows.Llm;
using KotobaSenpai.Platform.Windows.Logging;
using KotobaSenpai.Presentation.Wpf.Overlay;
using Microsoft.Extensions.DependencyInjection;

namespace KotobaSenpai.App.Composition;

/// <summary>The only container boundary: owns application resources and the main window scope.</summary>
internal sealed class DesktopComposition : IDisposable
{
    private readonly ServiceProvider _provider;
    private readonly IServiceScope _windowScope;
    private readonly ResourceDictionary _resources;
    private readonly LocalizationHost _localization;
    private readonly ShutdownTracker _shutdown;
    private DesktopSession? _session;
    private int _disposed;

    private DesktopComposition(
        ServiceProvider provider,
        IServiceScope windowScope,
        ResourceDictionary resources,
        LocalizationHost localization,
        ILogger logger,
        ShutdownTracker shutdown)
    {
        _provider = provider;
        _windowScope = windowScope;
        _resources = resources;
        _localization = localization;
        Logger = logger;
        _shutdown = shutdown;
    }

    public ILogger Logger { get; }
    public IStringLocalizer Localizer => _localization.Localizer;

    public static IDisposable? TryAcquireProcessLock(string[] args)
    {
        var waitForLock = args.Any(arg =>
            string.Equals(arg, WindowsAppElevationService.WaitForLockArgument, StringComparison.OrdinalIgnoreCase));
        return ConfigurationProcessLock.TryAcquire(
            timeout: waitForLock ? TimeSpan.FromSeconds(8) : TimeSpan.Zero);
    }

    public static DesktopComposition Create(ResourceDictionary resources)
    {
        var shutdown = new ShutdownTracker();
        var services = new ServiceCollection();
        ConfigureServices(services, (sp, ct) => shutdown.RunTrackedAsync(
            token => CreateRecognitionRuntimeAsync(sp, token), ct));
        var provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateOnBuild = true,
            ValidateScopes = true,
        });
        IServiceScope? scope = null;
        LocalizationHost? localization = null;
        try
        {
            // Language and XAML resources are initialized before constructing any view or page state.
            provider.GetRequiredService<LanguageService>().Initialize();
            localization = provider.GetRequiredService<LocalizationHost>();
            resources[LocalizationHost.ResourceKey] = localization;
            provider.GetRequiredService<LogRetentionPolicy>().Cleanup();
            var logger = provider.GetRequiredService<ILogger>();
            RunStartupAssetMaintenance(provider, logger);
            StartBackgroundCatalogRefresh(provider, shutdown, logger);
            scope = provider.CreateScope();
            return new DesktopComposition(provider, scope, resources, localization, logger, shutdown);
        }
        catch
        {
            shutdown.CancelAndDrain();
            if (ReferenceEquals(resources[LocalizationHost.ResourceKey], localization)) resources.Remove(LocalizationHost.ResourceKey);
            scope?.Dispose();
            provider.Dispose();
            shutdown.Dispose();
            throw;
        }
    }

    public void Start(Application application)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        // The process installs global error handling before shell constructors run.
        _session = _windowScope.ServiceProvider.GetRequiredService<DesktopSession>();
        _session.Start(application);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _shutdown.CancelAndDrain();
        // DesktopSession is scoped to _windowScope; disposing the scope disposes it once.
        _session = null;
        try
        {
            _windowScope.Dispose();
        }
        finally
        {
            try
            {
                if (ReferenceEquals(_resources[LocalizationHost.ResourceKey], _localization))
                    _resources.Remove(LocalizationHost.ResourceKey);
                _provider.Dispose();
            }
            finally
            {
                _shutdown.Dispose();
            }
        }
    }

    internal sealed class ShutdownTracker : IDisposable
    {
        private readonly CancellationTokenSource _cts = new();
        private readonly object _gate = new();
        private readonly List<Task> _activeTasks = [];

        public CancellationToken Token => _cts.Token;

        public async Task<T> RunTrackedAsync<T>(Func<CancellationToken, Task<T>> operation, CancellationToken callerToken)
        {
            if (_cts.IsCancellationRequested)
                throw new OperationCanceledException(_cts.Token);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(callerToken, _cts.Token);
            Task<T> task;
            lock (_gate)
            {
                if (_cts.IsCancellationRequested)
                    throw new OperationCanceledException(_cts.Token);
                task = operation(linked.Token);
                _activeTasks.Add(task);
            }
            try
            {
                return await task.ConfigureAwait(false);
            }
            catch (ObjectDisposedException) when (_cts.IsCancellationRequested)
            {
                throw new OperationCanceledException(_cts.Token);
            }
            finally
            {
                lock (_gate)
                    _activeTasks.Remove(task);
            }
        }

        public void CancelAndDrain()
        {
            _cts.Cancel();
            Task[] pending;
            lock (_gate)
            {
                pending = _activeTasks.ToArray();
                _activeTasks.Clear();
            }
            if (pending.Length == 0) return;
            try
            {
                Task.WaitAll(pending, TimeSpan.FromSeconds(5));
            }
            catch (AggregateException)
            {
                // Expected when cancellation or shutdown tears down background initialization.
            }
        }

        public void Dispose() => _cts.Dispose();
    }

    private static void RunStartupAssetMaintenance(IServiceProvider provider, ILogger logger)
    {
        try
        {
            var removed = provider.GetRequiredService<IAssetPackageStore>().CleanupInactiveVersions();
            if (removed > 0)
                logger.LogInformation("Startup asset GC removed {0} inactive package version folder(s).", removed);
        }
        catch (Exception ex)
        {
            logger.LogWarning("Startup asset GC failed: {0}", ex.Message);
        }

        try
        {
            var migrated = provider.GetRequiredService<IAssetMigrationService>().MigrateLegacyAssets();
            if (migrated.Count > 0)
                logger.LogInformation("Migrated legacy asset package(s): {0}.", string.Join(", ", migrated));
        }
        catch (Exception ex)
        {
            logger.LogWarning("Startup legacy asset migration failed: {0}", ex.Message);
        }
    }

    private static void StartBackgroundCatalogRefresh(IServiceProvider provider, ShutdownTracker shutdown, ILogger logger)
    {
        var packageManager = provider.GetRequiredService<IAssetPackageManager>();
        // Register synchronously inside ShutdownTracker before returning so CancelAndDrain() always sees this task.
        _ = shutdown.RunTrackedAsync<bool>(
            token => Task.Run(async () =>
            {
                try
                {
                    await packageManager.RefreshCatalogAsync(token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // Expected during shutdown teardown.
                }
                catch (Exception ex)
                {
                    logger.LogWarning("Background asset catalog refresh failed: {0}", ex.Message);
                }
                return true;
            }, token),
            CancellationToken.None);
    }

    private static async Task<RecognitionRuntime> CreateRecognitionRuntimeAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        // Capture, tracking, overlay, and recommendation observer bind their dispatcher/WPF surfaces
        // before model loading moves off the UI thread.
        services.GetRequiredService<ITargetWindowTracker>();
        services.GetRequiredService<IWindowFrameCapture>();
        services.GetRequiredService<KotobaSenpai.Core.Overlay.IOverlayRenderer>();
        services.GetRequiredService<KotobaSenpai.Core.Ocr.IOcrOrientationObserver>();
        await Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            services.GetRequiredService<IWindowWordRecognizer>();
            cancellationToken.ThrowIfCancellationRequested();
            services.GetRequiredService<ITokenizer>();
            cancellationToken.ThrowIfCancellationRequested();
            services.GetRequiredService<KotobaSenpai.Core.WordGrouping.INeuralPitchPredictor>();
        }, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        return new RecognitionRuntime(services.GetRequiredService<RecognitionPageViewModel>(), services.GetRequiredService<WpfOverlayRenderer>());
    }

    /// <summary>Registers application-wide resources and window-scoped presentation and recognition state.</summary>
    internal static void ConfigureServices(IServiceCollection services)
        => ConfigureServices(services, CreateRecognitionRuntimeAsync);

    private static void ConfigureServices(
        IServiceCollection services,
        Func<IServiceProvider, CancellationToken, Task<RecognitionRuntime>> createRecognitionRuntimeAsync)
    {
        services
            .AddCoreDomainServices()
            .AddWindowsPlatformAdapters()
            .AddWpfPresentationServices()
            .AddDesktopViewModels(createRecognitionRuntimeAsync);
    }
}
