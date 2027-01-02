using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using System.Xml.Linq;
using KotobaSenpai.App.Themes;
using KotobaSenpai.Core.Settings;
using Wpf.Ui.Appearance;

namespace KotobaSenpai.App.Tests;

/// <summary>Brand accent tokens, contrast targets, and deterministic re-application across theme transitions.</summary>
[Collection("DesktopPresentation")]
public sealed class BrandAccentTests
{
    private const double MinimumContrast = 4.5;
    private static readonly XNamespace Presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

    [Fact]
    public Task Theme_service_reapplies_brand_accent_on_every_transition_and_respects_high_contrast()
        => DesktopScenarioRunner.RunAsync("brand-accent");

    [Fact]
    public void Tokens_define_the_indigo_primary_and_every_warm_reserve_color()
    {
        var tokens = LoadTokens();

        Assert.Equal(Parse("#FF3A4BB8"), tokens[BrandAccentManager.BrandPrimaryLightColorKey]);
        Assert.Equal(Parse("#FFA8B4FF"), tokens[BrandAccentManager.BrandPrimaryDarkColorKey]);
        foreach (var (brushKey, lightKey, darkKey) in BrandAccentManager.WarmBrushes)
        {
            if (lightKey is null || darkKey is null)
                continue;
            Assert.True(tokens.ContainsKey(lightKey), $"{brushKey} needs Light token {lightKey}.");
            Assert.True(tokens.ContainsKey(darkKey), $"{brushKey} needs Dark token {darkKey}.");
        }
    }

    [Fact]
    public void Settings_styles_seed_every_warm_brush_with_its_light_token()
    {
        var seeds = Source("src/KotobaSenpai.App/Themes/SettingsStyles.xaml").Root!
            .Elements(Presentation + "SolidColorBrush")
            .ToDictionary(element => (string)element.Attribute(Xaml + "Key")!, element => (string)element.Attribute("Color")!);

        foreach (var (brushKey, lightKey, _) in BrandAccentManager.WarmBrushes)
        {
            Assert.True(seeds.TryGetValue(brushKey, out var seed), $"SettingsStyles.xaml must seed {brushKey}.");
            var expected = lightKey is null ? "#FFFFFFFF" : $"{{StaticResource {lightKey}}}";
            Assert.Equal(expected, seed);
        }
    }

    [Fact]
    public void Standalone_phrase_popup_palette_matches_brand_primary_dark_color()
    {
        var palette = Source("src/KotobaSenpai.Presentation.Wpf/Overlay/PhrasePopupPalette.xaml").Root!
            .Elements(Presentation + "SolidColorBrush")
            .ToDictionary(element => (string)element.Attribute(Xaml + "Key")!, element => Parse((string)element.Attribute("Color")!));
        var brandDark = LoadTokens()[BrandAccentManager.BrandPrimaryDarkColorKey];

        Assert.Equal(brandDark, palette["AccentTextFillColorPrimaryBrush"]);
        Assert.Equal(brandDark, palette["AccentFillColorDefaultBrush"]);
        Assert.Equal(Colors.Black, palette["TextOnAccentFillColorPrimaryBrush"]);
        Assert.True(Contrast(palette["TextOnAccentFillColorPrimaryBrush"], palette["AccentFillColorDefaultBrush"]) >= MinimumContrast,
            "Standalone popup text on accent must meet 4.5:1.");
    }

