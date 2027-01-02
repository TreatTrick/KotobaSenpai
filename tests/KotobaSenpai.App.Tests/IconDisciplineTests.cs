using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using System.Xml.Linq;
using KotobaSenpai.App.Controls;
using KotobaSenpai.App.Reading;
using KotobaSenpai.Core.Settings;
using Wpf.Ui.Controls;

namespace KotobaSenpai.App.Tests;

public sealed class IconDisciplineTests
{
    private static readonly XNamespace Presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static readonly XNamespace Controls = "clr-namespace:KotobaSenpai.App.Controls";
    private static readonly XNamespace Ui = "http://schemas.lepo.co/wpfui/2022/xaml";

    private static readonly string[] ExpectedOverlayKeys =
    [
        "SpeakerColorIcon",
        "AddCircleColorIcon",
        "DismissCircleColorIcon",
        "SlideTextSparkleColorIcon",
        "ErrorCircleColorIcon",
    ];

    [Fact]
    public Task Shortcut_action_converter_returns_unique_color_image_icons() => RunSta(() =>
    {
        var (dictionary, keyByImage) = LoadColorIconDictionary();
        var converter = new ShortcutActionColorIconConverter();
        var seenKeys = new HashSet<string>(StringComparer.Ordinal);

        foreach (var action in Enum.GetValues<ReadingAction>())
        {
            var icon = Assert.IsType<ImageIcon>(converter.Convert(action, typeof(object), null, CultureInfo.InvariantCulture));
            Assert.Equal(24, icon.Width);
            Assert.Equal(24, icon.Height);
            var key = ResolveResourceKey(icon, dictionary, keyByImage, $"ReadingAction.{action}");
            Assert.True(seenKeys.Add(key), $"Duplicate shortcut action color icon key '{key}' for {action}.");
        }

        var fallback = Assert.IsType<ImageIcon>(converter.Convert(null, typeof(object), null, CultureInfo.InvariantCulture));
        Assert.Equal(24, fallback.Width);
        Assert.Equal(24, fallback.Height);
        var fallbackKey = ResolveResourceKey(fallback, dictionary, keyByImage, "ReadingAction.<fallback>");
        Assert.True(seenKeys.Add(fallbackKey), $"Fallback shortcut icon key '{fallbackKey}' duplicates an action icon.");
    });

    [Fact]
    public Task Overlay_color_key_converter_maps_semantic_unique_color_image_icons() => RunSta(() =>
    {
        var (dictionary, keyByImage) = LoadColorIconDictionary();
        var converter = new OverlayColorKeyIconConverter();
        var expected = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [OverlayAppearanceSettings.FuriganaColorKey] = "TextEditStyleColorIcon",
            [OverlayAppearanceSettings.PitchHighColorKey] = "ArrowTrendingLinesColorIcon",
            [OverlayAppearanceSettings.PitchLowColorKey] = "DataLineColorIcon",
            [OverlayAppearanceSettings.PitchHeibanColorKey] = "ListBarColorIcon",
            [OverlayAppearanceSettings.UnderlineColorKey] = "EditColorIcon",
        };

        var seenKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (colorSettingKey, expectedResourceKey) in expected)
        {
            var icon = Assert.IsType<ImageIcon>(converter.Convert(colorSettingKey, typeof(object), null, CultureInfo.InvariantCulture));
            Assert.Equal(24, icon.Width);
            Assert.Equal(24, icon.Height);
            var actualKey = ResolveResourceKey(icon, dictionary, keyByImage, colorSettingKey);
            Assert.Equal(expectedResourceKey, actualKey);
            Assert.True(seenKeys.Add(actualKey), $"Duplicate overlay color icon key '{actualKey}' for {colorSettingKey}.");
        }

