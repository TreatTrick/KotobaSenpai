using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Navigation;
using System.Windows.Threading;
using KotobaSenpai.App.Localization;
using KotobaSenpai.App.Navigation;
using KotobaSenpai.App.Resources;
using KotobaSenpai.App.ViewModels;
using KotobaSenpai.Core.Assets;
using Microsoft.Win32;

namespace KotobaSenpai.App.Views;

public partial class SettingsPage : UserControl
{
    private const double ScrollAnchorOffset = 24.0;
    private static readonly TimeSpan ScrollAnimationDuration = TimeSpan.FromMilliseconds(180);

    private readonly (SettingsNavSection Section, RadioButton Button, FrameworkElement Anchor)[] _navItems;
    private readonly DispatcherTimer _scrollAnimationTimer;
    private readonly Stopwatch _scrollAnimationStopwatch = new();

    private SettingsSection? _pendingSection;
    private SettingsNavSection _activeNavSection = SettingsNavSection.Assets;
    private bool _updatingNavSelection;
    private bool _scrollAnimationActive;
    private double _scrollStartOffset;
    private double _scrollTargetOffset;

    public SettingsPage()
    {
        InitializeComponent();
        _navItems =
        [
            (SettingsNavSection.Assets, NavAssetsButton, AssetsSectionCard),
            (SettingsNavSection.Llm, NavLlmButton, LlmSectionHeading),
            (SettingsNavSection.Ocr, NavOcrButton, OcrSectionHeading),
            (SettingsNavSection.Speech, NavSpeechButton, SpeechSectionHeading),
            (SettingsNavSection.Shortcuts, NavShortcutsButton, ShortcutsSectionHeading),
            (SettingsNavSection.Appearance, NavAppearanceButton, AppearanceSectionHeading),
            (SettingsNavSection.OverlayAppearance, NavOverlayAppearanceButton, OverlayAppearanceSectionHeading),
            (SettingsNavSection.Anki, NavAnkiButton, AnkiSectionHeading),
            (SettingsNavSection.Logging, NavLoggingButton, LoggingSectionHeading),
        ];

        _scrollAnimationTimer = new DispatcherTimer(DispatcherPriority.Render, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(16),
        };
        _scrollAnimationTimer.Tick += OnScrollAnimationTick;

        SetActiveNavSection(SettingsNavSection.Assets);

        Loaded += (_, _) =>
        {
            if (_pendingSection is SettingsSection pending)
            {
                _pendingSection = null;
                _ = Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () => ScrollToSectionCore(pending));
            }
            else
            {
                SyncActiveNavFromScroll();
            }
        };
        Unloaded += (_, _) => CancelScrollAnimation();
    }

    internal SettingsNavSection ActiveNavSection => _activeNavSection;

    public void ScrollToSection(SettingsSection section)
    {
        if (!IsLoaded)
        {
            _pendingSection = section;
            return;
        }

        _pendingSection = null;
        ScrollToSectionCore(section);
    }

    internal void ScrollToNavSection(SettingsNavSection section, bool animate = true)
    {
        FrameworkElement? target = null;
        foreach (var item in _navItems)
        {
            if (item.Section == section)
            {
                target = item.Anchor;
                break;
            }
        }

        if (target is null)
            return;

        SetActiveNavSection(section, bringNavIntoView: true);
        ScrollToElement(target, animate);
    }

    private void ScrollToSectionCore(SettingsSection section)
    {
        var (navSection, target) = section switch
        {
            SettingsSection.Assets => (SettingsNavSection.Assets, (FrameworkElement)AssetsSectionCard),
            SettingsSection.SpeechVoicePack => (SettingsNavSection.Speech, SpeechVoicePackCard),
            SettingsSection.VerticalOcr => (SettingsNavSection.Ocr, OcrVerticalModelCard),
            _ => (SettingsNavSection.Assets, AssetsSectionCard),
        };

        SetActiveNavSection(navSection, bringNavIntoView: true);
        ScrollToElement(target, animate: false);
    }

    private void ScrollToElement(FrameworkElement target, bool animate)
    {
        UpdateLayout();
        if (SettingsScrollViewer.Content is not Visual scrollContent)
        {
            CancelScrollAnimation();
            target.BringIntoView();
            return;
        }

        double targetOffset;
        try
        {
            var bounds = target.TransformToAncestor(scrollContent)
                .TransformBounds(new Rect(0, 0, target.ActualWidth, target.ActualHeight));
            var desiredOffset = Math.Max(0, bounds.Top - ScrollAnchorOffset);
            targetOffset = Math.Clamp(desiredOffset, 0, SettingsScrollViewer.ScrollableHeight);
        }
        catch (InvalidOperationException)
        {
            CancelScrollAnimation();
            target.BringIntoView();
            return;
        }

        if (!animate || Math.Abs(targetOffset - SettingsScrollViewer.VerticalOffset) < 1.0)
        {
            _scrollAnimationTimer.Stop();
            _scrollAnimationStopwatch.Reset();
            _scrollAnimationActive = true;
            try
            {
                SettingsScrollViewer.ScrollToVerticalOffset(targetOffset);
                UpdateLayout();
            }
            finally
            {
                CancelScrollAnimation();
            }
            return;
        }

        _scrollStartOffset = SettingsScrollViewer.VerticalOffset;
        _scrollTargetOffset = targetOffset;
        _scrollAnimationActive = true;
        _scrollAnimationStopwatch.Restart();
        _scrollAnimationTimer.Start();
    }

    private void OnScrollAnimationTick(object? sender, EventArgs e)
    {
        if (!_scrollAnimationActive)
        {
            _scrollAnimationTimer.Stop();
            return;
        }

        var progress = Math.Clamp(
            _scrollAnimationStopwatch.Elapsed.TotalMilliseconds / ScrollAnimationDuration.TotalMilliseconds,
            0.0,
            1.0);
        var eased = 1.0 - Math.Pow(1.0 - progress, 3.0);
        var nextOffset = progress >= 1.0
            ? _scrollTargetOffset
            : _scrollStartOffset + ((_scrollTargetOffset - _scrollStartOffset) * eased);
        SettingsScrollViewer.ScrollToVerticalOffset(nextOffset);

        if (progress >= 1.0)
        {
            try
            {
                UpdateLayout();
            }
            finally
            {
                CancelScrollAnimation();
            }
        }
    }

    private void CancelScrollAnimation()
    {
        _scrollAnimationActive = false;
        _scrollAnimationTimer.Stop();
        _scrollAnimationStopwatch.Reset();
    }

    private void SetActiveNavSection(SettingsNavSection section, bool bringNavIntoView = false)
    {
        _activeNavSection = section;
        _updatingNavSelection = true;
        try
        {
            foreach (var item in _navItems)
            {
                if (item.Section == section)
                {
                    if (item.Button.IsChecked != true)
                        item.Button.IsChecked = true;
                    if (bringNavIntoView)
                        item.Button.BringIntoView();
                    break;
                }
            }
        }
        finally
        {
            _updatingNavSelection = false;
        }
    }

    private void SyncActiveNavFromScroll()
    {
        if (_scrollAnimationActive || SettingsScrollViewer.Content is not Visual scrollContent)
            return;

        var offsets = new List<SettingsSectionOffset>(_navItems.Length);
        foreach (var item in _navItems)
        {
            try
            {
                var top = item.Anchor.TransformToAncestor(scrollContent).Transform(new Point(0, 0)).Y;
                offsets.Add(new SettingsSectionOffset(item.Section, top));
            }
            catch (InvalidOperationException)
            {
                return;
            }
        }

        var resolved = SettingsScrollSpy.ResolveActiveSection(
            offsets,
            SettingsScrollViewer.VerticalOffset,
            SettingsScrollViewer.ViewportHeight,
            SettingsScrollViewer.ScrollableHeight);
        if (resolved != _activeNavSection)
            SetActiveNavSection(resolved, bringNavIntoView: true);
    }

    private void NavItem_OnChecked(object sender, RoutedEventArgs e)
    {
        if (_updatingNavSelection || _navItems is null)
            return;

        ScrollToClickedNavButton(sender);
    }

    private void NavItem_OnClick(object sender, RoutedEventArgs e)
    {
        if (_updatingNavSelection || _scrollAnimationActive || _navItems is null)
            return;

        ScrollToClickedNavButton(sender);
    }

    private void ScrollToClickedNavButton(object sender)
    {
        foreach (var item in _navItems)
        {
            if (ReferenceEquals(item.Button, sender))
            {
                ScrollToNavSection(item.Section, animate: true);
                break;
            }
        }
    }

    private void SettingsScrollViewer_OnScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (_scrollAnimationActive)
            return;

        if (e.VerticalChange == 0 && e.ViewportHeightChange == 0 && e.ExtentHeightChange == 0)
            return;

        SyncActiveNavFromScroll();
    }

    private void SettingsScrollViewer_OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (_scrollAnimationActive)
            CancelScrollAnimation();
    }

    private void ExportDiagnosticBundle_OnClick(object sender, RoutedEventArgs e)
        => _ = ExportDiagnosticBundleAsync();

    private async Task ExportDiagnosticBundleAsync()
    {
        var localizer = LocalizationHost.Find(this)?.Localizer;
        if (localizer is null) return;

        if (DataContext is not SettingsPageViewModel viewModel) return;
        try
        {
            var files = viewModel.CollectDiagnosticBundleFiles();
            if (files.Count == 0)
            {
                DiagnosticBundleDialog.ShowNotice(Window.GetWindow(this),
                    localizer.Get(ResourceKeys.DiagnosticExport_Title),
                    localizer.Get(ResourceKeys.DiagnosticExport_NoFiles),
                    localizer.Get(ResourceKeys.DiagnosticExport_Close));
                return;
            }

            var owner = Window.GetWindow(this);
            var confirmed = DiagnosticBundleDialog.ShowConfirmation(owner,
                localizer.Get(ResourceKeys.DiagnosticExport_ConfirmTitle),
                localizer.Get(ResourceKeys.DiagnosticExport_ContentHeading),
                viewModel.BuildDiagnosticBundleContents(files),
                localizer.Get(ResourceKeys.DiagnosticExport_LocalOnly),
                localizer.Get(ResourceKeys.DiagnosticExport_Continue),
                localizer.Get(ResourceKeys.DiagnosticExport_ConfirmButton),
                localizer.Get(ResourceKeys.DiagnosticExport_CancelButton));
            if (!confirmed) return;

            var dialog = new SaveFileDialog
            {
                AddExtension = true,
                DefaultExt = ".zip",
                FileName = $"kotobasenpai-diagnostics-{DateTime.Now:yyyy-MM-dd}.zip",
                Filter = localizer.Get(ResourceKeys.DiagnosticExport_FileFilter),
                OverwritePrompt = true,
                Title = localizer.Get(ResourceKeys.DiagnosticExport_SaveTitle),
            };
            var selected = owner is null ? dialog.ShowDialog() : dialog.ShowDialog(owner);
            if (selected != true) return;

            var exported = await viewModel.ExportDiagnosticBundleAsync(files, dialog.FileName);
            if (!exported)
            {
                DiagnosticBundleDialog.ShowNotice(owner, localizer.Get(ResourceKeys.DiagnosticExport_Title),
                    localizer.Get(ResourceKeys.DiagnosticExport_Failed), localizer.Get(ResourceKeys.DiagnosticExport_Close));
                return;
            }
            DiagnosticBundleDialog.ShowNotice(owner, localizer.Get(ResourceKeys.DiagnosticExport_Title),
                localizer.Get(ResourceKeys.DiagnosticExport_Success, dialog.FileName),
                localizer.Get(ResourceKeys.DiagnosticExport_Close));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
            or InvalidOperationException or NotSupportedException or Win32Exception)
        {
            viewModel.LogDiagnosticExportFailure(ex);
            DiagnosticBundleDialog.ShowNotice(Window.GetWindow(this), localizer.Get(ResourceKeys.DiagnosticExport_Title),
                localizer.Get(ResourceKeys.DiagnosticExport_Failed), localizer.Get(ResourceKeys.DiagnosticExport_Close));
        }
    }

    private void AnkiDownloadLink_OnRequestNavigate(object sender, RequestNavigateEventArgs e)
    {
        e.Handled = true;
        if (e.Uri is not { IsAbsoluteUri: true } uri
            || uri.Scheme != Uri.UriSchemeHttps
            || !string.Equals(uri.Host, "apps.ankiweb.net", StringComparison.OrdinalIgnoreCase))
        {
            if (DataContext is SettingsPageViewModel vm)
                vm.LogWarning("[ANKI] Blocked navigation to unexpected URI: {0}", e.Uri?.ToString() ?? "<null>");
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            if (DataContext is SettingsPageViewModel vm)
                vm.LogWarning("[ANKI] Failed to open Anki download link: {0}", ex.Message);
        }
    }
}
