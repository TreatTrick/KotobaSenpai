using KotobaSenpai.App.Japanese;
using KotobaSenpai.App.Navigation;
using KotobaSenpai.App.Reading;
using KotobaSenpai.App.Shortcuts;
using KotobaSenpai.App.Startup;
using KotobaSenpai.App.Support;
using KotobaSenpai.App.ViewModels;
using KotobaSenpai.Core.Anki;
using KotobaSenpai.Core.Assets;
using KotobaSenpai.Core.Llm;
using KotobaSenpai.Core.Localization;
using KotobaSenpai.Core.Logging;
using KotobaSenpai.Core.Ocr;
using KotobaSenpai.Core.Overlay;
using KotobaSenpai.Core.Settings;
using KotobaSenpai.Core.Speech;
using KotobaSenpai.Core.TargetWindow;
using KotobaSenpai.Core.Threading;
using KotobaSenpai.Core.Updates;
using Microsoft.Extensions.DependencyInjection;

namespace KotobaSenpai.App.Composition;

/// <summary>Registers desktop coordinators, startup orchestration, and page ViewModels.</summary>
internal static class ViewModelRegistration
{
    public static IServiceCollection AddDesktopViewModels(
        this IServiceCollection services,
        Func<IServiceProvider, CancellationToken, Task<RecognitionRuntime>> createRecognitionRuntimeAsync)
    {
        services.AddScoped<ReadingActions>();
        services.AddScoped<IReadingActions>(sp => sp.GetRequiredService<ReadingActions>());
        services.AddScoped<VerticalSceneRecommendationCoordinator>(sp =>
        {
            var availability = sp.GetRequiredService<KotobaSenpai.Platform.Windows.Ocr.NdlocrLite.NdlocrLiteModelAvailability>();
            var assets = sp.GetRequiredService<AssetManagementViewModel>();
            var verticalPackage = assets.OptionalPackages.Single(
                item => string.Equals(item.PackageId, AssetPackageIds.OcrVerticalNdlocr, StringComparison.Ordinal));
            return new VerticalSceneRecommendationCoordinator(
                sp.GetRequiredService<VerticalSceneRecommendationPolicy>(),
                sp.GetRequiredService<OcrOrientationPreferences>(),
                () => availability.IsAvailable,
                sp.GetRequiredService<IOverlayRenderer>(),
                sp.GetRequiredService<IAssetPackageManager>(),
                verticalPackage,
                sp.GetRequiredService<IAssetSettingsNavigator>(),
                sp.GetRequiredService<IStringLocalizer>(),
                sp.GetRequiredService<IUiThread>());
        });
        services.AddScoped<IOcrOrientationObserver>(sp => sp.GetRequiredService<VerticalSceneRecommendationCoordinator>());
        services.AddScoped<UniDicInstallController>();
        services.AddScoped<ReadingShortcutCoordinator>();
        services.AddScoped<ShortcutSettingsViewModel>();

        services.AddScoped<LlmSettingsViewModel>();
        services.AddScoped<OverlayAppearanceViewModel>();
        services.AddScoped<OcrSettingsViewModel>();
        services.AddScoped<SpeechSettingsViewModel>();
        services.AddScoped<AssetManagementViewModel>();
        services.AddScoped(sp => new AnkiConnectSettingsViewModel(
            sp.GetRequiredService<AnkiConnectPreferences>(),
            sp.GetRequiredService<IAnkiConnectClient>(),
            sp.GetRequiredService<ISpeechSynthesizer>(),
            sp.GetRequiredService<IStringLocalizer>(),
            sp.GetRequiredService<IUiThread>(),
            sp.GetRequiredService<ILogger>(),
            text => System.Windows.Clipboard.SetText(text)));
        services.AddScoped<SettingsPageViewModel>();
        services.AddScoped(sp => new AboutPageViewModel(
            sp.GetRequiredService<IAppUpdateSource>(),
            sp.GetRequiredService<IAppUpdateInstaller>(),
            sp.GetRequiredService<IStringLocalizer>(),
            sp.GetRequiredService<IUserMessageResolver>(),
            sp.GetRequiredService<ILogger>(),
            typeof(App).Assembly.GetName().Version!));
        services.AddScoped(sp => new TargetSelectionViewModel(
            sp.GetRequiredService<IWindowPicker>(),
            sp.GetRequiredService<IStringLocalizer>(),
            sp.GetRequiredService<IUserMessageResolver>(),
            sp.GetRequiredService<ILogger>(),
            Controls.WindowPreviewFlight.CreateThumbnailFrame,
            sp.GetRequiredService<ITargetWindowTracker>(),
            sp.GetRequiredService<IWindowFrameCapture>(),
            sp.GetRequiredService<IAppElevationService>())
        {
            OverlayHost = sp.GetRequiredService<IOverlayNativeHost>(),
        });
        services.AddScoped<RecognitionPageViewModel>();
        services.AddScoped<SupportService>();
        services.AddScoped<MainWindowViewModel>();
        services.AddScoped<WpfAssetSettingsNavigator>();
        services.AddScoped<IAssetSettingsNavigator>(sp => sp.GetRequiredService<WpfAssetSettingsNavigator>());
        services.AddScoped(sp => new RecognitionStartup(
            sp.GetRequiredService<UniDicInstallController>(),
            sp.GetRequiredService<LlmSettingsViewModel>(),
            sp.GetRequiredService<LlmConfigurationService>(),
            ct => createRecognitionRuntimeAsync(sp, ct),
            sp.GetRequiredService<ILogger>(),
            sp.GetRequiredService<AssetManagementViewModel>()));
        services.AddScoped(sp =>
        {
            var startup = sp.GetRequiredService<RecognitionStartup>();
            return new OnboardingViewModel(
                sp.GetRequiredService<ISettingsService>(),
                sp.GetRequiredService<IStringLocalizer>(),
                startup.ReadReadiness,
                startup.PrepareAsync,
                startup.StartRecognitionAsync,
                startup.RefreshTarget,
                sp.GetRequiredService<AssetManagementViewModel>(),
                startup.SkipModel,
                sp.GetRequiredService<LlmSettingsViewModel>());
        });
        services.AddScoped<DesktopSession>();
        return services;
    }
}
