using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using System.Xml.Linq;
using KotobaSenpai.App.Localization;
using KotobaSenpai.App.Resources;
using KotobaSenpai.Core.Settings;
using Wpf.Ui.Appearance;
using Xunit.Abstractions;

namespace KotobaSenpai.App.Tests;

/// <summary>Verifies state details: removed footer bar, TitleBar alignment markup, single-line subtitle, About header copy, overlay defaults, and WCAG contrast.</summary>
public sealed class StateDetailsAndContrastTests(ITestOutputHelper output)
{
    private const double MinimumTextContrast = 4.5;
    private const double MinimumUiContrast = 3.0;
    private static readonly XNamespace Presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static readonly XNamespace Ui = "http://schemas.lepo.co/wpfui/2022/xaml";
    private static readonly XNamespace ControlsNs = "clr-namespace:KotobaSenpai.App.Controls";

    [Fact]
    public void Main_content_markup_omits_footer_status_bar()
    {
        var main = LoadXml("src/KotobaSenpai.App/Views/MainContentView.xaml");
        var names = main.Descendants()
            .Select(el => (string?)el.Attribute(Xaml + "Name"))
            .Where(name => !string.IsNullOrEmpty(name))
            .ToArray();

        Assert.DoesNotContain("FooterStatusBar", names);
        Assert.DoesNotContain("FooterStatusIcon", names);
        Assert.DoesNotContain("FooterStatusText", names);
    }

    [Fact]
    public void Main_window_title_bar_matches_button_and_icon_heights_for_center_alignment()
    {
        var window = LoadXml("src/KotobaSenpai.App/MainWindow.xaml");
        var titleBarRow = window.Descendants(Presentation + "RowDefinition").First();
        Assert.Equal("32", (string?)titleBarRow.Attribute("Height"));

        var titleBar = window.Descendants(Ui + "TitleBar")
            .Single(el => (string?)el.Attribute(Xaml + "Name") == "AppTitleBar");
        Assert.Equal("32", (string?)titleBar.Attribute("Height"));

        var buttonStyle = titleBar.Descendants(Presentation + "Style")
            .Single(el => (string?)el.Attribute("TargetType") == "ui:TitleBarButton");
        Assert.Contains(buttonStyle.Elements(Presentation + "Setter"),
            setter => (string?)setter.Attribute("Property") == "Height" && (string?)setter.Attribute("Value") == "32");

        var icon = Assert.Single(titleBar.Descendants(Ui + "ImageIcon"));
        Assert.Equal("16", (string?)icon.Attribute("Width"));
        Assert.Equal("16", (string?)icon.Attribute("Height"));
    }

    [Fact]
    public void Page_scroll_viewers_keep_padding_inside_content_to_avoid_viewport_clipping()
    {
        var styles = LoadXml("src/KotobaSenpai.App/Themes/SettingsStyles.xaml");
        var pageScrollStyle = styles.Descendants(Presentation + "Style")
            .Single(el => (string?)el.Attribute(Xaml + "Key") == "SettingsPageScrollViewer");
        Assert.DoesNotContain(pageScrollStyle.Elements(Presentation + "Setter"),
            setter => (string?)setter.Attribute("Property") == "Padding");

        foreach (var path in new[]
        {
            "src/KotobaSenpai.App/Views/RecognitionPage.xaml",
            "src/KotobaSenpai.App/Views/SettingsPage.xaml",
            "src/KotobaSenpai.App/Views/AboutPage.xaml",
            "src/KotobaSenpai.App/Views/OnboardingPage.xaml",
        })
        {
            var document = LoadXml(path);
            foreach (var scrollViewer in document.Descendants(Presentation + "ScrollViewer"))
            {
                Assert.True(scrollViewer.Attribute("Padding") is null,
                    $"{path}: ScrollViewer '{(string?)scrollViewer.Attribute(Xaml + "Name") ?? "<unnamed>"}' must apply Padding to inner content instead of the ScrollViewer.");
            }
        }
    }

