using System.Windows.Controls;
using System.Windows.Threading;
using KotobaSenpai.App.Guidance.Presentation;
using KotobaSenpai.App.Localization;
using KotobaSenpai.App.ViewModels;
using KotobaSenpai.Core.Assets;

namespace KotobaSenpai.App.Views;

public partial class MainContentView : UserControl, IDisposable
{
    private MainInterfaceTourPresenter? _guide;
    private MainWindowViewModel? _observedMain;

    public MainContentView()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            if (DataContext is not MainWindowViewModel main) return;
            AttachMain(main);
            if (_guide is null && main.Guidance is not null && LocalizationHost.Find(this)?.Localizer is { } localizer)
                _guide = new MainInterfaceTourPresenter(ContentRoot, MainNavigation, RecognitionView.FindGuideTarget,
                    new TourPresentation(main.Guidance.Main, localizer));
            main.Support?.NotifyMainViewReady();
            if (main.ConsumePendingSettingsSection() is SettingsSection pending)
                NavigateToSettingsSection(pending);
        };
        Unloaded += (_, _) => Dispose();
    }

    private void AttachMain(MainWindowViewModel main)
    {
        if (ReferenceEquals(_observedMain, main))
            return;
        DetachMain();
        _observedMain = main;
        _observedMain.SettingsSectionRequested += OnSettingsSectionRequested;
    }

    private void DetachMain()
    {
        if (_observedMain is not null)
        {
            _observedMain.SettingsSectionRequested -= OnSettingsSectionRequested;
            _observedMain = null;
        }
    }

    private void OnSettingsSectionRequested(object? sender, SettingsSection section)
    {
        _observedMain?.ConsumePendingSettingsSection();
        NavigateToSettingsSection(section);
    }

    private void NavigateToSettingsSection(SettingsSection section)
    {
        MainNavigation.SelectedItem = SettingsTab;
        _ = Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => SettingsView.ScrollToSection(section));
    }

    public void Dispose()
    {
        DetachMain();
        _guide?.Dispose();
        _guide = null;
        GC.SuppressFinalize(this);
    }
}
