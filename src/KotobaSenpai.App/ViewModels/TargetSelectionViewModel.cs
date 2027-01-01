using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KotobaSenpai.App.Resources;
using KotobaSenpai.Core.Errors;
using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.Localization;
using KotobaSenpai.Core.Logging;
using KotobaSenpai.Core.Overlay;
using KotobaSenpai.Core.TargetWindow;
using KotobaSenpai.Core.Threading;

namespace KotobaSenpai.App.ViewModels;

/// <summary>Owns target selection and the small static preview shared by recognition and onboarding.</summary>
public sealed partial class TargetSelectionViewModel : ObservableObject, IDisposable
{
    private enum TargetSelectionPhase
    {
        Idle,
        Picking,
        Previewing,
    }

    private enum TargetAvailability
    {
        None,
        Available,
        Unavailable,
        Closed,
    }

    private enum TargetPreviewState
    {
        Empty,
        Acquiring,
        Ready,
        Error,
    }

    private readonly IWindowPicker _picker;
    private readonly IStringLocalizer _localizer;
    private readonly IUserMessageResolver _messageResolver;
    private readonly ILogger _logger;
    private readonly ITargetWindowTracker _tracker;
    private readonly IWindowFrameCapture _capture;
    private readonly IAppElevationService _elevationService;
    private readonly Func<CapturedFrame, CapturedFrame> _createPreview;
    private readonly SynchronizationContext? _selectionContext = SynchronizationContext.Current;
    private readonly int _selectionThread = Environment.CurrentManagedThreadId;
    private readonly LatestOperationSlot _selectionSlot = new();

    private bool _disposed;
    private bool _recognitionActive;
    private bool _isSelectingRegion;
    private bool _committingSelection;
    private bool _awaitingRecognition;
    private TargetSelectionPhase _selectionPhase = TargetSelectionPhase.Idle;
    private TargetAvailability _availability = TargetAvailability.None;
    private TargetPreviewState _previewState = TargetPreviewState.Empty;
    private Exception? _previewError;
    private WindowTarget? _blockedElevatedTarget;
    private Func<string> _renderStatus = () => string.Empty;

    internal IOverlayNativeHost? OverlayHost { get; init; }

    public TargetSelectionViewModel(IWindowPicker picker, IStringLocalizer localizer,
        IUserMessageResolver messageResolver, ILogger logger, Func<CapturedFrame, CapturedFrame> createPreview,
        ITargetWindowTracker tracker,
        IWindowFrameCapture capture,
        IAppElevationService elevationService)
    {
        _picker = picker;
        _localizer = localizer;
        _messageResolver = messageResolver;
        _logger = logger;
        _tracker = tracker ?? throw new ArgumentNullException(nameof(tracker));
        _capture = capture ?? throw new ArgumentNullException(nameof(capture));
        _elevationService = elevationService ?? throw new ArgumentNullException(nameof(elevationService));
        _createPreview = createPreview;
        _tracker.Changed += OnTargetStateChanged;
        _localizer.CultureChanged += OnCultureChanged;
        SetStatus(ResourceKeys.Status_SelectTarget);
    }

    public event EventHandler? SelectionCommitted;
    public event EventHandler<WindowPreviewEventArgs>? PreviewReady;

    [ObservableProperty] private WindowTarget? _selectedWindow;
    [ObservableProperty] private string _status = string.Empty;
    [ObservableProperty] private CapturedFrame? _previewFrame;

    public long SelectionVersion { get; private set; }
    public bool IsSelectingWindow => _selectionPhase != TargetSelectionPhase.Idle;
    public bool IsPickingWindow => _selectionPhase == TargetSelectionPhase.Picking;
    public bool IsAcquiringPreview => _previewState == TargetPreviewState.Acquiring;
    public bool HasPreview => _previewState == TargetPreviewState.Ready;
    public bool HasPreviewError => _previewState == TargetPreviewState.Error;
    public bool IsTargetReady => SelectedWindow is not null && _availability != TargetAvailability.Unavailable;
    public bool HasElevatedTargetHint => _blockedElevatedTarget is not null && !_elevationService.IsCurrentProcessElevated;

    public string TargetTitle => SelectedWindow is null ? _localizer.Get(ResourceKeys.WindowPicker_Empty)
        : string.IsNullOrWhiteSpace(SelectedWindow.Title) ? _localizer.Get(ResourceKeys.WindowPicker_Untitled) : SelectedWindow.Title;