    [Fact]
    public void App_subtitle_markup_uses_nowrap_ellipsis_and_tooltip()
    {
        var main = LoadXml("src/KotobaSenpai.App/Views/MainContentView.xaml");
        var subtitle = main.Descendants(Presentation + "TextBlock")
            .Single(el => (string?)el.Attribute(Xaml + "Name") == "AppSubtitleText");

        Assert.Equal("{loc:Loc Key=App_Subtitle}", (string?)subtitle.Attribute("Text"));
        Assert.Equal("NoWrap", (string?)subtitle.Attribute("TextWrapping"));
        Assert.Equal("CharacterEllipsis", (string?)subtitle.Attribute("TextTrimming"));
        Assert.Equal("{loc:Loc Key=App_Subtitle}", (string?)subtitle.Attribute("ToolTip"));
    }

    [Fact]
    public void About_updates_section_title_and_card_header_are_deduplicated_in_both_cultures()
    {
        var about = LoadXml("src/KotobaSenpai.App/Views/AboutPage.xaml");
        var sectionTitle = about.Descendants(Presentation + "TextBlock")
            .Single(el => (string?)el.Attribute("Style") == "{StaticResource SectionTitle}"
                && ((string?)el.Attribute("Text") ?? string.Empty).Contains("About_Updates", StringComparison.Ordinal));
        var card = about.Descendants(ControlsNs + "SettingsCard").Single();

        Assert.Equal("{loc:Loc Key=About_Updates}", (string?)sectionTitle.Attribute("Text"));
        Assert.Equal("{loc:Loc Key=About_UpdateStatus}", (string?)card.Attribute("Header"));

        var en = LocalizerFactory.Create(CultureInfo.GetCultureInfo("en"));
        Assert.Equal("Software updates", en.Get(ResourceKeys.About_Updates));
        Assert.Equal("Update status", en.Get(ResourceKeys.About_UpdateStatus));

        var zh = LocalizerFactory.Create(CultureInfo.GetCultureInfo("zh-CN"));
        Assert.Equal("软件更新", zh.Get(ResourceKeys.About_Updates));
        Assert.Equal("更新状态", zh.Get(ResourceKeys.About_UpdateStatus));
    }

    [Fact]
    public void Overlay_appearance_softened_defaults_apply_only_to_new_or_unset_keys()
    {
        var empty = OverlayAppearanceSettings.Load(new MemorySettings());
        Assert.Equal("#3DB8F0", empty.FuriganaColor);
        Assert.Equal("#F2575B", empty.PitchHighColor);
        Assert.Equal("#5B8CF0", empty.PitchLowColor);
        Assert.Equal("#3DB8F0", empty.UnderlineColor);
        Assert.Equal("#74D394", empty.PitchHeibanColor);

        var saved = new MemorySettings();
        saved.SetValue(OverlayAppearanceSettings.FuriganaColorKey, "#00BFFF");
        saved.SetValue(OverlayAppearanceSettings.PitchHighColorKey, "#FF4444");
        saved.SetValue(OverlayAppearanceSettings.PitchLowColorKey, "#4488FF");
        saved.SetValue(OverlayAppearanceSettings.UnderlineColorKey, "#00BFFF");
        saved.SetValue(OverlayAppearanceSettings.PitchHeibanColorKey, "#88FF88");
        var loaded = OverlayAppearanceSettings.Load(saved);

        Assert.Equal("#00BFFF", loaded.FuriganaColor);
        Assert.Equal("#FF4444", loaded.PitchHighColor);
        Assert.Equal("#4488FF", loaded.PitchLowColor);
        Assert.Equal("#00BFFF", loaded.UnderlineColor);
        Assert.Equal("#88FF88", loaded.PitchHeibanColor);
    }

