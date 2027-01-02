using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KotobaSenpai.App.Reading;
using KotobaSenpai.App.Support;
using KotobaSenpai.Core.Localization;
using KotobaSenpai.Core.Logging;
using KotobaSenpai.Core.Settings;
using KotobaSenpai.Core.TargetWindow;
using KotobaSenpai.Core.Workflow;

namespace KotobaSenpai.App.ViewModels;

/// <summary>Projects a reading session into localized page state and shared reading commands.</summary>
public sealed partial class RecognitionPageViewModel : ObservableObject, IDisposable
{
    private readonly RecognitionSessionController _session;
    private readonly IRegionSelector _region;
    private readonly IWindowFrameCapture _capture;
    private readonly ISettingsService _settings;
    private readonly IStringLocalizer _localizer;
    private readonly ILogger _logger;
    private readonly SupportService _support;
    private RecognitionPhase _previousPhase;
    private Exception? _loggedError;
    private bool _disposed;

    public RecognitionPageViewModel(TargetSelectionViewModel selection, RecognitionSessionController session, ReadingActions actions,
        IRegionSelector regionSelector, ISettingsService settings, IStringLocalizer localizer,
        ILogger logger, IWindowFrameCapture capture,
        SupportService support,
        ShortcutSettingsViewModel shortcuts,
        VerticalSceneRecommendationCoordinator verticalRecommendation)
    {
        Selection = selection;
        Shortcuts = shortcuts ?? throw new ArgumentNullException(nameof(shortcuts));
        VerticalRecommendation = verticalRecommendation ?? throw new ArgumentNullException(nameof(verticalRecommendation));
        _session = session ?? throw new ArgumentNullException(nameof(session));
        Actions = actions ?? throw new ArgumentNullException(nameof(actions));
        _region = regionSelector;
        _capture = capture ?? throw new ArgumentNullException(nameof(capture));
        _settings = settings;
        _localizer = localizer;
        _logger = logger;
        _support = support ?? throw new ArgumentNullException(nameof(support));
        Selection.SelectionCommitted += OnSelectionCommitted;
        Selection.PropertyChanged += OnSelectionPropertyChanged;
        _region.SelectionStateChanged += OnRegionChanged;
        Selection.SetRegionSelectionActive(_region.IsSelecting);
        _session.Changed += OnSessionChanged;
        _session.Completed += OnCompleted;
        Actions.Failed += OnActionFailed;
        VerticalRecommendation.StateChanged += OnVerticalRecommendationChanged;
        _localizer.CultureChanged += OnCultureChanged;
    }

    public TargetSelectionViewModel Selection { get; }
    public ReadingActions Actions { get; }
    public ShortcutSettingsViewModel Shortcuts { get; }
    public VerticalSceneRecommendationCoordinator VerticalRecommendation { get; }
    public bool IsVerticalRecommendationVisible => VerticalRecommendation.IsActive;
    public bool IsVerticalRecommendationDownloading => VerticalRecommendation.IsDownloading;
    public bool IsVerticalRecommendationNotDownloading => !VerticalRecommendation.IsDownloading;
    public bool HasVerticalRecommendationStatus => !string.IsNullOrWhiteSpace(VerticalRecommendation.StatusText);
    public bool IsVerticalRecommendationProgressIndeterminate => VerticalRecommendation.IsDownloading && VerticalRecommendation.DownloadProgressPercent is null;
    public double VerticalRecommendationProgressValue => VerticalRecommendation.DownloadProgressPercent ?? 0;
    public string VerticalRecommendationTitle => VerticalRecommendation.Title;
    public string VerticalRecommendationMessage => VerticalRecommendation.Message;
    public string VerticalRecommendationStatusText => VerticalRecommendation.StatusText;
    public string VerticalRecommendationDownloadLabel => VerticalRecommendation.DownloadLabel;
    public string VerticalRecommendationOpenSettingsLabel => VerticalRecommendation.OpenSettingsLabel;
    public string VerticalRecommendationOptOutLabel => VerticalRecommendation.OptOutLabel;
    public string VerticalRecommendationDismissLabel => VerticalRecommendation.DismissLabel;
    public string VerticalRecommendationCancelLabel => VerticalRecommendation.CancelLabel;
    public bool IsHidden => _session.State.Phase == RecognitionPhase.Hidden;
    public string VisibilityButtonText => _localizer.Get(IsHidden ? "Reading_Resume" : "Reading_HidePause");
    public string RunState => _localizer.Get(IsHidden ? "Reading_HiddenPaused"
        : _session.State.IsAutomaticRunning ? "Reading_AutoRunning" : "Reading_AutoOff");
    public bool AutoRecognitionEnabled
    {
        get => _session.State.AutoRecognitionEnabled;
        set { if (value != AutoRecognitionEnabled) _ = SetAutomaticAsync(value); }
    }