    public string SelectionButtonText => _localizer.Get(SelectedWindow is null ? ResourceKeys.WindowPicker_Select : ResourceKeys.WindowPicker_Reselect);

    public string TargetStatus => IsPickingWindow
        ? _localizer.Get(ResourceKeys.WindowPicker_Picking)
        : _blockedElevatedTarget is { } blocked && !_elevationService.IsCurrentProcessElevated
            ? FormatElevatedStatus(blocked)
            : _localizer.Get((_availability, _previewState) switch
            {
                (TargetAvailability.Closed, _) => ResourceKeys.WindowPicker_Closed,
                (TargetAvailability.Unavailable, _) => ResourceKeys.WindowPicker_Unavailable,
                (_, TargetPreviewState.Acquiring) => ResourceKeys.WindowPicker_Loading,
                (_, TargetPreviewState.Error) => ResourceKeys.WindowPicker_PreviewFailed,
                _ when SelectedWindow is null => ResourceKeys.WindowPicker_EmptyHint,
                _ => ResourceKeys.WindowPicker_Selected,
            });

    public string PreviewError => _previewError is null ? string.Empty : _messageResolver.Resolve(_previewError, ErrorCodes.WindowCaptureFailed);

    /// <summary>Updates the status prompt after a window is selected.</summary>
    partial void OnSelectedWindowChanged(WindowTarget? value)
    {
        if (!_committingSelection)
            _selectionSlot.Cancel();
        InvalidatePreview();
        _availability = value is null ? TargetAvailability.None : TargetAvailability.Available;
        SelectionCommitted?.Invoke(this, EventArgs.Empty);
        _awaitingRecognition = value is not null;
        try
        {
            if (value is null)
                _tracker.Detach();
            else
                _tracker.Attach(value);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to attach the selected target window");
        }

        if (!Equals(SelectedWindow, value))
            return;
        UpdateSelectionHighlight();
        NotifySelectionState();
        SetStatus(value is null ? ResourceKeys.Status_SelectTarget : ResourceKeys.Status_Selected,
                  value?.Title ?? string.Empty);
    }

    public bool RefreshTarget()
    {
        _tracker.Refresh();
        return IsTargetReady && !IsSelectingWindow;
    }

    public void BeginRecognition()
    {
        _recognitionActive = true;
        _awaitingRecognition = false;
        UpdateSelectionHighlight();
        NotifySelectionState();
    }

    public void EndRecognition()
    {
        _recognitionActive = false;
        NotifySelectionState();
    }

    /// <summary>Temporarily suspends the pending selection outline during an interactive region edit.</summary>
    public void SetRegionSelectionActive(bool isActive)
    {
        _isSelectingRegion = isActive;
        UpdateSelectionHighlight();
    }

    /// <summary>Cancels picking or preview work without changing an already committed selection.</summary>
    public void CancelWindowSelection() => _selectionSlot.Cancel();

