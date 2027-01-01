using System.Windows.Markup;
using Wpf.Ui.Controls;

namespace KotobaSenpai.App.Controls;

/// <summary>Creates a WPF-UI ImageIcon bound dynamically to a DrawingImage resource key.</summary>
[MarkupExtensionReturnType(typeof(ImageIcon))]
public sealed class ColorIconExtension : MarkupExtension
{
    public ColorIconExtension()
    {
    }

    public ColorIconExtension(string key) => Key = key;

    [ConstructorArgument("key")]
    public string Key { get; set; } = string.Empty;

    public double Size { get; set; } = 24;

    public override object ProvideValue(IServiceProvider serviceProvider)
    {
        var icon = new ImageIcon
        {
            Width = Size,
            Height = Size,
        };
        if (!string.IsNullOrEmpty(Key))
            icon.SetResourceReference(ImageIcon.SourceProperty, Key);
        return icon;
    }
}