    [Theory]
    // Indigo primary: text on accent, then accent text on window/card/rail surfaces.
    [InlineData("#FFFFFFFF", "BrandPrimaryLightColor", "#FFF3F3F3")]
    [InlineData("BrandPrimaryLightColor", "#FFFFFFFF", "#FFFFFFFF")]
    [InlineData("BrandPrimaryLightColor", "#FFFDFDFD", "#FFFDFDFD")]
    [InlineData("BrandPrimaryLightColor", "#FFF9F9F9", "#FFF9F9F9")]
    [InlineData("BrandPrimaryLightColor", "#FFF3F3F3", "#FFF3F3F3")]
    [InlineData("#FF000000", "BrandPrimaryDarkColor", "#FF202020")]
    [InlineData("BrandPrimaryDarkColor", "#FF202020", "#FF202020")]
    [InlineData("BrandPrimaryDarkColor", "#FF2B2B2B", "#FF2B2B2B")]
    // Vermilion warm reserve, Light.
    [InlineData("#FFFFFFFF", "BrandWarmBadgeLightColor", "#FFF3F3F3")]
    [InlineData("BrandWarmBadgeLightColor", "#FFF3F3F3", "#FFF3F3F3")]
    [InlineData("BrandWarmSoftForegroundLightColor", "BrandWarmSoftFillLightColor", "#FFF3F3F3")]
    [InlineData("BrandWarmSoftForegroundLightColor", "BrandWarmSoftHoverFillLightColor", "#FFF3F3F3")]
    [InlineData("BrandWarmSoftForegroundLightColor", "#FFF3F3F3", "#FFF3F3F3")]
    [InlineData("#FF1F1F1F", "BrandWarmSupportedFillLightColor", "#FFF3F3F3")]
    [InlineData("#FF1F1F1F", "BrandWarmSupportedHoverFillLightColor", "#FFF3F3F3")]
    // Vermilion warm reserve, Dark.
    [InlineData("#FF000000", "BrandWarmBadgeDarkColor", "#FF202020")]
    [InlineData("BrandWarmBadgeDarkColor", "#FF202020", "#FF202020")]
    [InlineData("BrandWarmBadgeDarkColor", "#FF2B2B2B", "#FF2B2B2B")]
    [InlineData("BrandWarmSoftForegroundDarkColor", "BrandWarmSoftFillDarkColor", "#FF202020")]
    [InlineData("BrandWarmSoftForegroundDarkColor", "BrandWarmSoftHoverFillDarkColor", "#FF202020")]
    [InlineData("BrandWarmSoftForegroundDarkColor", "#FF202020", "#FF202020")]
    [InlineData("#FFFFFFFF", "BrandWarmSupportedFillDarkColor", "#FF202020")]
    [InlineData("#FFFFFFFF", "BrandWarmSupportedHoverFillDarkColor", "#FF202020")]
    public void Brand_pairings_meet_wcag_contrast(string foreground, string background, string surface)
    {
        var tokens = LoadTokens();
        var fill = Blend(Resolve(tokens, background), Resolve(tokens, surface));
        var ratio = Contrast(Resolve(tokens, foreground), fill);

        Assert.True(ratio >= MinimumContrast, $"{foreground} on {background} over {surface} is {ratio:F2}:1, below 4.5:1.");
    }

    [Theory]
    [InlineData("src/KotobaSenpai.App/Views/SettingsPage.xaml", "Assets.CoreRequiredBadge")]
    [InlineData("src/KotobaSenpai.App/Views/Onboarding/OnboardingPreparationView.xaml", "Settings.Assets.CoreRequiredBadge")]
    public void Required_badges_pair_text_on_accent_with_the_brand_accent_fill(string path, string badgeBinding)
    {
        var badge = Source(path).Descendants(Presentation + "TextBlock")
            .Single(element => (string?)element.Attribute("Text") == $"{{Binding {badgeBinding}}}");
        var border = Assert.IsType<XElement>(badge.Parent);

        Assert.Equal("{DynamicResource AccentFillColorDefaultBrush}", (string?)border.Attribute("Background"));
        Assert.Equal("{DynamicResource TextOnAccentFillColorPrimaryBrush}", (string?)badge.Attribute("Foreground"));
        var tokens = LoadTokens();
        // WPF-UI supplies white text on accent in Light and black in Dark; both must clear 4.5:1 on the brand fill.
        Assert.True(Contrast(Colors.White, tokens[BrandAccentManager.BrandPrimaryLightColorKey]) >= MinimumContrast,
            "Light Required badge must meet 4.5:1.");
        Assert.True(Contrast(Colors.Black, tokens[BrandAccentManager.BrandPrimaryDarkColorKey]) >= MinimumContrast,
            "Dark Required badge must meet 4.5:1.");
    }

    [Fact]
    public void Theme_service_never_requests_the_system_accent_and_routes_accents_through_the_high_contrast_guard()
    {
        var service = File.ReadAllText(SourcePath("src/KotobaSenpai.App/Themes/FluentThemeService.cs"));
        var manager = File.ReadAllText(SourcePath("src/KotobaSenpai.App/Themes/BrandAccentManager.cs"));

        Assert.Contains("ApplySystemTheme(updateAccent: false)", service, StringComparison.Ordinal);
        Assert.Contains("SystemThemeWatcher.Watch(_window, Backdrop, false)", service, StringComparison.Ordinal);
        Assert.DoesNotContain("Backdrop, true)", service, StringComparison.Ordinal);
        Assert.DoesNotContain("ApplicationAccentColorManager", service, StringComparison.Ordinal);
        Assert.Contains("SystemParameters.HighContrast", manager, StringComparison.Ordinal);
    }