    public Task StartRecognitionAsync() => ExecuteAsync(ReadingAction.Recognize);
    public Task StopAsync() => _session.StopAsync();
    public void RefreshInteraction() => NotifyCommands();
    private bool CanRecognize() => !_disposed && Actions.CanExecute(ReadingAction.Recognize) && Selection.SelectedWindow is not null;
    private bool CanRegion() => !_disposed && Actions.CanExecute(ReadingAction.SelectRegion) && Selection.SelectedWindow is not null;
    private bool CanStop() => !_disposed && Actions.CanExecute(ReadingAction.Stop);
    private bool CanVisibility() => !_disposed && Actions.CanExecute(ReadingAction.ToggleVisibility);

    [RelayCommand(CanExecute = nameof(CanRecognize))]
    private Task RecognizeAsync() => ExecuteAsync(ReadingAction.Recognize);
    [RelayCommand(CanExecute = nameof(CanStop))]
    private void Hide() => _ = ExecuteAsync(ReadingAction.Stop);
    [RelayCommand(CanExecute = nameof(CanVisibility))]
    private Task ToggleVisibilityAsync() => ExecuteAsync(ReadingAction.ToggleVisibility);
    [RelayCommand(CanExecute = nameof(CanRegion))]
    private void SetRecognitionRegion() => _ = ExecuteAsync(ReadingAction.SelectRegion);
    [RelayCommand]
    private void DownloadVerticalRecommendation() => VerticalRecommendation.StartDownload();
    [RelayCommand]
    private void CancelVerticalRecommendationDownload() => VerticalRecommendation.CancelDownload();
    [RelayCommand]
    private void OpenVerticalRecommendationSettings() => VerticalRecommendation.OpenSettings();
    [RelayCommand]
    private void OptOutVerticalRecommendation() => VerticalRecommendation.OptOut();
    [RelayCommand]
    private void DismissVerticalRecommendation() => VerticalRecommendation.Dismiss();

    private async Task ExecuteAsync(ReadingAction action)
    {
        if (_disposed) return;
        _support.CancelStartupReminder();
        try { await Actions.ExecuteAsync(action); }
        catch (Exception exception) { LogError(exception); }
    }

    private async Task SetAutomaticAsync(bool enabled)
    {
        try
        {
            if (!Actions.CanExecute(ReadingAction.ToggleAutomatic)) return;
            _support.CancelStartupReminder();
            await Actions.SetAutomaticAsync(enabled);
        }
        catch (Exception exception) { LogError(exception); }
        finally { OnPropertyChanged(nameof(AutoRecognitionEnabled)); }
    }

