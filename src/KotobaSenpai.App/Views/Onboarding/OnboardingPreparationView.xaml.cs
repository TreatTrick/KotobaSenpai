using System.Globalization;
using System.Windows.Controls;
using System.Windows.Data;

namespace KotobaSenpai.App.Views.Onboarding;

public partial class OnboardingPreparationView : UserControl
{
    public OnboardingPreparationView() => InitializeComponent();
}

/// <summary>Negates a boolean binding value for IsEnabled guards in onboarding templates.</summary>
public sealed class BooleanNegationConverter : IValueConverter
{
    public static BooleanNegationConverter Instance { get; } = new();

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is bool flag ? !flag : true;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => value is bool flag ? !flag : false;
}
