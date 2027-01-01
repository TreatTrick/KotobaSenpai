using System.Windows;
using System.Windows.Threading;
using KotobaSenpai.App.Guidance;
using KotobaSenpai.App.Guidance.Presentation;
using KotobaSenpai.App.Localization;
using KotobaSenpai.App.Themes;
using KotobaSenpai.Core.Anki;
using KotobaSenpai.Core.Assets;
using KotobaSenpai.Core.Localization;
using KotobaSenpai.Core.Logging;
using KotobaSenpai.Core.Overlay;
using KotobaSenpai.Core.PhraseAnalysis;
using KotobaSenpai.Core.Settings;
using KotobaSenpai.Core.Speech;
using KotobaSenpai.Core.TargetWindow;
using KotobaSenpai.Core.Threading;
using KotobaSenpai.Presentation.Wpf.Capture;
using KotobaSenpai.Presentation.Wpf.Overlay;
using KotobaSenpai.Presentation.Wpf.Threading;
using Microsoft.Extensions.DependencyInjection;

namespace KotobaSenpai.App.Composition;

/// <summary>Registers WPF presentation surfaces, dispatcher adapters, theming, and localization hosts.</summary>
internal static class PresentationRegistration
{
    public static IServiceCollection AddWpfPresentationServices(this IServiceCollection services)
    {
        services.AddSingleton<IUiThread>(_ => new WpfUiThread(Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher));
        services.AddScoped<IWindowPicker>(sp => new Win32WindowPicker(
            sp.GetRequiredService<IStringLocalizer>(),
            sp.GetRequiredService<ILogger>(),
            sp.GetRequiredService<IWindowPickerNativeHost>(),
            sp.GetRequiredService<IOverlayNativeHost>(),
            sp.GetRequiredService<IOverlayWindowRegistry>()));
        services.AddScoped<WpfOverlayRenderer>(sp => new WpfOverlayRenderer(
            sp.GetRequiredService<IUiThread>(),
            sp.GetRequiredService<IStringLocalizer>(),
            sp.GetRequiredService<ISettingsService>(),
            sp.GetRequiredService<ITargetWindowTracker>(),
            sp.GetRequiredService<ILogger>(),
            sp.GetRequiredService<SentenceTranslationPreferences>(),
            sp.GetRequiredService<IRegionSelector>(),
            sp.GetRequiredService<IOverlayWindowRegistry>(),
            sp.GetRequiredService<IPopupMouseHook>(),
            sp.GetRequiredService<IOverlayNativeHost>(),
            sp.GetRequiredService<SpeechPlaybackCoordinator>(),
            sp.GetRequiredService<AnkiExportCoordinator>(),
            sp.GetRequiredService<IAssetSettingsNavigator>()));
        services.AddScoped<IOverlayRenderer>(sp => sp.GetRequiredService<WpfOverlayRenderer>());
        services.AddScoped<ContextualGuidance>();
        services.AddScoped<IRegionSelector>(sp => new RegionSelectorWindow(
            sp.GetRequiredService<ISettingsService>(),
            sp.GetRequiredService<IStringLocalizer>(),
            sp.GetRequiredService<ITargetWindowTracker>(),
            new TourPresentation(sp.GetRequiredService<ContextualGuidance>().Region, sp.GetRequiredService<IStringLocalizer>()),
            (bubble, button) => GuidanceLight.DecorateBubble(bubble, button, reactToPointerWhenInactive: true),
            sp.GetRequiredService<IOverlayWindowRegistry>(),
            sp.GetRequiredService<IOverlayNativeHost>()));

        services.AddSingleton<LocalizationHost>();
        services.AddSingleton<ResourceManagerStringLocalizer>();
        services.AddSingleton<IStringLocalizer>(sp => sp.GetRequiredService<ResourceManagerStringLocalizer>());
        services.AddSingleton<IUserMessageResolver, UserMessageResolver>();
        services.AddSingleton<LanguageService>();
        services.AddSingleton<ILanguagePreferences>(sp => sp.GetRequiredService<LanguageService>());
        services.AddSingleton<IExplanationLanguagePreferences>(sp => sp.GetRequiredService<LanguageService>());

        services.AddScoped<FluentThemeService>();
        return services;
    }
}
