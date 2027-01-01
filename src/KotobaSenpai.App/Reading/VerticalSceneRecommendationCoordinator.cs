using System.ComponentModel;
using KotobaSenpai.App.Resources;
using KotobaSenpai.App.ViewModels;
using KotobaSenpai.Core.Assets;
using KotobaSenpai.Core.Localization;
using KotobaSenpai.Core.Ocr;
using KotobaSenpai.Core.Overlay;
using KotobaSenpai.Core.TargetWindow;
using KotobaSenpai.Core.Threading;

namespace KotobaSenpai.App.Reading;

/// <summary>
/// Observes Auto-mode OCR orientation evaluations, applies <see cref="VerticalSceneRecommendationPolicy"/>,
/// and coordinates both the floating overlay banner and the subtle RecognitionPage hint bar.
/// Delegates downloads, progress coalescing, cancellation, and shutdown draining to the shared
/// <see cref="OptionalAssetPackageItemViewModel"/> so banner, RecognitionPage, and Settings stay in sync.
/// </summary>
public sealed class VerticalSceneRecommendationCoordinator : IOcrOrientationObserver, IDisposable
{
    private readonly VerticalSceneRecommendationPolicy _policy;
    private readonly OcrOrientationPreferences _orientationPreferences;
    private readonly Func<bool> _isVerticalInstalled;
    private readonly IOverlayRenderer _overlay;
    private readonly IAssetPackageManager _packageManager;
    private readonly OptionalAssetPackageItemViewModel _verticalPackage;
    private readonly IAssetSettingsNavigator _settingsNavigator;
    private readonly IStringLocalizer _localizer;
    private readonly IUiThread _uiThread;
    private readonly object _gate = new();

    private WindowTarget? _activeTarget;
    private OverlayRecommendation? _lastPublishedSnapshot;
    private bool _isActive;
    private bool _disposed;

    public VerticalSceneRecommendationCoordinator(
        VerticalSceneRecommendationPolicy policy,
        OcrOrientationPreferences orientationPreferences,
        Func<bool> isVerticalInstalled,
        IOverlayRenderer overlay,
        IAssetPackageManager packageManager,
        OptionalAssetPackageItemViewModel verticalPackage,
        IAssetSettingsNavigator settingsNavigator,
        IStringLocalizer localizer,
        IUiThread uiThread)
    {
        _policy = policy ?? throw new ArgumentNullException(nameof(policy));
        _orientationPreferences = orientationPreferences ?? throw new ArgumentNullException(nameof(orientationPreferences));
        _isVerticalInstalled = isVerticalInstalled ?? throw new ArgumentNullException(nameof(isVerticalInstalled));
        _overlay = overlay ?? throw new ArgumentNullException(nameof(overlay));
        _packageManager = packageManager ?? throw new ArgumentNullException(nameof(packageManager));
        _verticalPackage = verticalPackage ?? throw new ArgumentNullException(nameof(verticalPackage));
        _settingsNavigator = settingsNavigator ?? throw new ArgumentNullException(nameof(settingsNavigator));
        _localizer = localizer ?? throw new ArgumentNullException(nameof(localizer));
        _uiThread = uiThread ?? throw new ArgumentNullException(nameof(uiThread));

        _verticalPackage.PropertyChanged += OnVerticalPackagePropertyChanged;
        _packageManager.PackageChanged += OnPackageChanged;
        _orientationPreferences.Changed += OnOrientationChanged;
        _localizer.CultureChanged += OnCultureChanged;
    }

    public event EventHandler? StateChanged;

    public bool IsActive
    {
        get { lock (_gate) return _isActive; }
    }

    public bool IsDownloading => _verticalPackage.IsInstalling;

    public bool HasError => _verticalPackage.HasError;

    public double? DownloadProgressPercent
        => _verticalPackage.IsInstalling && !_verticalPackage.IsInstallIndeterminate
            ? _verticalPackage.InstallProgress
            : null;

    public string Title => _localizer.Get(ResourceKeys.Recommendation_Vertical_Title);
    public string Message => _localizer.Get(ResourceKeys.Recommendation_Vertical_Message);
    public string DownloadLabel => _localizer.Get(ResourceKeys.Recommendation_Vertical_DownloadNow);
    public string OpenSettingsLabel => _localizer.Get(ResourceKeys.Recommendation_Vertical_OpenSettings);
    public string OptOutLabel => _localizer.Get(ResourceKeys.Recommendation_Vertical_OptOut);
    public string DismissLabel => _localizer.Get(ResourceKeys.Recommendation_Vertical_Dismiss);
    public string CancelLabel => _localizer.Get(ResourceKeys.Recommendation_Vertical_Cancel);

