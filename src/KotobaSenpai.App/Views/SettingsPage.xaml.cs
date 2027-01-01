using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Navigation;
using System.Windows.Threading;
using KotobaSenpai.App.Localization;
using KotobaSenpai.App.Resources;
using KotobaSenpai.App.ViewModels;
using KotobaSenpai.Core.Assets;
using Microsoft.Win32;

namespace KotobaSenpai.App.Views;

public partial class SettingsPage : UserControl
{
    private SettingsSection? _pendingSection;

    public SettingsPage()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            if (_pendingSection is SettingsSection pending)
            {
                _pendingSection = null;
                _ = Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () => ScrollToSectionCore(pending));
            }
        };
    }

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

    private void ScrollToSectionCore(SettingsSection section)
    {
        FrameworkElement? target = section switch
        {
            SettingsSection.Assets => AssetsSectionCard,
            SettingsSection.SpeechVoicePack => SpeechVoicePackCard,
            SettingsSection.VerticalOcr => OcrVerticalModelCard,
            _ => AssetsSectionCard,
        };
        if (target is null)
            return;

        UpdateLayout();
        if (SettingsScrollViewer.Content is Visual scrollContent)
        {
            try
            {
                var bounds = target.TransformToAncestor(scrollContent)
                    .TransformBounds(new Rect(0, 0, target.ActualWidth, target.ActualHeight));
                SettingsScrollViewer.ScrollToVerticalOffset(Math.Max(0, bounds.Top - 24));
                UpdateLayout();
            }
            catch (InvalidOperationException)
            {
                target.BringIntoView();
            }
        }
        else
        {
            target.BringIntoView();
        }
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
