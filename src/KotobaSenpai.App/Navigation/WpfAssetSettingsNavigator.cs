using System.Windows;
using KotobaSenpai.App.ViewModels;
using KotobaSenpai.Core.Assets;
using KotobaSenpai.Core.Threading;

namespace KotobaSenpai.App.Navigation;

/// <summary>
/// Deep-links UI callers to Settings resource cards by restoring the main window,
/// activating it, and delegating tab selection + scrolling through <see cref="MainWindowViewModel"/>.
/// </summary>
public sealed class WpfAssetSettingsNavigator(MainWindowViewModel main, IUiThread uiThread) : IAssetSettingsNavigator
{
    private Window? _window;

    public void AttachWindow(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        DetachWindow();
        _window = window;
        _window.Closed += OnWindowClosed;
    }

    public void DetachWindow()
    {
        if (_window is not null)
        {
            _window.Closed -= OnWindowClosed;
            _window = null;
        }
    }

    private void OnWindowClosed(object? sender, EventArgs e) => DetachWindow();

    public void NavigateTo(SettingsSection section)
    {
        uiThread.Post(() =>
        {
            if (_window is { } window)
            {
                if (window.WindowState == WindowState.Minimized)
                    window.WindowState = WindowState.Normal;
                if (!window.IsVisible)
                    window.Show();
                window.Activate();
            }

            main.RequestSettingsSection(section);
        });
    }
}
