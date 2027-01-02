using System.Windows;
using System.Windows.Media;
using KotobaSenpai.Core.Settings;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace KotobaSenpai.App.Themes;

/// <summary>
/// View-layer theme service: resolves a theme mode (Auto/Light/Dark) into a WPF-UI Fluent theme and applies it,
/// persists the user's choice, and in Auto mode follows the Windows system theme via <see cref="SystemThemeWatcher"/>.
/// Lives only in the App view layer (references Wpf.Ui and System.Windows); not injected into the ViewModel.
/// Does not implement IDisposable: SystemThemeWatcher is cleaned up automatically by WPF-UI when the window closes/process exits,
/// and an explicit UnWatch on exit would throw InvalidOperationException because the window handle is already destroyed.
/// The KotobaSenpai brand accent replaces the Windows system accent: every theme apply passes updateAccent=false and then
/// re-applies <see cref="BrandAccentManager"/> for the resolved theme, including Windows light/dark switches in Auto mode.
/// </summary>
public sealed class FluentThemeService
{
    private const WindowBackdropType Backdrop = WindowBackdropType.Mica;

    private readonly ISettingsService _settings;
    private Window? _window;
    private AppThemeMode _mode = AppThemeMode.Auto;
    private bool _isApplyingBrandAccent;
    private bool _isObservingThemeChanges;

    /// <summary>The current theme mode.</summary>
    public AppThemeMode CurrentMode => _mode;

    public FluentThemeService(ISettingsService settings)
        => _settings = settings ?? throw new ArgumentNullException(nameof(settings));

    /// <summary>At startup, binds the main window and applies the persisted (or default Auto) mode. Must be called after the window handle is created (e.g. OnSourceInitialized).</summary>
    public void Initialize(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        if (!ReferenceEquals(_window, window))
        {
            if (_window is not null)
                _window.Closed -= OnWindowClosed;
            _window = window;
            _window.Closed += OnWindowClosed;
        }
        SetMode(ThemePreferences.Load(_settings), persist: false);
    }

    /// <summary>Sets the theme mode and applies it; persisted when persist=true. null is treated as Auto.</summary>
    public void SetMode(AppThemeMode? mode, bool persist = true)
    {
        _mode = mode ?? AppThemeMode.Auto;
        if (persist)
            ThemePreferences.Save(_settings, _mode);
        ApplyResolvedTheme();
    }

    private void ApplyResolvedTheme()
    {
        if (_window is null)
            return;

        switch (_mode)
        {
            case AppThemeMode.Auto:
                // Follow the system theme (never its accent); OnApplicationThemeChanged re-applies the brand accent on every
                // resolved system theme, including later Windows light/dark switches raised by the watcher.
                ObserveThemeChanges();
                ApplicationThemeManager.ApplySystemTheme(updateAccent: false);
                SystemThemeWatcher.Watch(_window, Backdrop, false);
                break;
            case AppThemeMode.Light:
                StopObservingThemeChanges();
                SystemThemeWatcher.UnWatch(_window);
                // Apply the brand ramp first: the theme dictionary resolves accent-derived brushes when it loads.
                BrandAccentManager.Apply(ApplicationTheme.Light);
                ApplicationThemeManager.Apply(ApplicationTheme.Light, Backdrop, false);
                break;
            case AppThemeMode.Dark:
                StopObservingThemeChanges();
                SystemThemeWatcher.UnWatch(_window);
                BrandAccentManager.Apply(ApplicationTheme.Dark);
                ApplicationThemeManager.Apply(ApplicationTheme.Dark, Backdrop, false);
                break;
        }

        // Final brand pass for the resolved theme (Auto already re-applied it from OnApplicationThemeChanged).
        BrandAccentManager.Apply(ApplicationThemeManager.GetAppTheme());
    }

    private void ObserveThemeChanges()
    {
        if (_isObservingThemeChanges)
            return;
        ApplicationThemeManager.Changed += OnApplicationThemeChanged;
        _isObservingThemeChanges = true;
    }

    private void StopObservingThemeChanges()
    {
        if (!_isObservingThemeChanges)
            return;
        ApplicationThemeManager.Changed -= OnApplicationThemeChanged;
        _isObservingThemeChanges = false;
    }

    private void OnApplicationThemeChanged(ApplicationTheme currentApplicationTheme, Color systemAccent)
    {
        // Re-entrancy guard: reloading the theme dictionary below raises Changed again.
        if (_isApplyingBrandAccent)
            return;

        _isApplyingBrandAccent = true;
        try
        {
            // The theme dictionary that was just loaded captured the previous accent ramp, so apply the brand accent for the
            // new theme and reload the dictionary once to refresh accent-derived brushes such as ToggleSwitchFillOn.
            if (BrandAccentManager.TryApply(currentApplicationTheme))
                ApplicationThemeManager.Apply(currentApplicationTheme, Backdrop, false);
        }
        finally
        {
            _isApplyingBrandAccent = false;
        }
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        // The static Changed event would otherwise keep this service alive after the main window is gone.
        StopObservingThemeChanges();
        if (_window is not null)
            _window.Closed -= OnWindowClosed;
    }
}