    public string StatusText
    {
        get
        {
            if (_verticalPackage.IsInstalling)
                return _verticalPackage.ProgressDetail;
            if (_verticalPackage.HasError)
                return _verticalPackage.Error;
            return string.Empty;
        }
    }

    public void OnOrientationEvaluated(WindowTarget target, OcrOrientationDecision decision)
        => OnOrientationEvaluatedCore(recognitionId: null, target, decision);

    public void OnOrientationEvaluated(Guid recognitionId, WindowTarget target, OcrOrientationDecision decision)
        => OnOrientationEvaluatedCore(recognitionId, target, decision);

    private void OnOrientationEvaluatedCore(Guid? recognitionId, WindowTarget target, OcrOrientationDecision decision)
    {
        ArgumentNullException.ThrowIfNull(target);
        bool isActive;
        bool sameTarget;
        lock (_gate)
        {
            if (_disposed)
                return;
            isActive = _isActive;
            sameTarget = _activeTarget?.Handle == target.Handle;
        }

        var installed = _isVerticalInstalled() || _verticalPackage.IsInstalled;
        var installing = _verticalPackage.IsInstalling;
        if (!_policy.ShouldRecommend(
                target.Handle.Value,
                decision,
                _orientationPreferences.Current,
                installed,
                installing,
                recognitionId))
        {
            return;
        }

        if (isActive && sameTarget)
            return;

        lock (_gate)
        {
            if (_disposed)
                return;
            _activeTarget = target;
            _isActive = true;
        }

        PublishShow();
    }

    public void StartDownload()
    {
        if (_disposed)
            return;

        if (_isVerticalInstalled() || _verticalPackage.IsInstalled)
        {
            Clear();
            return;
        }

        if (_verticalPackage.IsInstalling)
            return;

        var command = _verticalPackage.ShowUpdateButton
            ? _verticalPackage.UpdateCommand
            : _verticalPackage.InstallCommand;
        if (command.CanExecute(null))
            command.Execute(null);

        // Keep the recommendation visible while downloading if it was still active.
        if (IsActive)
            PublishShow();
    }

    public void CancelDownload()
    {
        if (_verticalPackage.IsInstalling && _verticalPackage.CancelCommand.CanExecute(null))
            _verticalPackage.CancelCommand.Execute(null);
    }

    public void OpenSettings()
    {
        // Hide the floating banner immediately while keeping any active download running in Settings.
        Clear();
        _settingsNavigator.NavigateTo(SettingsSection.VerticalOcr);
    }

    public void OptOut()
    {
        _policy.OptOutPermanently();
        Clear();
    }

    public void Dismiss()
    {
        WindowTarget? target;
        lock (_gate)
            target = _activeTarget;

        if (target is not null)
            _policy.DismissForSession(target.Handle.Value);

        Clear();
    }

    public void Clear()
    {
        bool shouldNotify;
        lock (_gate)
        {
            shouldNotify = _isActive || _activeTarget is not null;
            _activeTarget = null;
            _lastPublishedSnapshot = null;
            _isActive = false;
        }

        if (shouldNotify)
            PublishCleared();
    }

    public OverlayRecommendation? BuildSnapshot()
    {
        WindowTarget target;
        lock (_gate)
        {
            if (!_isActive || _activeTarget is not { } activeTarget)
                return null;
            target = activeTarget;
        }

        return new OverlayRecommendation(
            Target: target,
            Title: _localizer.Get(ResourceKeys.Recommendation_Vertical_Title),
            Message: _localizer.Get(ResourceKeys.Recommendation_Vertical_Message),
            DownloadLabel: _localizer.Get(ResourceKeys.Recommendation_Vertical_DownloadNow),
            OpenSettingsLabel: _localizer.Get(ResourceKeys.Recommendation_Vertical_OpenSettings),
            OptOutLabel: _localizer.Get(ResourceKeys.Recommendation_Vertical_OptOut),
            DismissLabel: _localizer.Get(ResourceKeys.Recommendation_Vertical_Dismiss),
            OnDownload: StartDownload,
            OnOpenSettings: OpenSettings,
            OnOptOut: OptOut,
            OnDismiss: Dismiss,
            IsDownloading: IsDownloading,
            DownloadProgressPercent: DownloadProgressPercent,
            StatusText: StatusText,
            IsError: HasError,
            CancelLabel: _localizer.Get(ResourceKeys.Recommendation_Vertical_Cancel),
            OnCancel: CancelDownload);
    }