        var fallback = Assert.IsType<ImageIcon>(converter.Convert("unknown", typeof(object), null, CultureInfo.InvariantCulture));
        Assert.Equal(24, fallback.Width);
        Assert.Equal(24, fallback.Height);
        var fallbackKey = ResolveResourceKey(fallback, dictionary, keyByImage, "overlay.<fallback>");
        Assert.Equal("PaintBrushColorIcon", fallbackKey);
        Assert.True(seenKeys.Add(fallbackKey), $"Fallback overlay icon key '{fallbackKey}' duplicates a mapped color key icon.");
    });

    [Fact]
    public Task Settings_page_and_model_settings_have_unique_color_card_icons() => RunSta(() =>
    {
        var (dictionary, keyByImage) = LoadColorIconDictionary();
        var seenColorKeys = new HashSet<string>(StringComparer.Ordinal);

        foreach (var relativePath in new[] { "Views/SettingsPage.xaml", "Views/ModelSettingsView.xaml" })
        {
            var document = LoadAppXaml(relativePath);
            foreach (var card in document.Descendants(Controls + "SettingsCard"))
            {
                var cardName = (string?)card.Attribute(Xaml + "Name") ?? (string?)card.Attribute("Header") ?? "<unnamed>";
                Assert.Null(card.Element(Controls + "SettingsCard.Icon"));

                var iconAttr = (string?)card.Attribute("Icon");
                Assert.True(!string.IsNullOrWhiteSpace(iconAttr), $"SettingsCard '{cardName}' in {relativePath} must specify an Icon.");

                if (iconAttr.Contains("Converter=", StringComparison.Ordinal))
                {
                    Assert.True(
                        iconAttr.Contains("ShortcutActionColorIcon", StringComparison.Ordinal)
                        || iconAttr.Contains("OverlayColorKeyIcon", StringComparison.Ordinal),
                        $"Unexpected icon converter '{iconAttr}' on '{cardName}' in {relativePath}.");
                    continue;
                }

                var colorKey = ExtractColorIconKey(iconAttr);
                AssertColorIconKeyExists(dictionary, colorKey, $"{relativePath}:{cardName}");
                Assert.True(seenColorKeys.Add(colorKey),
                    $"Duplicate color icon key '{colorKey}' on card '{cardName}' in {relativePath}.");
            }
        }

        var shortcutConverter = new ShortcutActionColorIconConverter();
        foreach (var action in Enum.GetValues<ReadingAction>())
        {
            var icon = Assert.IsType<ImageIcon>(shortcutConverter.Convert(action, typeof(object), null, CultureInfo.InvariantCulture));
            var key = ResolveResourceKey(icon, dictionary, keyByImage, $"ReadingAction.{action}");
            Assert.True(seenColorKeys.Add(key), $"Shortcut action '{action}' icon '{key}' duplicates another card icon on SettingsPage.");
        }

        var overlayConverter = new OverlayColorKeyIconConverter();
        foreach (var settingKey in new[]
        {
            OverlayAppearanceSettings.FuriganaColorKey,
            OverlayAppearanceSettings.PitchHighColorKey,
            OverlayAppearanceSettings.PitchLowColorKey,
            OverlayAppearanceSettings.PitchHeibanColorKey,
            OverlayAppearanceSettings.UnderlineColorKey,
        })
        {
            var icon = Assert.IsType<ImageIcon>(overlayConverter.Convert(settingKey, typeof(object), null, CultureInfo.InvariantCulture));
            var key = ResolveResourceKey(icon, dictionary, keyByImage, settingKey);
            Assert.True(seenColorKeys.Add(key), $"Overlay color key '{settingKey}' icon '{key}' duplicates another card icon on SettingsPage.");
        }
    });

    [Fact]
    public Task Annotation_appearance_and_ocr_vertical_model_use_color_icons() => RunSta(() =>
    {
        var (dictionary, _) = LoadColorIconDictionary();
        var settings = LoadAppXaml("Views/SettingsPage.xaml");

        var ocrVertical = Assert.Single(settings.Descendants(Controls + "SettingsCard"),
            element => (string?)element.Attribute(Xaml + "Name") == "OcrVerticalModelCard");
        Assert.Null(ocrVertical.Element(Controls + "SettingsCard.Icon"));
        var ocrIconKey = ExtractColorIconKey((string?)ocrVertical.Attribute("Icon") ?? string.Empty);
        AssertColorIconKeyExists(dictionary, ocrIconKey, "OcrVerticalModelCard");

        var heading = Assert.Single(settings.Descendants(Presentation + "TextBlock"),
            element => (string?)element.Attribute(Xaml + "Name") == "OverlayAppearanceSectionHeading");
        var ankiHeading = Assert.Single(settings.Descendants(Presentation + "TextBlock"),
            element => (string?)element.Attribute(Xaml + "Name") == "AnkiSectionHeading");

        var sectionCards = heading.ElementsAfterSelf()
            .TakeWhile(element => element != ankiHeading)
            .SelectMany(element => element.DescendantsAndSelf(Controls + "SettingsCard"))
            .ToList();

        Assert.True(sectionCards.Count >= 5, "Expected at least 5 SettingsCards in Annotation appearance section.");
        foreach (var card in sectionCards)
        {
            var cardName = (string?)card.Attribute(Xaml + "Name") ?? (string?)card.Attribute("Header") ?? "<unnamed>";
            Assert.Null(card.Element(Controls + "SettingsCard.Icon"));
            var iconAttr = (string?)card.Attribute("Icon");
            Assert.True(!string.IsNullOrWhiteSpace(iconAttr), $"Annotation appearance card '{cardName}' must specify an Icon.");
            if (iconAttr.Contains("Converter=", StringComparison.Ordinal))
            {
                Assert.Contains("OverlayColorKeyIcon", iconAttr, StringComparison.Ordinal);
                continue;
            }

            var colorKey = ExtractColorIconKey(iconAttr);
            AssertColorIconKeyExists(dictionary, colorKey, $"AnnotationAppearance:{cardName}");
        }
    });

    [Fact]
    public Task Recognition_and_about_settings_cards_use_unique_color_icons() => RunSta(() =>
    {
        var (dictionary, _) = LoadColorIconDictionary();

        foreach (var relativePath in new[] { "Views/RecognitionPage.xaml", "Views/AboutPage.xaml" })
        {
            var document = LoadAppXaml(relativePath);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var card in document.Descendants(Controls + "SettingsCard"))
            {
                var cardName = (string?)card.Attribute(Xaml + "Name") ?? (string?)card.Attribute("Header") ?? "<unnamed>";
                Assert.Null(card.Element(Controls + "SettingsCard.Icon"));
                var colorKey = ExtractColorIconKey((string?)card.Attribute("Icon") ?? string.Empty);
                AssertColorIconKeyExists(dictionary, colorKey, $"{relativePath}:{cardName}");
                Assert.True(seen.Add(colorKey), $"Duplicate card color icon key '{colorKey}' in {relativePath}.");
            }
        }
    });

    [Fact]
    public void Target_window_card_has_no_icon()
    {
        var document = LoadAppXaml("Views/TargetSelectionView.xaml");
        var targetCard = Assert.Single(document.Descendants(Controls + "SettingsCard"),
            element => (string?)element.Attribute(Xaml + "Name") == "TargetWindowCard");
        Assert.Null(targetCard.Attribute("Icon"));
        Assert.Null(targetCard.Element(Controls + "SettingsCard.Icon"));
    }

    [Fact]
    public Task All_buttons_with_icons_use_color_icons_and_no_monochrome_symbol_icons_remain() => RunSta(() =>
    {
        var (dictionary, _) = LoadColorIconDictionary();
        var appRoot = Path.Combine(FindSourceRoot(), "KotobaSenpai.App");
        var xamlFiles = Directory.GetFiles(appRoot, "*.xaml", SearchOption.AllDirectories);

        var foundDownloadButton = false;
        foreach (var file in xamlFiles)
        {
            var relative = Path.GetRelativePath(appRoot, file).Replace('\\', '/');
            var document = XDocument.Load(file);

            var symbolIcons = document.Descendants(Ui + "SymbolIcon").ToList();
            if (string.Equals(relative, "Controls/OverlayColorPicker.xaml", StringComparison.OrdinalIgnoreCase))
            {
                var caret = Assert.Single(symbolIcons);
                Assert.Equal("ChevronDown24", (string?)caret.Attribute("Symbol"));
            }
            else
            {
                Assert.True(symbolIcons.Count == 0,
                    $"Unexpected monochrome ui:SymbolIcon in src/KotobaSenpai.App/{relative} ({symbolIcons.Count} found).");
            }

            foreach (var button in document.Descendants(Ui + "Button"))
            {
                var buttonName = (string?)button.Attribute(Xaml + "Name") ?? "<unnamed>";
                var iconAttr = (string?)button.Attribute("Icon");
                if (iconAttr is not null)
                {
                    Assert.DoesNotContain("SymbolIcon", iconAttr, StringComparison.Ordinal);
                    var key = ExtractColorIconKey(iconAttr);
                    AssertColorIconKeyExists(dictionary, key, $"{relative}:{buttonName}");
                }

                var iconProperty = button.Element(Ui + "Button.Icon");
                if (iconProperty is not null)
                {
                    Assert.Empty(iconProperty.Descendants(Ui + "SymbolIcon"));
                    Assert.True(
                        iconProperty.Descendants(Presentation + "Image").Any()
                        || iconProperty.Descendants(Ui + "ImageIcon").Any(),
                        $"Button '{buttonName}' in {relative} must use an Image or ImageIcon inside ui:Button.Icon.");
                }

                if (buttonName == "DownloadUpdateButton")
                {
                    foundDownloadButton = true;
                    Assert.Equal("ArrowSquareDownColorIcon", ExtractColorIconKey(iconAttr ?? string.Empty));
                    Assert.Null(iconProperty);
                }
            }
        }

        Assert.True(foundDownloadButton, "DownloadUpdateButton was not found.");
    });

    [Fact]
    public Task Fluent_color_icon_catalog_contains_expected_frozen_drawing_images() => RunSta(() =>
    {
        var (dictionary, _) = LoadColorIconDictionary();
        Assert.True(dictionary.Keys.Count >= 80,
            $"Expected at least 80 Fluent color icons, found {dictionary.Keys.Count}.");
        Assert.False(dictionary.Contains("UpdateAvailableColorIcon"),
            "UpdateAvailableColorIcon must not be present in FluentColorIcons.xaml.");

        foreach (var key in dictionary.Keys)
        {
            var image = Assert.IsType<DrawingImage>(dictionary[key]);
            Assert.True(image.IsFrozen, $"Color icon '{key}' must be frozen.");
            var group = Assert.IsType<DrawingGroup>(image.Drawing);
            Assert.True(group.Children.Count >= 2, $"Color icon '{key}' must contain drawing geometry beyond the transparent viewport.");
        }

        var overlayDictionary = LoadDictionaryFile(
            Path.Combine(FindSourceRoot(), "KotobaSenpai.Presentation.Wpf", "Resources", "FluentOverlayColorIcons.xaml"));
        Assert.Equal(ExpectedOverlayKeys.Length, overlayDictionary.Keys.Count);
        foreach (var key in ExpectedOverlayKeys)
        {
            Assert.True(overlayDictionary.Contains(key), $"Missing overlay color icon '{key}'.");
            var image = Assert.IsType<DrawingImage>(overlayDictionary[key]);
            Assert.True(image.IsFrozen, $"Overlay color icon '{key}' must be frozen.");
            var group = Assert.IsType<DrawingGroup>(image.Drawing);
            Assert.True(group.Children.Count >= 2, $"Overlay color icon '{key}' must contain drawing geometry beyond the transparent viewport.");
        }
    });

    private static string ResolveResourceKey(
        ImageIcon icon,
        ResourceDictionary dictionary,
        Dictionary<DrawingImage, string> keyByImage,
        string context)
    {
        icon.Resources.MergedDictionaries.Add(dictionary);
        var image = Assert.IsType<DrawingImage>(icon.Source);
        Assert.True(image.IsFrozen, $"Resolved DrawingImage for {context} must be frozen.");
        Assert.True(keyByImage.TryGetValue(image, out var key),
            $"Resolved DrawingImage for {context} does not originate from FluentColorIcons.xaml.");
        return key;
    }

    private static void AssertColorIconKeyExists(ResourceDictionary dictionary, string key, string context)
    {
        Assert.True(dictionary.Contains(key), $"Color icon key '{key}' used by {context} does not exist in FluentColorIcons.xaml.");
        var image = Assert.IsType<DrawingImage>(dictionary[key]);
        Assert.True(image.IsFrozen, $"Color icon '{key}' used by {context} must be frozen.");
    }

    private static string ExtractColorIconKey(string markup)
    {
        var match = Regex.Match(markup.Trim(), @"^\{controls:ColorIcon\s+([^},\s]+)(?:\s*,\s*Size\s*=\s*\d+(?:\.\d+)?)?\}$");
        Assert.True(match.Success, $"Unexpected ColorIcon markup extension format: '{markup}'.");
        return match.Groups[1].Value;
    }

    private static (ResourceDictionary Dictionary, Dictionary<DrawingImage, string> KeyByImage) LoadColorIconDictionary()
    {
        var path = Path.Combine(FindSourceRoot(), "KotobaSenpai.App", "Themes", "FluentColorIcons.xaml");
        var dictionary = LoadDictionaryFile(path);
        var keyByImage = new Dictionary<DrawingImage, string>();
        foreach (var key in dictionary.Keys)
        {
            if (dictionary[key] is DrawingImage image && key is string name)
            {
                keyByImage[image] = name;
            }
        }

        return (dictionary, keyByImage);
    }

    private static ResourceDictionary LoadDictionaryFile(string path)
    {
        using var stream = File.OpenRead(path);
        return Assert.IsType<ResourceDictionary>(XamlReader.Load(stream));
    }

    private static XDocument LoadAppXaml(string relativePath)
    {
        var path = Path.Combine(FindSourceRoot(), "KotobaSenpai.App", relativePath.Replace('/', Path.DirectorySeparatorChar));
        return XDocument.Load(path);
    }

    private static string FindSourceRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            var candidate = Path.Combine(current.FullName, "src");
            if (Directory.Exists(Path.Combine(candidate, "KotobaSenpai.App")))
            {
                return candidate;
            }

            current = current.Parent;
        }

        throw new DirectoryNotFoundException("Repository src directory was not found from test base directory.");
    }

    private static Task RunSta(Action action)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { action(); completion.SetResult(); }
            catch (Exception exception) { completion.SetException(exception); }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }
}
