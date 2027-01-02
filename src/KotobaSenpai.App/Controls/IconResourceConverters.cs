using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using KotobaSenpai.App.Reading;
using KotobaSenpai.Core.Settings;
using Wpf.Ui.Controls;

namespace KotobaSenpai.App.Controls;

/// <summary>Maps a reading shortcut action to its corresponding monochrome Fluent symbol icon.</summary>
public sealed class ShortcutActionColorIconConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var symbol = value is ReadingAction action
            ? action switch
            {
                ReadingAction.Recognize => SymbolRegular.ScanText24,
                ReadingAction.ToggleAutomatic => SymbolRegular.ArrowSync24,
                ReadingAction.Stop => SymbolRegular.ImageOff24,
                ReadingAction.ToggleVisibility => SymbolRegular.ContentView24,
                ReadingAction.SelectRegion => SymbolRegular.SearchVisual24,
                _ => SymbolRegular.Options24,
            }
            : SymbolRegular.Options24;

        return CreateIcon(symbol);
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException("Shortcut action icon conversion is one-way.");

    internal static SymbolIcon CreateIcon(SymbolRegular symbol)
    {
        var icon = new SymbolIcon
        {
            Symbol = symbol,
            FontSize = 24,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        icon.SetResourceReference(Control.ForegroundProperty, "TextFillColorSecondaryBrush");
        return icon;
    }
}

/// <summary>Maps an overlay appearance color setting key to its corresponding monochrome Fluent symbol icon.</summary>
public sealed class OverlayColorKeyIconConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var symbol = value is string settingKey
            ? settingKey switch
            {
                OverlayAppearanceSettings.FuriganaColorKey => SymbolRegular.TextSuperscript24,
                OverlayAppearanceSettings.PitchHighColorKey => SymbolRegular.ArrowUp24,
                OverlayAppearanceSettings.PitchLowColorKey => SymbolRegular.ArrowDown24,
                OverlayAppearanceSettings.PitchHeibanColorKey => SymbolRegular.Subtract24,
                OverlayAppearanceSettings.UnderlineColorKey => SymbolRegular.TextUnderline24,
                _ => SymbolRegular.PaintBrush24,
            }
            : SymbolRegular.PaintBrush24;

        return ShortcutActionColorIconConverter.CreateIcon(symbol);
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException("Overlay color key icon conversion is one-way.");
}

/// <summary>Shows a visual element only when the bound string contains non-whitespace characters.</summary>
public sealed class NonEmptyStringToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is string text && !string.IsNullOrWhiteSpace(text)
            ? Visibility.Visible
            : Visibility.Collapsed;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException("Non-empty string visibility conversion is one-way.");
}
