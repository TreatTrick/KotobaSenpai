using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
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
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static readonly XNamespace Controls = "clr-namespace:KotobaSenpai.App.Controls";
    private static readonly XNamespace Ui = "http://schemas.lepo.co/wpfui/2022/xaml";

    private static readonly HashSet<string> AllowedEntityColorCards = new(StringComparer.Ordinal)
    {
        "CoreAssetCard",
        "SpeechVoicePackCard",
        "AnkiEnabledCard",
    };

    private static readonly HashSet<SymbolRegular> ForbiddenDownloadSymbols =
    [
        SymbolRegular.ArrowDownload24,
        SymbolRegular.ArrowSquareDown24,
        SymbolRegular.DocumentArrowDown24,
    ];

    [Fact]
    public Task Shortcut_action_converter_returns_unique_monochrome_secondary_symbol_icons() => RunSta(() =>
    {
        var converter = new ShortcutActionColorIconConverter();
        var seen = new HashSet<SymbolRegular>();

        foreach (var action in Enum.GetValues<ReadingAction>())
        {
            var icon = Assert.IsType<SymbolIcon>(converter.Convert(action, typeof(object), null, CultureInfo.InvariantCulture));
            Assert.True((int)icon.Symbol <= 0xFFFF,
                $"Symbol '{icon.Symbol}' (0x{(int)icon.Symbol:X}) for {action} exceeds BMP and renders corrupted in WPF-UI 4.3.0.");
            Assert.True(seen.Add(icon.Symbol), $"Duplicate shortcut action icon symbol '{icon.Symbol}' for {action}.");
            Assert.Equal(24, icon.FontSize);
            AssertUsesSecondaryForeground(icon);
        }

        var fallback = Assert.IsType<SymbolIcon>(converter.Convert(null, typeof(object), null, CultureInfo.InvariantCulture));
        Assert.True(seen.Add(fallback.Symbol), $"Fallback shortcut icon '{fallback.Symbol}' duplicates an action icon.");
        AssertUsesSecondaryForeground(fallback);
    });

    [Fact]
    public Task Overlay_color_key_converter_maps_semantic_unique_monochrome_symbol_icons() => RunSta(() =>
    {
        var converter = new OverlayColorKeyIconConverter();
        var expected = new Dictionary<string, SymbolRegular>(StringComparer.Ordinal)
        {
            [OverlayAppearanceSettings.FuriganaColorKey] = SymbolRegular.TextSuperscript24,
            [OverlayAppearanceSettings.PitchHighColorKey] = SymbolRegular.ArrowUp24,
            [OverlayAppearanceSettings.PitchLowColorKey] = SymbolRegular.ArrowDown24,
            [OverlayAppearanceSettings.PitchHeibanColorKey] = SymbolRegular.Subtract24,
            [OverlayAppearanceSettings.UnderlineColorKey] = SymbolRegular.TextUnderline24,
        };

        var seen = new HashSet<SymbolRegular>();
        foreach (var (key, expectedSymbol) in expected)
        {
            var icon = Assert.IsType<SymbolIcon>(converter.Convert(key, typeof(object), null, CultureInfo.InvariantCulture));
            Assert.Equal(expectedSymbol, icon.Symbol);
            Assert.True((int)icon.Symbol <= 0xFFFF,
                $"Symbol '{icon.Symbol}' (0x{(int)icon.Symbol:X}) for {key} exceeds BMP and renders corrupted in WPF-UI 4.3.0.");
            Assert.True(seen.Add(icon.Symbol), $"Duplicate overlay color key icon symbol '{icon.Symbol}' for {key}.");
            Assert.Equal(24, icon.FontSize);
            AssertUsesSecondaryForeground(icon);
        }

        var fallback = Assert.IsType<SymbolIcon>(converter.Convert("unknown", typeof(object), null, CultureInfo.InvariantCulture));
        Assert.True(seen.Add(fallback.Symbol), $"Fallback overlay icon '{fallback.Symbol}' duplicates a mapped color key icon.");
        AssertUsesSecondaryForeground(fallback);
    });

    [Fact]
    public Task Settings_page_and_model_settings_have_unique_card_icons_and_entity_only_color_icons() => RunSta(() =>
    {
        var seenSymbols = new HashSet<SymbolRegular>();
        var seenColorKeys = new HashSet<string>(StringComparer.Ordinal);
        var foundEntityCards = new HashSet<string>(StringComparer.Ordinal);

        foreach (var relativePath in new[] { "Views/SettingsPage.xaml", "Views/ModelSettingsView.xaml" })
        {
            var document = LoadAppXaml(relativePath);
            foreach (var card in document.Descendants(Controls + "SettingsCard"))
            {
                var cardName = (string?)card.Attribute(Xaml + "Name") ?? (string?)card.Attribute("Header") ?? "<unnamed>";
                var iconAttr = (string?)card.Attribute("Icon");

                if (iconAttr is not null && iconAttr.Contains("ColorIcon", StringComparison.Ordinal) && !iconAttr.Contains("Converter=", StringComparison.Ordinal))
                {
                    Assert.True(AllowedEntityColorCards.Contains(cardName),
                        $"{relativePath} card '{cardName}' must use a monochrome SymbolIcon instead of '{iconAttr}'.");
                    var colorKey = ExtractColorIconKey(iconAttr);
                    Assert.True(seenColorKeys.Add(colorKey),
                        $"Duplicate color icon key '{colorKey}' on card '{cardName}' in {relativePath}.");
                    foundEntityCards.Add(cardName);
                    continue;
                }

                if (iconAttr is not null && iconAttr.Contains("Converter=", StringComparison.Ordinal))
                {
                    continue;
                }

                Assert.False(AllowedEntityColorCards.Contains(cardName),
                    $"Entity card '{cardName}' in {relativePath} is expected to keep its Fluent color icon.");

                var symbolIcon = GetChildSymbolIcon(card, $"{relativePath}:{cardName}");
                var symbol = ParseSymbol(symbolIcon, $"{relativePath}:{cardName}");
                Assert.True(seenSymbols.Add(symbol),
                    $"Duplicate card icon symbol '{symbol}' on '{cardName}' in {relativePath}.");
                AssertSecondaryForegroundAttribute(symbolIcon, $"{relativePath}:{cardName}");
            }
        }

        Assert.Equal(AllowedEntityColorCards.Order(StringComparer.Ordinal), foundEntityCards.Order(StringComparer.Ordinal));

        var shortcutConverter = new ShortcutActionColorIconConverter();
        foreach (var action in Enum.GetValues<ReadingAction>())
        {
            var symbol = Assert.IsType<SymbolIcon>(shortcutConverter.Convert(action, typeof(object), null, CultureInfo.InvariantCulture)).Symbol;
            Assert.True(seenSymbols.Add(symbol), $"Shortcut action '{action}' icon '{symbol}' duplicates another card icon on SettingsPage.");
        }

        var overlayConverter = new OverlayColorKeyIconConverter();
        foreach (var key in new[]
        {
            OverlayAppearanceSettings.FuriganaColorKey,
            OverlayAppearanceSettings.PitchHighColorKey,
            OverlayAppearanceSettings.PitchLowColorKey,
            OverlayAppearanceSettings.PitchHeibanColorKey,
            OverlayAppearanceSettings.UnderlineColorKey,
        })
        {
            var symbol = Assert.IsType<SymbolIcon>(overlayConverter.Convert(key, typeof(object), null, CultureInfo.InvariantCulture)).Symbol;
            Assert.True(seenSymbols.Add(symbol), $"Overlay color key '{key}' icon '{symbol}' duplicates another card icon on SettingsPage.");
        }
    });

    [Fact]
    public void Annotation_appearance_and_ocr_vertical_model_follow_strict_monochrome_and_semantics()
    {
        var settings = LoadAppXaml("Views/SettingsPage.xaml");

        var ocrVertical = Assert.Single(settings.Descendants(Controls + "SettingsCard"),
            element => (string?)element.Attribute(Xaml + "Name") == "OcrVerticalModelCard");
        Assert.Null(ocrVertical.Attribute("Icon"));
        var ocrSymbolElement = GetChildSymbolIcon(ocrVertical, "OcrVerticalModelCard");
        var ocrSymbol = ParseSymbol(ocrSymbolElement, "OcrVerticalModelCard");
        Assert.DoesNotContain(ocrSymbol, ForbiddenDownloadSymbols);
        AssertSecondaryForegroundAttribute(ocrSymbolElement, "OcrVerticalModelCard");

        var heading = Assert.Single(settings.Descendants(XName.Get("TextBlock", "http://schemas.microsoft.com/winfx/2006/xaml/presentation")),
            element => (string?)element.Attribute(Xaml + "Name") == "OverlayAppearanceSectionHeading");
        var ankiHeading = Assert.Single(settings.Descendants(XName.Get("TextBlock", "http://schemas.microsoft.com/winfx/2006/xaml/presentation")),
            element => (string?)element.Attribute(Xaml + "Name") == "AnkiSectionHeading");

        var sectionCards = heading.ElementsAfterSelf()
            .TakeWhile(element => element != ankiHeading)
            .SelectMany(element => element.DescendantsAndSelf(Controls + "SettingsCard"))
            .ToList();

        Assert.True(sectionCards.Count >= 5, "Expected at least 5 SettingsCards in Annotation appearance section.");
        foreach (var card in sectionCards)
        {
            var cardName = (string?)card.Attribute(Xaml + "Name") ?? (string?)card.Attribute("Header") ?? "<unnamed>";
            var iconAttr = (string?)card.Attribute("Icon");
            if (iconAttr is not null)
            {
                Assert.Contains("OverlayColorKeyIcon", iconAttr, StringComparison.Ordinal);
                continue;
            }

            var symbolIcon = GetChildSymbolIcon(card, $"AnnotationAppearance:{cardName}");
            _ = ParseSymbol(symbolIcon, $"AnnotationAppearance:{cardName}");
            AssertSecondaryForegroundAttribute(symbolIcon, $"AnnotationAppearance:{cardName}");
        }
    }

    [Fact]
    public void Recognition_and_about_settings_cards_use_unique_monochrome_symbols()
    {
        foreach (var relativePath in new[] { "Views/RecognitionPage.xaml", "Views/AboutPage.xaml" })
        {
            var document = LoadAppXaml(relativePath);
            var seen = new HashSet<SymbolRegular>();
            foreach (var card in document.Descendants(Controls + "SettingsCard"))
            {
                var cardName = (string?)card.Attribute("Header") ?? "<unnamed>";
                Assert.Null(card.Attribute("Icon"));
                var symbolIcon = GetChildSymbolIcon(card, $"{relativePath}:{cardName}");
                var symbol = ParseSymbol(symbolIcon, $"{relativePath}:{cardName}");
                Assert.True(seen.Add(symbol), $"Duplicate card icon symbol '{symbol}' in {relativePath}.");
                AssertSecondaryForegroundAttribute(symbolIcon, $"{relativePath}:{cardName}");
            }
        }
    }

    [Fact]
    public void All_primary_buttons_use_no_icon_or_monochrome_symbol_icon()
    {
        var sourceRoot = FindSourceRoot();
        var xamlFiles = Directory.GetFiles(Path.Combine(sourceRoot, "KotobaSenpai.App"), "*.xaml", SearchOption.AllDirectories)
            .Concat(Directory.GetFiles(Path.Combine(sourceRoot, "KotobaSenpai.Presentation.Wpf"), "*.xaml", SearchOption.AllDirectories));

        var foundDownloadButton = false;
        foreach (var file in xamlFiles)
        {
            var document = XDocument.Load(file);
            foreach (var button in document.Descendants(Ui + "Button")
                         .Where(element => string.Equals((string?)element.Attribute("Appearance"), "Primary", StringComparison.Ordinal)))
            {
                var buttonName = (string?)button.Attribute(Xaml + "Name") ?? "<unnamed>";
                var iconAttr = (string?)button.Attribute("Icon");
                if (iconAttr is not null)
                {
                    Assert.DoesNotContain("ColorIcon", iconAttr, StringComparison.Ordinal);
                    Assert.DoesNotContain("ImageIcon", iconAttr, StringComparison.Ordinal);
                    Assert.StartsWith("{ui:SymbolIcon ", iconAttr, StringComparison.Ordinal);
                }

                var iconProperty = button.Element(Ui + "Button.Icon");
                if (iconProperty is not null)
                {
                    Assert.Empty(iconProperty.Descendants(Ui + "ImageIcon"));
                    Assert.Empty(iconProperty.Descendants(XName.Get("Image", "http://schemas.microsoft.com/winfx/2006/xaml/presentation")));
                }

                if (buttonName == "DownloadUpdateButton")
                {
                    foundDownloadButton = true;
                    Assert.Equal("{ui:SymbolIcon ArrowDownload24}", iconAttr);
                    Assert.Null(iconProperty);
                }
            }
        }

        Assert.True(foundDownloadButton, "DownloadUpdateButton was not found.");
    }

    private static void AssertUsesSecondaryForeground(SymbolIcon icon)
    {
        var sentinel = new SolidColorBrush(Colors.Magenta);
        sentinel.Freeze();
        icon.Resources["TextFillColorSecondaryBrush"] = sentinel;
        Assert.Same(sentinel, icon.Foreground);
    }

    private static XElement GetChildSymbolIcon(XElement card, string context)
    {
        var iconElement = card.Element(Controls + "SettingsCard.Icon");
        Assert.True(iconElement is not null, $"Missing SettingsCard.Icon element on {context}.");
        var symbolIcon = iconElement.Element(Ui + "SymbolIcon");
        Assert.True(symbolIcon is not null, $"Expected ui:SymbolIcon inside SettingsCard.Icon on {context}.");
        return symbolIcon;
    }

    private static SymbolRegular ParseSymbol(XElement symbolIcon, string context)
    {
        var raw = (string?)symbolIcon.Attribute("Symbol");
        var parsed = Enum.TryParse<SymbolRegular>(raw, out var symbol);
        Assert.True(!string.IsNullOrWhiteSpace(raw) && parsed,
            $"Invalid or missing Symbol attribute '{raw}' on {context}.");
        Assert.True((int)symbol <= 0xFFFF,
            $"Symbol '{symbol}' (0x{(int)symbol:X}) on {context} exceeds BMP and renders corrupted in WPF-UI 4.3.0.");
        return symbol;
    }

    private static void AssertSecondaryForegroundAttribute(XElement symbolIcon, string context)
    {
        Assert.Equal("{DynamicResource TextFillColorSecondaryBrush}", (string?)symbolIcon.Attribute("Foreground"));
        Assert.True(symbolIcon.Attribute("FontSize") is null or { Value: "24" },
            $"Unexpected FontSize on {context}.");
    }

    private static string ExtractColorIconKey(string markup)
    {
        var match = Regex.Match(markup.Trim(), @"^\{controls:ColorIcon\s+([^}\s]+)\}$");
        Assert.True(match.Success, $"Unexpected ColorIcon markup extension format: '{markup}'.");
        return match.Groups[1].Value;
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