    internal void ReportPresentationFailure(Exception exception)
        => _logger.LogError(exception, "Failed to present the window selection animation.");

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        UpdateSelectionHighlight();
        _selectionSlot.Dispose();
        InvalidatePreview();
        _tracker.Changed -= OnTargetStateChanged;
        _localizer.CultureChanged -= OnCultureChanged;
    }

    private bool CanOperate() => !_disposed && !IsSelectingWindow;
    private bool CanRetryPreview() => CanOperate() && HasPreviewError && SelectedWindow is not null
        && _availability != TargetAvailability.Unavailable && !_recognitionActive;
    private bool CanRestartAsAdministrator() => CanOperate() && HasElevatedTargetHint;

    [RelayCommand(CanExecute = nameof(CanOperate))]
    private async Task SelectWindowAsync()
    {
        if (!CanOperate())
            return;

        using var lease = _selectionSlot.BeginNext();
        _blockedElevatedTarget = null;
        SetSelectionPhase(TargetSelectionPhase.Picking);
        try
        {
            WindowTarget? target;
            try { target = await _picker.PickAsync(lease.Token); }
            finally
            {
                if (lease.IsCurrent)
                    SetSelectionPhase(TargetSelectionPhase.Previewing);
            }
            if (lease.Token.IsCancellationRequested || _disposed)
                return;
            if (target is null)
            {
                if (_picker.LastBlockedElevatedTarget is { } blocked && !_elevationService.IsCurrentProcessElevated)
                {
                    _blockedElevatedTarget = blocked;
                    if (string.IsNullOrWhiteSpace(blocked.Title))
                        SetStatus(ResourceKeys.WindowPicker_ElevatedStatusUntitled);
                    else
                        SetStatus(ResourceKeys.WindowPicker_ElevatedStatus, blocked.Title);
                }
                return;
            }
            _blockedElevatedTarget = null;
            _committingSelection = true;
            try
            {
                if (Equals(SelectedWindow, target))
                    OnSelectedWindowChanged(target);
                else
                    SelectedWindow = target;
            }
            finally { _committingSelection = false; }
            if (SelectedWindow is not null && !lease.Token.IsCancellationRequested)
                await CapturePreviewAsync(animate: true, lease.Token);
        }
        catch (OperationCanceledException) when (lease.Token.IsCancellationRequested || _disposed) { }
        catch (Exception exception)
        {
            if (!lease.Token.IsCancellationRequested && !_disposed)
                SetError(exception, ErrorCodes.WindowSelectionFailed);
        }
        finally
        {
            SetSelectionPhase(TargetSelectionPhase.Idle);
            NotifySelectionState();
        }
    }

    [RelayCommand(CanExecute = nameof(CanRestartAsAdministrator))]
    private void RestartAsAdministrator()
    {
        if (!CanRestartAsAdministrator())
            return;
        try
        {
            var outcome = _elevationService.RestartAsAdministrator();
            if (outcome == ElevationRestartOutcome.CancelledByUser)
                _logger.LogInformation("User cancelled the UAC prompt to restart as Administrator.");
        }
        catch (Exception exception)
        {
            SetError(exception, ErrorCodes.WindowSelectionFailed);
        }
    }

    [RelayCommand(CanExecute = nameof(CanRetryPreview))]
    private async Task RetryPreviewAsync()
    {
        if (!CanRetryPreview())
            return;

        using var lease = _selectionSlot.BeginNext();
        SetSelectionPhase(TargetSelectionPhase.Previewing);
        try { await CapturePreviewAsync(animate: false, lease.Token); }
        finally
        {
            SetSelectionPhase(TargetSelectionPhase.Idle);
            NotifySelectionState();
        }
    }

    private async Task CapturePreviewAsync(bool animate, CancellationToken cancellationToken)
    {
        var target = SelectedWindow;
        var version = SelectionVersion;
        if (target is null)
            return;

        SetPreviewState(TargetPreviewState.Acquiring);
        NotifySelectionState();
        try
        {
            var before = _tracker.Refresh();
            if (before is not null && (before.Handle != target.Handle || !before.IsCapturable))
                throw new InvalidOperationException("The selected target is unavailable for preview.");
            var frame = await _capture.CaptureAsync(before?.Target ?? target, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (_disposed || version != SelectionVersion)
                return;
            var after = _tracker.Refresh();
            if (after is not null && (after.Handle != target.Handle || !after.IsCapturable
                || after.Bounds.Width != frame.Width || after.Bounds.Height != frame.Height))
                throw new InvalidOperationException("The target layout changed during preview acquisition.");
            PreviewFrame = _createPreview(frame);
            PreviewReady?.Invoke(this, new WindowPreviewEventArgs(version, after?.Bounds ?? target.Bounds, frame, animate));
            if (_disposed || version != SelectionVersion)
                return;
            SetPreviewState(TargetPreviewState.Ready);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested || _disposed || version != SelectionVersion)
        {
            if (!_disposed && version == SelectionVersion && SelectedWindow is not null)
                SetPreviewState(TargetPreviewState.Error);
        }
        catch (Exception exception)
        {
            if (!_disposed && !cancellationToken.IsCancellationRequested && version == SelectionVersion)
            {
                SetPreviewState(TargetPreviewState.Error, exception);
                _logger.LogError(exception, "Failed to capture the selected window preview.");
            }
        }
        finally
        {
            // New recognition is disabled until this owner has stopped its preview-only capture.
            _capture.Stop();
            if (_previewState == TargetPreviewState.Acquiring)
                SetPreviewState(TargetPreviewState.Empty);
            NotifySelectionState();
        }
    }

    private void InvalidatePreview()
    {
        SelectionVersion++;
        SetPreviewState(TargetPreviewState.Empty);
        PreviewFrame = null;
        _availability = TargetAvailability.None;
        OnPropertyChanged(nameof(SelectionVersion));
        NotifySelectionState();
    }

    private void OnTargetStateChanged(object? sender, TargetWindowSnapshot snapshot)
    {
        var version = SelectionVersion;
        if (_selectionContext is not null && Environment.CurrentManagedThreadId != _selectionThread)
        {
            _selectionContext.Post(_ => { if (version == SelectionVersion) ApplyTargetState(snapshot); }, null);
            return;
        }
        ApplyTargetState(snapshot);
    }

    private void ApplyTargetState(TargetWindowSnapshot snapshot)
    {
        if (_disposed || SelectedWindow?.Handle != snapshot.Handle)
            return;

        if (!snapshot.IsValid)
        {
            // Closing the old target must not cancel an independent desktop picking session.
            var committing = _committingSelection;
            _committingSelection = IsPickingWindow;
            try { SelectedWindow = null; }
            finally { _committingSelection = committing; }
            _availability = TargetAvailability.Closed;
        }
        else
        {
            _availability = snapshot.IsCapturable ? TargetAvailability.Available : TargetAvailability.Unavailable;
            if (_availability == TargetAvailability.Unavailable && IsAcquiringPreview)
            {
                SetPreviewState(TargetPreviewState.Error);
                _selectionSlot.Cancel();
            }
        }
        UpdateSelectionHighlight();
        NotifySelectionState();
    }

    private void SetSelectionPhase(TargetSelectionPhase phase)
    {
        var wasSelecting = IsSelectingWindow;
        var wasPicking = IsPickingWindow;
        _selectionPhase = phase;
        if (wasSelecting != IsSelectingWindow)
            OnPropertyChanged(nameof(IsSelectingWindow));
        if (wasPicking != IsPickingWindow)
        {
            OnPropertyChanged(nameof(IsPickingWindow));
            UpdateSelectionHighlight();
        }
        if (wasSelecting != IsSelectingWindow || wasPicking != IsPickingWindow)
            NotifySelectionState();
    }

    private void SetPreviewState(TargetPreviewState state, Exception? error = null)
    {
        var wasAcquiring = IsAcquiringPreview;
        var hadPreview = HasPreview;
        var hadError = HasPreviewError;
        _previewState = state;
        _previewError = state == TargetPreviewState.Error ? error : null;
        if (wasAcquiring != IsAcquiringPreview)
            OnPropertyChanged(nameof(IsAcquiringPreview));
        if (hadPreview != HasPreview)
            OnPropertyChanged(nameof(HasPreview));
        if (hadError != HasPreviewError)
            OnPropertyChanged(nameof(HasPreviewError));
    }

    private void SetStatus(string key, params object[] args)
    {
        _renderStatus = () => _localizer.Get(key, args);
        Status = _renderStatus();
    }

    private void SetError(Exception exception, string code)
    {
        _logger.LogError(exception, "Target selection failed.");
        _renderStatus = () => _messageResolver.Resolve(exception, code);
        Status = _renderStatus();
    }

    private string FormatElevatedStatus(WindowTarget blocked)
        => string.IsNullOrWhiteSpace(blocked.Title)
            ? _localizer.Get(ResourceKeys.WindowPicker_ElevatedStatusUntitled)
            : _localizer.Get(ResourceKeys.WindowPicker_ElevatedStatus, blocked.Title);

    private void OnCultureChanged(object? sender, EventArgs e)
    {
        Status = _renderStatus();
        NotifySelectionState();
    }

    private void UpdateSelectionHighlight()
    {
        try
        {
            _picker.Highlight(_awaitingRecognition && !_disposed && !IsPickingWindow && !_isSelectingRegion
                ? SelectedWindow : null);
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Failed to update the selected window outline.");
        }
    }

    private void NotifySelectionState()
    {
        OnPropertyChanged(nameof(TargetTitle));
        OnPropertyChanged(nameof(TargetStatus));
        OnPropertyChanged(nameof(PreviewError));
        OnPropertyChanged(nameof(SelectionButtonText));
        OnPropertyChanged(nameof(HasElevatedTargetHint));
        SelectWindowCommand.NotifyCanExecuteChanged();
        RetryPreviewCommand.NotifyCanExecuteChanged();
        RestartAsAdministratorCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(IsTargetReady));
    }
}

/// <summary>An owned frame handed directly to the view, never retained by the view model.</summary>
public sealed class WindowPreviewEventArgs(long version, ScreenRect bounds, CapturedFrame frame, bool animate) : EventArgs
{
    public long Version { get; } = version;
    public ScreenRect Bounds { get; } = bounds;
    public CapturedFrame Frame { get; } = frame;
    public bool Animate { get; } = animate;
}
