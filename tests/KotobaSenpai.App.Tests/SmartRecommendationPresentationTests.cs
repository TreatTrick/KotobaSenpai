using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using KotobaSenpai.App.Localization;
using KotobaSenpai.App.Resources;
using KotobaSenpai.Core.Assets;
using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.Overlay;
using KotobaSenpai.Core.PhraseAnalysis;
using KotobaSenpai.Core.TargetWindow;
using KotobaSenpai.Platform.Windows.Overlay;
using KotobaSenpai.Presentation.Wpf.Overlay;

namespace KotobaSenpai.App.Tests;

[Collection("DesktopPresentation")]
public sealed class SmartRecommendationPresentationTests
{
    [Fact]
    public Task Phrase_popup_missing_speech_renders_muted_clickable_speaker_button()
        => DesktopScenarioRunner.RunAsync("phrase-popup-speech-missing");

    [Fact]
    public Task Overlay_vertical_recommendation_banner_renders_all_actions_cleanly()
        => DesktopScenarioRunner.RunAsync("overlay-vertical-recommendation");

    internal static void CheckPhrasePopupSpeechMissing(Application application)
    {
        var previousLocalization = application.Resources[LocalizationHost.ResourceKey];
        var localizer = CreateConfiguredLocalizer();
        using var localization = new LocalizationHost(localizer);
        application.Resources[LocalizationHost.ResourceKey] = localization;

        var navigator = new RecordingNavigator();
        var popup = new PhrasePopup(
            localizer: localizer,
            windowRegistry: new OverlayWindowRegistry(),
            nativeHost: Win32OverlayNativeHost.Instance,
            settingsNavigator: navigator);
        try
        {
            var members = new[]
            {
                new WordMeaningView("頭", "こうべ", "名詞", "head", ""),
                new WordMeaningView("垂れる", "たれる", "動詞", "bow; droop", ""),
            };
            var sentence = new SentenceTranslation("s1", "静かに頭を垂れた。", localizer.CurrentCulture.Name, true, "Quietly bowed their head.");
            popup.ShowResult(
                "頭を垂れる",
                "To bow one's head in respect or silence.",
                "Idiom",
                new ScreenRect(120, 120, 140, 32),
                members,
                "こうべを たれる",
                sentence);
            popup.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
            popup.UpdateLayout();

            var headingButton = Assert.IsType<Button>(popup.FindName("HeadingSpeakButton"));
            Assert.True(headingButton.IsEnabled);
            Assert.InRange(headingButton.Opacity, 0.4, 0.6);
            var tooltip = Assert.IsType<string>(headingButton.ToolTip);
            Assert.Contains(localizer.Get(ResourceKeys.Speech_UnavailableTooltip), tooltip);

            // Closing triggers DesktopPresentationFixture's verify capture hook.
            popup.Close();
        }
        finally
        {
            if (popup.IsLoaded)
                popup.Close();
            application.Resources[LocalizationHost.ResourceKey] = previousLocalization;
        }
    }

    internal static void CheckOverlayVerticalRecommendation(Application application)
    {
        var previousLocalization = application.Resources[LocalizationHost.ResourceKey];
        var localizer = CreateConfiguredLocalizer();
        using var localization = new LocalizationHost(localizer);
        application.Resources[LocalizationHost.ResourceKey] = localization;

        var banner = new OverlayRecommendationBanner(
            nativeHost: Win32OverlayNativeHost.Instance,
            windowRegistry: new OverlayWindowRegistry());
        try
        {
            var target = new WindowTarget(new WindowHandle((nint)1234), "Manga Reader", new ScreenRect(120, 120, 800, 600));
            banner.ShowRecommendation(new OverlayRecommendation(
                target,
                localizer.Get(ResourceKeys.Recommendation_Vertical_Title),
                localizer.Get(ResourceKeys.Recommendation_Vertical_Message),
                localizer.Get(ResourceKeys.Recommendation_Vertical_DownloadNow),
                localizer.Get(ResourceKeys.Recommendation_Vertical_OpenSettings),
                localizer.Get(ResourceKeys.Recommendation_Vertical_OptOut),
                localizer.Get(ResourceKeys.Recommendation_Vertical_Dismiss),
                static () => { },
                static () => { },
                static () => { },
                static () => { }));
            banner.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
            banner.UpdateLayout();

            Assert.True(banner.IsVisible);
            Assert.True(banner.IsAutoHideTimerRunning);
            var downloadButton = Assert.IsType<Button>(banner.FindName("DownloadButton"));
            var settingsButton = Assert.IsType<Button>(banner.FindName("OpenSettingsButton"));
            var optOutButton = Assert.IsType<Button>(banner.FindName("OptOutButton"));
            var dismissButton = Assert.IsType<Button>(banner.FindName("DismissButton"));
            Assert.True(downloadButton.ActualWidth > 0 && downloadButton.ActualHeight > 0);
            Assert.True(settingsButton.ActualWidth > 0 && settingsButton.ActualHeight > 0);
            Assert.True(optOutButton.ActualWidth > 0 && optOutButton.ActualHeight > 0);
            Assert.True(dismissButton.ActualWidth > 0 && dismissButton.ActualHeight > 0);

            // Closing triggers DesktopPresentationFixture's verify capture hook.
            banner.Close();
        }
        finally
        {
            if (banner.IsLoaded)
                banner.Close();
            application.Resources[LocalizationHost.ResourceKey] = previousLocalization;
        }
    }

    private static ResourceManagerStringLocalizer CreateConfiguredLocalizer()
    {
        var localizer = new ResourceManagerStringLocalizer();
        var rawCulture = Environment.GetEnvironmentVariable(DesktopPresentationFixture.CultureEnvironmentVariable);
        var culture = string.IsNullOrWhiteSpace(rawCulture)
            ? CultureInfo.CurrentUICulture
            : CultureInfo.GetCultureInfo(rawCulture.Trim());
        localizer.ApplyCulture(culture);
        return localizer;
    }

    private sealed class RecordingNavigator : IAssetSettingsNavigator
    {
        public void NavigateTo(SettingsSection section) { }
    }
}