    internal static void CheckBrandAccent(Application application)
    {
        var lightPrimary = BrandAccentManager.GetTokenColor(BrandAccentManager.BrandPrimaryLightColorKey);
        var darkPrimary = BrandAccentManager.GetTokenColor(BrandAccentManager.BrandPrimaryDarkColorKey);
        CheckHighContrastSkipsOverride(application);
        if (SystemParameters.HighContrast)
            return;

        var window = new Window
        {
            Width = 240,
            Height = 160,
            ShowActivated = false,
            ShowInTaskbar = false,
            WindowStyle = WindowStyle.None,
            // Opt out of the implicit window style, which changes AllowsTransparency during Show.
            Style = new Style(typeof(Window)),
        };
        window.Show();
        Pump();
        try
        {
            var service = new FluentThemeService(new DesktopPresentationFixture.MemorySettings());
            service.Initialize(window);

            foreach (var (mode, theme, primary) in new[]
            {
                (AppThemeMode.Light, ApplicationTheme.Light, lightPrimary),
                (AppThemeMode.Dark, ApplicationTheme.Dark, darkPrimary),
                (AppThemeMode.Light, ApplicationTheme.Light, lightPrimary),
            })
            {
                service.SetMode(mode, persist: false);
                Assert.Equal(theme, ApplicationThemeManager.GetAppTheme());
                AssertBrandAccent(application, theme, primary);
            }

            // Light/Dark modes do not observe theme changes, so an external switch is left to the caller.
            var sentinel = SetSentinelAccent(application);
            ApplicationThemeManager.Apply(ApplicationTheme.Dark, Wpf.Ui.Controls.WindowBackdropType.None, false);
            Assert.Same(sentinel, application.Resources["AccentFillColorDefaultBrush"]);

            service.SetMode(AppThemeMode.Auto, persist: false);
            var autoTheme = ApplicationThemeManager.GetAppTheme();
            AssertBrandAccent(application, autoTheme, autoTheme == ApplicationTheme.Dark ? darkPrimary : lightPrimary);

            // Simulate a Windows light/dark switch that also pushes the system accent.
            var switchedTheme = autoTheme == ApplicationTheme.Dark ? ApplicationTheme.Light : ApplicationTheme.Dark;
            var changedCount = 0;
            ThemeChangedEvent counter = (_, _) => changedCount++;
            ApplicationThemeManager.Changed += counter;
            try
            {
                ApplicationThemeManager.Apply(switchedTheme, Wpf.Ui.Controls.WindowBackdropType.None, true);
            }
            finally
            {
                ApplicationThemeManager.Changed -= counter;
            }
            // The external switch plus exactly one brand-driven dictionary reload; the guard stops any further recursion.
            Assert.True(changedCount == 2, $"Re-applying the brand accent must not recurse through theme changes (saw {changedCount}).");
            AssertBrandAccent(application, switchedTheme, switchedTheme == ApplicationTheme.Dark ? darkPrimary : lightPrimary);

            // Closing the window unsubscribes the Auto-mode handler from the static Changed event.
            window.Close();
            Pump();
            sentinel = SetSentinelAccent(application);
            ApplicationThemeManager.Apply(autoTheme, Wpf.Ui.Controls.WindowBackdropType.None, false);
            Assert.Same(sentinel, application.Resources["AccentFillColorDefaultBrush"]);
        }
        finally
        {
            window.Close();
        }
    }

    private static void CheckHighContrastSkipsOverride(Application application)
    {
        var sentinel = SetSentinelAccent(application);
        var warmSentinel = new SolidColorBrush(Colors.Lime);
        application.Resources["BrandWarmBadgeBrush"] = warmSentinel;

        Assert.False(BrandAccentManager.TryApply(ApplicationTheme.Light, highContrast: true), "HighContrast must skip the brand accent.");
        Assert.False(BrandAccentManager.TryApply(ApplicationTheme.HighContrast, highContrast: false), "The HighContrast theme must skip the brand accent.");

        Assert.Same(sentinel, application.Resources["AccentFillColorDefaultBrush"]);
        Assert.Same(warmSentinel, application.Resources["BrandWarmBadgeBrush"]);
    }