    [Fact]
    public Task Audited_light_and_dark_theme_tokens_and_controls_meet_wcag_contrast()
        => RunSta(() =>
        {
            var failures = new List<string>();
            var report = new List<string>();

            foreach (var theme in new[] { ApplicationTheme.Light, ApplicationTheme.Dark })
            {
                var dict = BuildThemeDictionary(theme);
                var baseBg = ResolveBrushColor(dict, "SolidBackgroundFillColorBaseBrush");
                var sheetBg = Blend(ResolveBrushColor(dict, "LayerFillColorDefaultBrush"), baseBg);
                var cardAltBg = Blend(ResolveBrushColor(dict, "LayerFillColorAltBrush"), sheetBg);

                var textPrimary = ResolveBrushColor(dict, "TextFillColorPrimaryBrush");
                var textSecondary = ResolveBrushColor(dict, "TextFillColorSecondaryBrush");
                var accentPrimary = theme == ApplicationTheme.Dark
                    ? ParseColor("#FFA8B4FF")
                    : ParseColor("#FF3A4BB8");
                var textOnAccent = theme == ApplicationTheme.Dark ? Colors.Black : Colors.White;
                var critical = ResolveBrushColor(dict, "SystemFillColorCriticalBrush");

                void Check(string label, Color fg, Color bg, double threshold)
                {
                    var composited = Blend(fg, bg);
                    var ratio = Contrast(composited, bg);
                    var status = ratio >= threshold ? "PASS" : "FAIL";
                    report.Add($"{theme,-5} | {label,-46} | {FormatHex(fg)} on {FormatHex(bg)} | {ratio,5:F2}:1 (min {threshold:F1}:1) | {status}");
                    if (ratio < threshold)
                    {
                        failures.Add($"{theme} {label}: {ratio:F2}:1 < {threshold:F1}:1 ({FormatHex(fg)} on {FormatHex(bg)})");
                    }
                }

                // Normal text (>= 4.5:1)
                Check("TextFillColorPrimary on Base", textPrimary, baseBg, MinimumTextContrast);
                Check("TextFillColorPrimary on Sheet", textPrimary, sheetBg, MinimumTextContrast);
                Check("TextFillColorPrimary on CardAlt", textPrimary, cardAltBg, MinimumTextContrast);
                Check("TextFillColorSecondary on Base", textSecondary, baseBg, MinimumTextContrast);
                Check("TextFillColorSecondary on Sheet", textSecondary, sheetBg, MinimumTextContrast);
                Check("TextFillColorSecondary on CardAlt", textSecondary, cardAltBg, MinimumTextContrast);
                Check("SettingsNavGroupHeader on Base", textSecondary, baseBg, MinimumTextContrast);
                Check("Description on Sheet", textSecondary, sheetBg, MinimumTextContrast);
                Check("Description on CardAlt", textSecondary, cardAltBg, MinimumTextContrast);
                Check("ModelStatus on CardAlt", textSecondary, cardAltBg, MinimumTextContrast);
                Check("AccentTextFillPrimary on Base", accentPrimary, baseBg, MinimumTextContrast);
                Check("AccentTextFillPrimary on Sheet", accentPrimary, sheetBg, MinimumTextContrast);
                Check("AccentTextFillPrimary on CardAlt", accentPrimary, cardAltBg, MinimumTextContrast);
                Check("Settings Required Badge", textOnAccent, accentPrimary, MinimumTextContrast);
                Check("Onboarding Required Badge", textOnAccent, accentPrimary, MinimumTextContrast);
                Check("SystemFillColorCritical on CardAlt", critical, cardAltBg, MinimumTextContrast);

                // Non-text UI glyphs and meaningful interactive borders (>= 3.0:1)
                Check("Mono Card Icon (Secondary) on CardAlt", textSecondary, cardAltBg, MinimumUiContrast);
                Check("ToggleSwitchFillOn on CardAlt", accentPrimary, cardAltBg, MinimumUiContrast);
                if (TryResolveBrushColor(dict, "ToggleSwitchStrokeOff", out var toggleOffStroke))
                    Check("ToggleSwitchStrokeOff on CardAlt", toggleOffStroke, cardAltBg, MinimumUiContrast);
                if (TryResolveBrushColor(dict, "ToggleSwitchKnobFillOff", out var toggleOffKnob))
                    Check("ToggleSwitchKnobFillOff on CardAlt", toggleOffKnob, cardAltBg, MinimumUiContrast);
                if (TryResolveBrushColor(dict, "SliderTrackValueFill", out var sliderFill))
                    Check("SliderTrackValueFill on CardAlt", sliderFill, cardAltBg, MinimumUiContrast);
                if (TryResolveBrushColor(dict, "SliderTrackFill", out var sliderTrack))
                    Check("SliderTrackFill on CardAlt", sliderTrack, cardAltBg, MinimumUiContrast);
                if (TryResolveBrushColor(dict, "ControlStrongStrokeColorDefaultBrush", out var strongStroke))
                    Check("ControlStrongStroke on CardAlt", strongStroke, cardAltBg, MinimumUiContrast);
                if (TryResolveBrushColor(dict, "ControlStrokeColorDefaultBrush", out var controlStroke))
                    Check("ControlStroke on CardAlt (info)", controlStroke, cardAltBg, 0);
            }

            foreach (var line in report)
            {
                output.WriteLine(line);
            }

            Assert.True(failures.Count == 0,
                $"WCAG contrast failures detected:{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
        });

    private static ResourceDictionary BuildThemeDictionary(ApplicationTheme theme)
    {
        var xaml = $"""
            <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                                xmlns:ui="http://schemas.lepo.co/wpfui/2022/xaml">
              <ResourceDictionary.MergedDictionaries>
                <ui:ThemesDictionary Theme="{theme}" />
                <ui:ControlsDictionary />
                <ResourceDictionary Source="/KotobaSenpai.Presentation.Wpf;component/Resources/FluentDesignTokens.xaml" />
              </ResourceDictionary.MergedDictionaries>
            </ResourceDictionary>
            """;
        return (ResourceDictionary)XamlReader.Parse(xaml);
    }

    private static Color ResolveBrushColor(ResourceDictionary dictionary, string key)
    {
        Assert.True(TryResolveBrushColor(dictionary, key, out var color), $"Missing SolidColorBrush resource '{key}'.");
        return color;
    }

    private static bool TryResolveBrushColor(ResourceDictionary dictionary, string key, out Color color)
    {
        if (dictionary[key] is SolidColorBrush brush)
        {
            color = Color.FromArgb((byte)Math.Round(brush.Color.A * brush.Opacity), brush.Color.R, brush.Color.G, brush.Color.B);
            return true;
        }

        color = default;
        return false;
    }

    private static Color ParseColor(string hex) => (Color)ColorConverter.ConvertFromString(hex);

    private static string FormatHex(Color color) => $"#{color.A:X2}{color.R:X2}{color.G:X2}{color.B:X2}";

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

    private static XDocument LoadXml(string relativePath) => XDocument.Load(FindSourcePath(relativePath));

    private static string FindSourcePath(string relativePath)
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, relativePath);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new FileNotFoundException("Repository source file was not found.", relativePath);
    }

    private static Task RunSta(Action action)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { action(); completion.SetResult(); }
            catch (Exception ex) { completion.SetException(ex); }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task.WaitAsync(TimeSpan.FromSeconds(30));
    }

    private sealed class MemorySettings : KotobaSenpai.TestSupport.SettingsStub
    {
        private readonly Dictionary<string, string?> _values = [];
        public override string? GetValue(string key) => _values.GetValueOrDefault(key);
        public override void SetValue(string key, string? value) => _values[key] = value;
    }
}
