using System.Windows;
using System.Windows.Media;
using Wpf.Ui.Appearance;

namespace KotobaSenpai.App.Themes;

/// <summary>
/// Applies the KotobaSenpai brand accent (indigo primary plus vermilion warm reserve) for a resolved theme.
/// The palette lives in <c>FluentDesignTokens.xaml</c>; this helper only selects the Light or Dark values and writes them into
/// the application resources so every DynamicResource consumer refreshes after each theme transition.
/// </summary>
internal static class BrandAccentManager
{
    internal const string BrandPrimaryLightColorKey = "BrandPrimaryLightColor";
    internal const string BrandPrimaryDarkColorKey = "BrandPrimaryDarkColor";

    /// <summary>Live theme-dependent warm brush keys paired with their Light and Dark token keys (null = literal foreground).</summary>
    internal static readonly IReadOnlyList<(string BrushKey, string? LightColorKey, string? DarkColorKey)> WarmBrushes =
    [
        ("BrandWarmBadgeBrush", "BrandWarmBadgeLightColor", "BrandWarmBadgeDarkColor"),
        ("BrandWarmBadgeForegroundBrush", null, null),
        ("BrandWarmSoftFillBrush", "BrandWarmSoftFillLightColor", "BrandWarmSoftFillDarkColor"),
        ("BrandWarmSoftHoverFillBrush", "BrandWarmSoftHoverFillLightColor", "BrandWarmSoftHoverFillDarkColor"),
        ("BrandWarmSoftForegroundBrush", "BrandWarmSoftForegroundLightColor", "BrandWarmSoftForegroundDarkColor"),
        ("BrandWarmSupportedFillBrush", "BrandWarmSupportedFillLightColor", "BrandWarmSupportedFillDarkColor"),
        ("BrandWarmSupportedHoverFillBrush", "BrandWarmSupportedHoverFillLightColor", "BrandWarmSupportedHoverFillDarkColor"),
    ];

    private const string TokensPath = "/KotobaSenpai.Presentation.Wpf;component/Resources/FluentDesignTokens.xaml";

    private static ResourceDictionary? _tokens;

    /// <summary>
    /// Applies the brand accent for <paramref name="theme"/> unless Windows HighContrast is active.
    /// WPF-UI theme dictionaries capture the accent ramp when they load (for example <c>ToggleSwitchFillOn</c>), so call this
    /// before <see cref="ApplicationThemeManager.Apply(ApplicationTheme, Wpf.Ui.Controls.WindowBackdropType, bool)"/> as well as after it.
    /// </summary>
    internal static void Apply(ApplicationTheme theme) => TryApply(theme, SystemParameters.HighContrast);

    /// <summary>Applies the brand accent and reports whether it did; false when HighContrast keeps the OS system colors.</summary>
    internal static bool TryApply(ApplicationTheme theme) => TryApply(theme, SystemParameters.HighContrast);

    /// <summary>Applies the brand accent; <paramref name="highContrast"/> keeps the OS system colors untouched when true.</summary>
    internal static bool TryApply(ApplicationTheme theme, bool highContrast)
    {
        var application = Application.Current;
        if (highContrast || theme == ApplicationTheme.HighContrast || application is null)
            return false;

        var dark = theme == ApplicationTheme.Dark;
        var primary = GetTokenColor(dark ? BrandPrimaryDarkColorKey : BrandPrimaryLightColorKey);

        // The four-color overload keeps the exact brand color across the whole WPF-UI accent ramp. The single-color
        // overload derives shades in HSV space, which darkens Light indigo and desaturates Dark #A8B4FF to near white.
        ApplicationAccentColorManager.Apply(primary, primary, primary, primary);

        foreach (var (brushKey, lightColorKey, darkColorKey) in WarmBrushes)
        {
            var colorKey = dark ? darkColorKey : lightColorKey;
            var color = colorKey is null ? (dark ? Colors.Black : Colors.White) : GetTokenColor(colorKey);
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            // Replace the entry instead of mutating the (possibly frozen) seed brush so DynamicResource consumers refresh.
            application.Resources[brushKey] = brush;
        }
        return true;
    }

    /// <summary>Reads a brand color token from <c>FluentDesignTokens.xaml</c>, the palette's single source of truth.</summary>
    internal static Color GetTokenColor(string key)
    {
        _tokens ??= new ResourceDictionary { Source = new Uri(TokensPath, UriKind.Relative) };
        return _tokens[key] is Color color
            ? color
            : throw new InvalidOperationException($"Brand color token '{key}' is missing from FluentDesignTokens.xaml.");
    }
}
