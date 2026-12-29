using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KotobaSenpai.Core.Geometry;
using KotobaSenpai.App.Resources;
using KotobaSenpai.Core.Overlay;
using KotobaSenpai.Core.TargetWindow;
using KotobaSenpai.Core.Errors;
using KotobaSenpai.Core.Logging;
using KotobaSenpai.Core.Localization;

namespace KotobaSenpai.App.ViewModels;

/// <summary>Owns target selection and the small static preview shared by recognition and onboarding.</summary>
public sealed partial class TargetSelectionViewModel : ObservableObject, IDisposable
{
    private readonly IStringLocalizer _localizer;
    private readonly IUserMessageResolver _messageResolver;
    private readonly ILogger _logger;
    private readonly ITargetWindowTracker _tracker;
    private readonly IWindowFrameCapture _capture;
    private readonly IAppElevationService _elevationService;
    private readonly Func<CapturedFrame, CapturedFrame> _createPreview;
    private bool _disposed;
    private bool _recognitionActive;
    private bool _isSelectingRegion;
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
    [ObservableProperty] private WindowTarget? _selectedWindow;
    [ObservableProperty] private string _status = string.Empty;
    [ObservableProperty] private CapturedFrame? _previewFrame;
    public bool IsTargetReady => SelectedWindow is not null && !_targetUnavailable;
    public bool IsAcquiringPreview => _acquiringPreview;
    /// <summary>Updates the status prompt after a window is selected.</summary>
    partial void OnSelectedWindowChanged(WindowTarget? value)
    {
        if (!_committingSelection) _selectionCancellation?.Cancel();
        InvalidatePreview();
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

        if (!Equals(SelectedWindow, value)) return;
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

    private void OnCultureChanged(object? sender, EventArgs e)
    {
        Status = _renderStatus();
        NotifySelectionState();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        UpdateSelectionHighlight();
        CancelWindowSelection();
        InvalidatePreview();
        _tracker.Changed -= OnTargetStateChanged;
        _localizer.CultureChanged -= OnCultureChanged;
    }

    private readonly IWindowPicker _picker;
    private readonly SynchronizationContext? _selectionContext = SynchronizationContext.Current;
    private readonly int _selectionThread = Environment.CurrentManagedThreadId;
    private CancellationTokenSource? _selectionCancellation;
    private bool _committingSelection;
    private bool _acquiringPreview;
    private bool _targetUnavailable;
    private bool _targetClosed;
    private bool _awaitingRecognition;
    private Exception? _previewError;
    private WindowTarget? _blockedElevatedTarget;

    public event EventHandler<WindowPreviewEventArgs>? PreviewReady;
    public long SelectionVersion { get; private set; }
    [ObservableProperty] private bool _isSelectingWindow;
    [ObservableProperty] private bool _isPickingWindow;
    [ObservableProperty] private bool _hasPreview;
    [ObservableProperty] private bool _hasPreviewError;

    public bool HasElevatedTargetHint => _blockedElevatedTarget is not null && !_elevationService.IsCurrentProcessElevated;

    public string TargetTitle => SelectedWindow is null ? _localizer.Get(ResourceKeys.WindowPicker_Empty)
        : string.IsNullOrWhiteSpace(SelectedWindow.Title) ? _localizer.Get(ResourceKeys.WindowPicker_Untitled) : SelectedWindow.Title;

    public string SelectionButtonText => _localizer.Get(SelectedWindow is null ? ResourceKeys.WindowPicker_Select : ResourceKeys.WindowPicker_Reselect);

    public string TargetStatus => IsPickingWindow
        ? _localizer.Get(ResourceKeys.WindowPicker_Picking)
        : _blockedElevatedTarget is { } blocked && !_elevationService.IsCurrentProcessElevated
            ? FormatElevatedStatus(blocked)
            : _localizer.Get(_targetClosed ? ResourceKeys.WindowPicker_Closed
                : _targetUnavailable ? ResourceKeys.WindowPicker_Unavailable
                : _acquiringPreview ? ResourceKeys.WindowPicker_Loading
                : HasPreviewError ? ResourceKeys.WindowPicker_PreviewFailed
                : SelectedWindow is null ? ResourceKeys.WindowPicker_EmptyHint : ResourceKeys.WindowPicker_Selected);

    public string PreviewError => _previewError is null ? string.Empty : _messageResolver.Resolve(_previewError, ErrorCodes.WindowCaptureFailed);

    private bool CanOperate() => !_disposed && !IsSelectingWindow;
    private bool CanRetryPreview() => CanOperate() && HasPreviewError && SelectedWindow is not null
        && !_targetUnavailable && !_recognitionActive;
    private bool CanRestartAsAdministrator() => CanOperate() && HasElevatedTargetHint;

    [RelayCommand(CanExecute = nameof(CanOperate))]
    private async Task SelectWindowAsync()
    {
        if (!CanOperate()) return;
        using var cancellation = new CancellationTokenSource();
        _selectionCancellation = cancellation;
        _blockedElevatedTarget = null;
        IsSelectingWindow = true;
        try
        {
            WindowTarget? target;
            IsPickingWindow = true;
            try { target = await _picker.PickAsync(cancellation.Token); }
            finally { IsPickingWindow = false; }
            if (cancellation.IsCancellationRequested || _disposed) return;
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
                if (Equals(SelectedWindow, target)) OnSelectedWindowChanged(target);
                else SelectedWindow = target;
            }
            finally { _committingSelection = false; }
            if (SelectedWindow is not null && !cancellation.IsCancellationRequested)
                await CapturePreviewAsync(animate: true, cancellation.Token);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested || _disposed) { }
        catch (Exception exception)
        {
            if (!cancellation.IsCancellationRequested && !_disposed) SetError(exception, ErrorCodes.WindowSelectionFailed);
        }
        finally
        {
            if (ReferenceEquals(_selectionCancellation, cancellation)) _selectionCancellation = null;
            IsPickingWindow = false;
            IsSelectingWindow = false;
            NotifySelectionState();
        }
    }

