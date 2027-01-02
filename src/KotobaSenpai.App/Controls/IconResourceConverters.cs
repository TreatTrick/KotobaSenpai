using System.Globalization;
using System.Windows;
using System.Windows.Data;
using KotobaSenpai.App.Reading;
using KotobaSenpai.Core.Settings;
using Wpf.Ui.Controls;

namespace KotobaSenpai.App.Controls;

/// <summary>Maps a reading shortcut action to its corresponding full-color Fluent icon.</summary>
public sealed class ShortcutActionColorIconConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var resourceKey = value is ReadingAction action
            ? action switch
            {
                ReadingAction.Recognize => "ScanColorIcon",
                ReadingAction.ToggleAutomatic => "ArrowSyncColorIcon",
                ReadingAction.Stop => "ImageOffColorIcon",
                ReadingAction.ToggleVisibility => "ContentViewColorIcon",
                ReadingAction.SelectRegion => "SearchVisualColorIcon",
                _ => "OptionsColorIcon",
            }
            : "OptionsColorIcon";

        return CreateIcon(resourceKey);
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException("Shortcut action icon conversion is one-way.");

    internal static ImageIcon CreateIcon(string resourceKey)
    {
        var icon = new ImageIcon
        {
            Width = 24,
            Height = 24,
        };
        icon.SetResourceReference(ImageIcon.SourceProperty, resourceKey);
        return icon;
    }
}

/// <summary>Maps an overlay appearance color setting key to its corresponding full-color Fluent icon.</summary>
public sealed class OverlayColorKeyIconConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var resourceKey = value is string settingKey
            ? settingKey switch
            {
                OverlayAppearanceSettings.FuriganaColorKey => "TextEditStyleColorIcon",
                OverlayAppearanceSettings.PitchHighColorKey => "ArrowTrendingLinesColorIcon",
                OverlayAppearanceSettings.PitchLowColorKey => "DataLineColorIcon",
                OverlayAppearanceSettings.PitchHeibanColorKey => "ListBarColorIcon",
                OverlayAppearanceSettings.UnderlineColorKey => "EditColorIcon",
                _ => "PaintBrushColorIcon",
            }
            : "PaintBrushColorIcon";

        return ShortcutActionColorIconConverter.CreateIcon(resourceKey);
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
