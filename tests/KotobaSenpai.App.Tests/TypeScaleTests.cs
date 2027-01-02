using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using System.Xml.Linq;
using Wpf.Ui.Appearance;

namespace KotobaSenpai.App.Tests;

/// <summary>Verifies P4 type-scale tokens, heading styles, and middle-nav group header contrast.</summary>
public sealed class TypeScaleTests
{
    private const double MinimumContrast = 4.5;
    private const string ExpectedDisplayFontFamily = "Segoe UI Variable Display, Segoe UI, Microsoft YaHei UI";
    private const string ExpectedBodyFontFamily = "Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI, Yu Gothic UI";
    private const string ExpectedJapaneseFontFamily = "Yu Gothic UI, Meiryo UI, Yu Gothic, Meiryo";

    private static readonly XNamespace Presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static readonly XNamespace SystemNs = "clr-namespace:System;assembly=System.Runtime";

    [Fact]
    public void Design_tokens_define_display_font_and_emphasis_line_height_without_altering_existing_fonts()
    {
        var root = LoadXml("src/KotobaSenpai.Presentation.Wpf/Resources/FluentDesignTokens.xaml").Root!;

        var fonts = root.Elements(Presentation + "FontFamily")
            .ToDictionary(el => (string)el.Attribute(Xaml + "Key")!, el => el.Value.Trim());
        var doubles = root.Elements(SystemNs + "Double")
            .ToDictionary(el => (string)el.Attribute(Xaml + "Key")!, el => el.Value.Trim());

        Assert.Equal(ExpectedDisplayFontFamily, fonts["FluentDisplayFontFamily"]);
        Assert.Equal(ExpectedBodyFontFamily, fonts["FluentFontFamily"]);
        Assert.Equal(ExpectedJapaneseFontFamily, fonts["JapaneseFontFamily"]);
        Assert.Equal("16", doubles["FluentEmphasisFontSize"]);
        Assert.Equal("24", doubles["FluentEmphasisLineHeight"]);
    }

    [Fact]
    public void Page_title_and_section_title_styles_and_primary_pages_follow_the_type_scale()
    {
        var styles = LoadXml("src/KotobaSenpai.App/Themes/SettingsStyles.xaml").Root!
            .Elements(Presentation + "Style")
            .Where(el => el.Attribute(Xaml + "Key") is not null)
            .ToDictionary(el => (string)el.Attribute(Xaml + "Key")!);

        var pageTitleSetters = GetSetters(styles["PageTitle"]);
        Assert.Equal("{DynamicResource FluentDisplayFontFamily}", pageTitleSetters["FontFamily"]);
        Assert.Equal("{StaticResource FluentTitleFontSize}", pageTitleSetters["FontSize"]);
        Assert.Equal("{StaticResource FluentTitleLineHeight}", pageTitleSetters["LineHeight"]);
        Assert.Equal("SemiBold", pageTitleSetters["FontWeight"]);

        var sectionTitleSetters = GetSetters(styles["SectionTitle"]);
        Assert.Equal("{StaticResource FluentEmphasisFontSize}", sectionTitleSetters["FontSize"]);
        Assert.Equal("{StaticResource FluentEmphasisLineHeight}", sectionTitleSetters["LineHeight"]);
        Assert.Equal("SemiBold", sectionTitleSetters["FontWeight"]);

        foreach (var path in new[]
        {
            "src/KotobaSenpai.App/Views/RecognitionPage.xaml",
            "src/KotobaSenpai.App/Views/SettingsPage.xaml",
            "src/KotobaSenpai.App/Views/AboutPage.xaml",
        })
        {
            var title = LoadXml(path).Descendants(Presentation + "TextBlock")
                .Single(el => (string?)el.Attribute("Style") == "{StaticResource PageTitle}");
            Assert.Null(title.Attribute("FontFamily"));
            Assert.Null(title.Attribute("FontSize"));
            Assert.Null(title.Attribute("LineHeight"));
            Assert.Null(title.Attribute("FontWeight"));
        }

        var heroTitle = LoadXml("src/KotobaSenpai.App/Views/AboutPage.xaml")
            .Descendants(Presentation + "TextBlock")
            .Single(el => (string?)el.Attribute("Text") == "KotobaSenpai");
        Assert.Equal("{DynamicResource FluentDisplayFontFamily}", (string?)heroTitle.Attribute("FontFamily"));
        Assert.Equal("{StaticResource FluentTitleFontSize}", (string?)heroTitle.Attribute("FontSize"));
        Assert.Equal("SemiBold", (string?)heroTitle.Attribute("FontWeight"));

        var phrasePopup = File.ReadAllText(FindSourcePath("src/KotobaSenpai.Presentation.Wpf/Overlay/PhrasePopup.xaml"));
        Assert.DoesNotContain("FluentDisplayFontFamily", phrasePopup, StringComparison.Ordinal);
    }

