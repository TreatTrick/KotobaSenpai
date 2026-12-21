using System.Windows;
using KotobaSenpai.App.Localization;
using KotobaSenpai.App.Startup;
using KotobaSenpai.App.ViewModels;
using KotobaSenpai.Core.Localization;
using KotobaSenpai.Core.Logging;
using KotobaSenpai.Core.Ocr;
using KotobaSenpai.Core.TargetWindow;
using KotobaSenpai.Core.Tokenization;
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
    private DesktopSession? _session;
    private bool _disposed;

    private DesktopComposition(ServiceProvider provider, IServiceScope windowScope, ResourceDictionary resources,
        LocalizationHost localization, ILogger logger)
    {
        _provider = provider;
        _windowScope = windowScope;
        _resources = resources;
        _localization = localization;
        Logger = logger;
    }

    public ILogger Logger { get; }
    public IStringLocalizer Localizer => _localization.Localizer;

    public static DesktopComposition Create(ResourceDictionary resources)
    {
        var services = new ServiceCollection();
        ConfigureServices(services);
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
            scope = provider.CreateScope();
            return new DesktopComposition(provider, scope, resources, localization, logger);
        }
        catch
        {
            if (ReferenceEquals(resources[LocalizationHost.ResourceKey], localization)) resources.Remove(LocalizationHost.ResourceKey);
            scope?.Dispose();
            provider.Dispose();
            throw;
        }
    }

    public void Start(Application application)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        // The process installs global error handling before shell constructors run.
        _session = _windowScope.ServiceProvider.GetRequiredService<DesktopSession>();
        _session.Start(application);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _session?.Dispose(); }
        finally
        {
            try { _windowScope.Dispose(); }
            finally
            {
                if (ReferenceEquals(_resources[LocalizationHost.ResourceKey], _localization))
                    _resources.Remove(LocalizationHost.ResourceKey);
                _provider.Dispose();
            }
        }
    }

    private static async Task<RecognitionRuntime> CreateRecognitionRuntimeAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        // Capture and tracking bind their dispatcher before model loading moves off the UI thread.
        services.GetRequiredService<ITargetWindowTracker>();
        services.GetRequiredService<IWindowFrameCapture>();
        await Task.Run(() =>
        {
            services.GetRequiredService<IWindowWordRecognizer>();
            services.GetRequiredService<ITokenizer>();
            services.GetRequiredService<KotobaSenpai.Core.WordGrouping.INeuralPitchPredictor>();
        }, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        return new RecognitionRuntime(services.GetRequiredService<RecognitionPageViewModel>(), services.GetRequiredService<WpfOverlayRenderer>());
    }

    /// <summary>Registers application-wide resources and window-scoped presentation and recognition state.</summary>
    internal static void ConfigureServices(IServiceCollection services)
    {
        services
            .AddCoreDomainServices()
            .AddWindowsPlatformAdapters()
            .AddWpfPresentationServices()
            .AddDesktopViewModels(CreateRecognitionRuntimeAsync);
    }
}
