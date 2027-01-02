using System.Windows;

namespace KotobaSenpai.Presentation.Wpf.Overlay;

/// <summary>
/// Attached state for speech trigger buttons so speaker icons and action buttons share one loading spinner.
/// </summary>
public static class SpeakerButtonState
{
    public static readonly DependencyProperty IsLoadingProperty = DependencyProperty.RegisterAttached(
        "IsLoading",
        typeof(bool),
        typeof(SpeakerButtonState),
        new PropertyMetadata(false));

    public static bool GetIsLoading(DependencyObject element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return (bool)element.GetValue(IsLoadingProperty);
    }

    public static void SetIsLoading(DependencyObject element, bool value)
    {
        ArgumentNullException.ThrowIfNull(element);
        element.SetValue(IsLoadingProperty, value);
    }
}