    [Fact]
    public void Settings_nav_group_header_style_removes_opacity_override_and_uses_secondary_text_brush()
    {
        var style = LoadXml("src/KotobaSenpai.App/Views/SettingsPage.xaml")
            .Descendants(Presentation + "Style")
            .Single(el => (string?)el.Attribute(Xaml + "Key") == "SettingsNavGroupHeader");
        var setters = GetSetters(style);

        Assert.False(setters.ContainsKey("Opacity"), "SettingsNavGroupHeader must render at full opacity.");
        Assert.Equal("{DynamicResource TextFillColorSecondaryBrush}", setters["Foreground"]);
    }

    [Fact]
    public Task Resolved_styles_apply_display_font_section_scale_and_full_contrast_nav_headers_in_both_themes()
        => RunSta(() =>
        {
            foreach (var theme in new[] { ApplicationTheme.Light, ApplicationTheme.Dark })
            {
                var host = ParseThemedHost(theme);
                var pageTitle = new TextBlock
                {
                    Text = "Settings",
                    Style = (Style)host.FindResource("PageTitle"),
                };
                var sectionTitle = new TextBlock
                {
                    Text = "Language model",
                    Style = (Style)host.FindResource("SectionTitle"),
                };
                var navHeader = new TextBlock
                {
                    Text = "Core",
                    Style = (Style)host.FindResource("SettingsNavGroupHeader"),
                };

                var stack = new StackPanel();
                stack.Children.Add(pageTitle);
                stack.Children.Add(sectionTitle);
                stack.Children.Add(navHeader);
                host.Child = stack;

                host.Measure(new Size(800, 400));
                host.Arrange(new Rect(0, 0, 800, 400));

                Assert.Equal(ExpectedDisplayFontFamily, pageTitle.FontFamily.Source);
                Assert.Equal(28, pageTitle.FontSize);
                Assert.Equal(36, pageTitle.LineHeight);
                Assert.Equal(FontWeights.SemiBold, pageTitle.FontWeight);

                Assert.Equal(16, sectionTitle.FontSize);
                Assert.Equal(24, sectionTitle.LineHeight);
                Assert.Equal(FontWeights.SemiBold, sectionTitle.FontWeight);
                Assert.True(sectionTitle.FontSize > (double)host.FindResource("FluentBodyFontSize"));

                Assert.Equal(1.0, navHeader.Opacity);
                var expectedForeground = Assert.IsAssignableFrom<SolidColorBrush>(host.FindResource("TextFillColorSecondaryBrush"));
                var actualForeground = Assert.IsAssignableFrom<SolidColorBrush>(navHeader.Foreground);
                Assert.Equal(GetEffectiveColor(expectedForeground), GetEffectiveColor(actualForeground));

                var backgroundBrush = Assert.IsAssignableFrom<SolidColorBrush>(host.FindResource("SolidBackgroundFillColorBaseBrush"));
                var backgroundColor = GetEffectiveColor(backgroundBrush);
                var compositedForeground = Blend(GetEffectiveColor(actualForeground), backgroundColor);
                var ratio = Contrast(compositedForeground, backgroundColor);
                Assert.True(ratio >= MinimumContrast,
                    $"{theme} SettingsNavGroupHeader contrast is {ratio:F2}:1, below {MinimumContrast}:1.");
            }
        });

    private static Border ParseThemedHost(ApplicationTheme theme)
    {
        var settingsStyles = LoadXml("src/KotobaSenpai.App/Themes/SettingsStyles.xaml").Root!
            .Elements(Presentation + "Style")
            .Where(el => (string?)el.Attribute(Xaml + "Key") is "PageTitle" or "SectionTitle")
            .Select(el => el.ToString(SaveOptions.DisableFormatting));
        var navHeaderStyle = LoadXml("src/KotobaSenpai.App/Views/SettingsPage.xaml")
            .Descendants(Presentation + "Style")
            .Single(el => (string?)el.Attribute(Xaml + "Key") == "SettingsNavGroupHeader")
            .ToString(SaveOptions.DisableFormatting);

        var wrapperXaml = $"""
            <Border xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    xmlns:ui="http://schemas.lepo.co/wpfui/2022/xaml">
              <Border.Resources>
                <ResourceDictionary>
                  <ResourceDictionary.MergedDictionaries>
                    <ui:ThemesDictionary Theme="{theme}" />
                    <ui:ControlsDictionary />
                    <ResourceDictionary Source="/KotobaSenpai.Presentation.Wpf;component/Resources/FluentDesignTokens.xaml" />
                  </ResourceDictionary.MergedDictionaries>
                  {string.Join(Environment.NewLine, settingsStyles)}
                  {navHeaderStyle}
                </ResourceDictionary>
              </Border.Resources>
            </Border>
            """;

        return (Border)XamlReader.Parse(wrapperXaml);
    }

    private static Dictionary<string, string> GetSetters(XElement style)
        => style.Elements(Presentation + "Setter")
            .ToDictionary(el => (string)el.Attribute("Property")!, el => (string)el.Attribute("Value")!);

    private static Color GetEffectiveColor(SolidColorBrush brush)
        => Color.FromArgb((byte)Math.Round(brush.Color.A * brush.Opacity), brush.Color.R, brush.Color.G, brush.Color.B);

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
}