    private void OnSelectionCommitted(object? sender, EventArgs e)
    {
        VerticalRecommendation.Clear();
        _session.Stop();
    }
    private void OnSelectionPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (Selection.IsSelectingWindow) _support.CancelStartupReminder();
        NotifyCommands();
    }

    private void OnRegionChanged(object? sender, EventArgs e)
    {
        Selection.SetRegionSelectionActive(_region.IsSelecting);
        NotifyCommands();
    }

    private void OnActionFailed(object? sender, ReadingFailure failure)
        => LogError(failure.Exception);
    private void OnSessionChanged(object? sender, EventArgs e)
    {
        if (_disposed) return;
        var state = _session.State;
        if (state.Phase != _previousPhase)
        {
            if (state.Phase is RecognitionPhase.Recognizing or RecognitionPhase.Restoring)
            {
                Selection.BeginRecognition();
                _region.StopFlashing();
            }
            if (state.Phase is RecognitionPhase.Hidden or RecognitionPhase.Stopped or RecognitionPhase.Failed)
            {
                _region.StopFlashing();
                VerticalRecommendation.Clear();
                if (!Selection.IsAcquiringPreview) _capture.Stop();
                if (state.Phase != RecognitionPhase.Hidden) Selection.EndRecognition();
            }
        }
        _previousPhase = state.Phase;
        if (state.Error is not null)
        {
            if (!ReferenceEquals(_loggedError, state.Error)) LogError(state.Error);
        }
        else
        {
            _loggedError = null;
        }
        OnPropertyChanged(nameof(AutoRecognitionEnabled));
        OnPropertyChanged(nameof(IsHidden));
        OnPropertyChanged(nameof(VisibilityButtonText));
        OnPropertyChanged(nameof(RunState));
        NotifyCommands();
    }

    private void OnCompleted(object? sender, RecognitionCompleted completion)
    {
        if (_disposed) return;
        _support.RecordRecognition(DateTime.Now);
        if (!completion.IsAutomatic && !completion.Result.Lines.Any(line => line.Words.Count > 0))
        {
            if (Selection.SelectedWindow is { } target)
                _region.Flash(target, WindowRecognitionRegions.GetForWindow(_settings, target.Title));
        }
        else if (completion.Result.Lines.Any(line => line.Words.Count > 0)) _region.StopFlashing();
    }

    private void NotifyCommands()
    {
        RecognizeCommand.NotifyCanExecuteChanged();
        SetRecognitionRegionCommand.NotifyCanExecuteChanged();
        HideCommand.NotifyCanExecuteChanged();
        ToggleVisibilityCommand.NotifyCanExecuteChanged();
    }

    private void LogError(Exception exception)
    {
        _loggedError = exception;
        _logger.LogError(exception, "Error reported during recognition action.");
    }

    private void OnVerticalRecommendationChanged(object? sender, EventArgs e)
        => NotifyVerticalRecommendationChanged();

    private void NotifyVerticalRecommendationChanged()
    {
        OnPropertyChanged(nameof(IsVerticalRecommendationVisible));
        OnPropertyChanged(nameof(IsVerticalRecommendationDownloading));
        OnPropertyChanged(nameof(IsVerticalRecommendationNotDownloading));
        OnPropertyChanged(nameof(HasVerticalRecommendationStatus));
        OnPropertyChanged(nameof(IsVerticalRecommendationProgressIndeterminate));
        OnPropertyChanged(nameof(VerticalRecommendationProgressValue));
        OnPropertyChanged(nameof(VerticalRecommendationTitle));
        OnPropertyChanged(nameof(VerticalRecommendationMessage));
        OnPropertyChanged(nameof(VerticalRecommendationStatusText));
        OnPropertyChanged(nameof(VerticalRecommendationDownloadLabel));
        OnPropertyChanged(nameof(VerticalRecommendationOpenSettingsLabel));
        OnPropertyChanged(nameof(VerticalRecommendationOptOutLabel));
        OnPropertyChanged(nameof(VerticalRecommendationDismissLabel));
        OnPropertyChanged(nameof(VerticalRecommendationCancelLabel));
    }

    private void OnCultureChanged(object? sender, EventArgs e)
    {
        OnPropertyChanged(nameof(VisibilityButtonText));
        OnPropertyChanged(nameof(RunState));
        NotifyVerticalRecommendationChanged();
        NotifyCommands();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _session.Stop();
        _disposed = true;
        _session.Changed -= OnSessionChanged;
        _session.Completed -= OnCompleted;
        Actions.Failed -= OnActionFailed;
        VerticalRecommendation.StateChanged -= OnVerticalRecommendationChanged;
        Selection.SelectionCommitted -= OnSelectionCommitted;
        Selection.PropertyChanged -= OnSelectionPropertyChanged;
        _region.SelectionStateChanged -= OnRegionChanged;
        _localizer.CultureChanged -= OnCultureChanged;
        Selection.Dispose();
        _session.Dispose();
    }
}