    private void OnVerticalPackagePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_disposed)
            return;

        if ((_isVerticalInstalled() || _verticalPackage.IsInstalled) && IsActive)
        {
            Clear();
            return;
        }

        if (IsActive && e.PropertyName is
            nameof(OptionalAssetPackageItemViewModel.IsInstalling)
            or nameof(OptionalAssetPackageItemViewModel.InstallProgress)
            or nameof(OptionalAssetPackageItemViewModel.IsInstallIndeterminate)
            or nameof(OptionalAssetPackageItemViewModel.ProgressDetail)
            or nameof(OptionalAssetPackageItemViewModel.Error)
            or nameof(OptionalAssetPackageItemViewModel.HasError)
            or nameof(OptionalAssetPackageItemViewModel.State)
            or "")
        {
            PublishUpdateIfVisible();
        }
    }

    private void OnPackageChanged(object? sender, string packageId)
    {
        if (!string.Equals(packageId, AssetPackageIds.OcrVerticalNdlocr, StringComparison.Ordinal))
            return;

        if (_isVerticalInstalled() || _verticalPackage.IsInstalled)
            Clear();
    }

    private void OnOrientationChanged(object? sender, EventArgs e)
    {
        if (_orientationPreferences.Current != OcrOrientationMode.Auto)
            Clear();
    }

    private void OnCultureChanged(object? sender, EventArgs e)
    {
        // Refresh RecognitionPage text and update the banner ONLY if already visible; never re-open an auto-hidden banner.
        PublishUpdateIfVisible();
    }

    private void PublishShow()
    {
        _uiThread.Post(() =>
        {
            if (_disposed)
                return;

            if (BuildSnapshot() is { } snapshot)
            {
                _lastPublishedSnapshot = snapshot;
                _overlay.ShowRecommendation(snapshot);
            }

            StateChanged?.Invoke(this, EventArgs.Empty);
        });
    }

    private void PublishUpdateIfVisible()
    {
        _uiThread.Post(() =>
        {
            if (_disposed)
                return;

            if (BuildSnapshot() is { } snapshot)
            {
                if (HasSamePresentation(_lastPublishedSnapshot, snapshot))
                    return;
                _lastPublishedSnapshot = snapshot;
                _overlay.UpdateRecommendationIfVisible(snapshot);
            }

            StateChanged?.Invoke(this, EventArgs.Empty);
        });
    }

    private static bool HasSamePresentation(OverlayRecommendation? previous, OverlayRecommendation current)
        => previous is not null
            && previous.Target == current.Target
            && string.Equals(previous.Title, current.Title, StringComparison.Ordinal)
            && string.Equals(previous.Message, current.Message, StringComparison.Ordinal)
            && string.Equals(previous.DownloadLabel, current.DownloadLabel, StringComparison.Ordinal)
            && string.Equals(previous.OpenSettingsLabel, current.OpenSettingsLabel, StringComparison.Ordinal)
            && string.Equals(previous.OptOutLabel, current.OptOutLabel, StringComparison.Ordinal)
            && string.Equals(previous.DismissLabel, current.DismissLabel, StringComparison.Ordinal)
            && string.Equals(previous.CancelLabel, current.CancelLabel, StringComparison.Ordinal)
            && previous.IsDownloading == current.IsDownloading
            && previous.DownloadProgressPercent == current.DownloadProgressPercent
            && string.Equals(previous.StatusText, current.StatusText, StringComparison.Ordinal)
            && previous.IsError == current.IsError;

    private void PublishCleared()
    {
        _uiThread.Post(() =>
        {
            if (_disposed)
                return;

            _overlay.HideRecommendation();
            StateChanged?.Invoke(this, EventArgs.Empty);
        });
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            _activeTarget = null;
            _lastPublishedSnapshot = null;
            _isActive = false;
        }

        _verticalPackage.PropertyChanged -= OnVerticalPackagePropertyChanged;
        _packageManager.PackageChanged -= OnPackageChanged;
        _orientationPreferences.Changed -= OnOrientationChanged;
        _localizer.CultureChanged -= OnCultureChanged;
    }
}