    private static void AssertBrandAccent(Application application, ApplicationTheme theme, Color primary)
    {
        var dark = theme == ApplicationTheme.Dark;
        var fill = BrushColor(application, "AccentFillColorDefaultBrush");
        var textOnAccent = BrushColor(application, "TextOnAccentFillColorPrimaryBrush");
        var accentText = BrushColor(application, "AccentTextFillColorPrimaryBrush");
        var background = BrushColor(application, "SolidBackgroundFillColorBaseBrush");
        var card = Blend(BrushColor(application, "CardBackgroundFillColorDefaultBrush"), background);

        Assert.Equal(primary, fill);
        Assert.Equal(primary, accentText);
        // Theme-dictionary brushes capture the accent ramp when they load, so they expose stale accents first.
        foreach (var key in new[] { "ToggleSwitchFillOn", "CheckBoxCheckBackgroundFillChecked", "NavigationViewSelectionIndicatorForeground" })
            Assert.True(BrushColor(application, key) == primary, $"{theme} {key} must use the brand accent, not a stale accent.");
        Assert.Equal(dark ? Colors.Black : Colors.White, textOnAccent);
        Assert.True(Contrast(textOnAccent, fill) >= MinimumContrast, $"{theme} text on accent must meet 4.5:1.");
        foreach (var key in new[] { "AccentFillColorSecondaryBrush", "AccentFillColorTertiaryBrush" })
        {
            var state = Blend(BrushColor(application, key), background);
            Assert.True(Contrast(textOnAccent, state) >= MinimumContrast, $"{theme} text on {key} must meet 4.5:1.");
        }
        Assert.True(Contrast(accentText, background) >= MinimumContrast, $"{theme} accent text on the window must meet 4.5:1.");
        Assert.True(Contrast(accentText, card) >= MinimumContrast, $"{theme} accent text on cards must meet 4.5:1.");

        foreach (var (brushKey, lightKey, darkKey) in BrandAccentManager.WarmBrushes)
        {
            var tokenKey = dark ? darkKey : lightKey;
            var expected = tokenKey is null ? (dark ? Colors.Black : Colors.White) : BrandAccentManager.GetTokenColor(tokenKey);
            Assert.Equal(expected, BrushColor(application, brushKey));
        }
    }

    private static SolidColorBrush SetSentinelAccent(Application application)
    {
        var sentinel = new SolidColorBrush(Colors.Red);
        application.Resources["AccentFillColorDefaultBrush"] = sentinel;
        return sentinel;
    }

    /// <summary>Resolves a solid brush as its effective color, folding brush opacity into the alpha channel.</summary>
    private static Color BrushColor(Application application, string key)
    {
        var brush = Assert.IsAssignableFrom<SolidColorBrush>(application.FindResource(key));
        var color = brush.Color;
        return Color.FromArgb((byte)Math.Round(color.A * brush.Opacity), color.R, color.G, color.B);
    }

    private static void Pump()
        => Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.ContextIdle);

    private static Dictionary<string, Color> LoadTokens()
        => Source("src/KotobaSenpai.Presentation.Wpf/Resources/FluentDesignTokens.xaml").Root!
            .Elements(Presentation + "Color")
            .ToDictionary(element => (string)element.Attribute(Xaml + "Key")!, element => Parse(element.Value));

    private static Color Resolve(Dictionary<string, Color> tokens, string value)
        => value.StartsWith('#') ? Parse(value) : tokens[value];

    private static Color Parse(string value) => (Color)ColorConverter.ConvertFromString(value);

    /// <summary>Composites a possibly translucent color over an opaque surface.</summary>
    private static Color Blend(Color top, Color surface)
    {
        var alpha = top.A / 255.0;
        byte Channel(byte over, byte under) => (byte)Math.Round(over * alpha + under * (1 - alpha));
        return Color.FromRgb(Channel(top.R, surface.R), Channel(top.G, surface.G), Channel(top.B, surface.B));
    }

    private static double Contrast(Color first, Color second)
    {
        var a = RelativeLuminance(first);
        var b = RelativeLuminance(second);
        return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
    }

    private static double RelativeLuminance(Color color)
    {
        static double Linear(byte channel)
        {
            var value = channel / 255.0;
            return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * Linear(color.R) + 0.7152 * Linear(color.G) + 0.0722 * Linear(color.B);
    }

    private static XDocument Source(string relativePath) => XDocument.Load(SourcePath(relativePath));

    private static string SourcePath(string relativePath)
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, relativePath);
            if (File.Exists(candidate))
                return candidate;
        }
        throw new FileNotFoundException("Repository source file was not found.", relativePath);
    }
}