    [RelayCommand(CanExecute = nameof(CanRestartAsAdministrator))]
    private void RestartAsAdministrator()
    {
        if (!CanRestartAsAdministrator()) return;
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

    private string FormatElevatedStatus(WindowTarget blocked)
        => string.IsNullOrWhiteSpace(blocked.Title)
            ? _localizer.Get(ResourceKeys.WindowPicker_ElevatedStatusUntitled)
            : _localizer.Get(ResourceKeys.WindowPicker_ElevatedStatus, blocked.Title);

    [RelayCommand(CanExecute = nameof(CanRetryPreview))]
    private async Task RetryPreviewAsync()
    {
        if (!CanRetryPreview()) return;
        using var cancellation = new CancellationTokenSource();
        _selectionCancellation = cancellation;
        IsSelectingWindow = true;
        try { await CapturePreviewAsync(animate: false, cancellation.Token); }
        finally
        {
            if (ReferenceEquals(_selectionCancellation, cancellation)) _selectionCancellation = null;
            IsSelectingWindow = false;
            NotifySelectionState();
        }
    }

    private async Task CapturePreviewAsync(bool animate, CancellationToken cancellationToken)
    {
        var target = SelectedWindow;
        var version = SelectionVersion;
        if (target is null) return;
        _acquiringPreview = true;
        HasPreviewError = false;
        _previewError = null;
        NotifySelectionState();
        try
        {
            var before = _tracker.Refresh();
            if (before is not null && (before.Handle != target.Handle || !before.IsCapturable))
                throw new InvalidOperationException("The selected target is unavailable for preview.");
            var frame = await _capture.CaptureAsync(before?.Target ?? target, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (_disposed || version != SelectionVersion) return;
            var after = _tracker.Refresh();
            if (after is not null && (after.Handle != target.Handle || !after.IsCapturable
                || after.Bounds.Width != frame.Width || after.Bounds.Height != frame.Height))
                throw new InvalidOperationException("The target layout changed during preview acquisition.");
            PreviewFrame = _createPreview(frame);
            PreviewReady?.Invoke(this, new WindowPreviewEventArgs(version, after?.Bounds ?? target.Bounds, frame, animate));
            if (_disposed || version != SelectionVersion) return;
            HasPreview = true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested || _disposed || version != SelectionVersion)
        {
            if (!_disposed && version == SelectionVersion && SelectedWindow is not null) HasPreviewError = true;
        }
        catch (Exception exception)
        {
            if (!_disposed && !cancellationToken.IsCancellationRequested && version == SelectionVersion)
            {
                HasPreview = false;
                HasPreviewError = true;
                _previewError = exception;
                _logger.LogError(exception, "Failed to capture the selected window preview.");
            }
        }
        finally
        {
            // New recognition is disabled until this owner has stopped its preview-only capture.
            _capture.Stop();
            _acquiringPreview = false;
            NotifySelectionState();
        }
    }

    /// <summary>Cancels picking or preview work without changing an already committed selection.</summary>
    public void CancelWindowSelection() => _selectionCancellation?.Cancel();

    internal void ReportPresentationFailure(Exception exception)
        => _logger.LogError(exception, "Failed to present the window selection animation.");

    private void InvalidatePreview()
    {
        SelectionVersion++;
        HasPreview = false;
        PreviewFrame = null;
        HasPreviewError = false;
        _previewError = null;
        _targetClosed = false;
        _targetUnavailable = false;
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
        if (_disposed || SelectedWindow?.Handle != snapshot.Handle) return;
        if (!snapshot.IsValid)
        {
            // Closing the old target must not cancel an independent desktop picking session.
            var committing = _committingSelection;
            _committingSelection = IsPickingWindow;
            try { SelectedWindow = null; }
            finally { _committingSelection = committing; }
            _targetClosed = true;
        }
        else
        {
            _targetUnavailable = !snapshot.IsCapturable;
            if (_targetUnavailable && _acquiringPreview)
            {
                HasPreviewError = true;
                _selectionCancellation?.Cancel();
            }
        }
        UpdateSelectionHighlight();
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

    partial void OnIsSelectingWindowChanged(bool value) => NotifySelectionState();
    partial void OnIsPickingWindowChanged(bool value)
    {
        UpdateSelectionHighlight();
        NotifySelectionState();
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
