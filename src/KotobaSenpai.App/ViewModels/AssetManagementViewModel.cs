using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KotobaSenpai.App.Resources;
using KotobaSenpai.Core.Assets;
using KotobaSenpai.Core.Errors;
using KotobaSenpai.Core.Localization;
using KotobaSenpai.Core.Logging;
using KotobaSenpai.Core.Threading;

namespace KotobaSenpai.App.ViewModels;

/// <summary>
/// Captures a locale-neutral error state so switching UI culture immediately re-localizes visible messages.
/// </summary>
internal sealed record AssetErrorState(Exception? Failure, string? FallbackCode, string? ResourceKey)
{
    public string Resolve(IStringLocalizer localizer, IUserMessageResolver messages)
    {
        if (ResourceKey is not null)
            return localizer.Get(ResourceKey);
        if (Failure is not null && FallbackCode is not null)
            return messages.Resolve(Failure, FallbackCode);
        return string.Empty;
    }

    public static AssetErrorState FromKey(string resourceKey) => new(null, null, resourceKey);
    public static AssetErrorState FromException(Exception failure, string fallbackCode) => new(failure, fallbackCode, null);
}

/// <summary>
/// Presentation state for an optional feature card (Voice Pack or Vertical OCR Pack),
/// aggregating one or more single-upstream optional asset packages.
/// Never exposes any external zip import action.
/// </summary>
public sealed partial class OptionalAssetPackageItemViewModel : ObservableObject, IDisposable
{
    private readonly IAssetPackageManager _manager;
    private readonly IStringLocalizer _localizer;
    private readonly IUserMessageResolver _messages;
    private readonly IUiThread _uiThread;
    private readonly ILogger _logger;
    private readonly Action _onStateChanged;
    private readonly object _gate = new();
    private readonly CancellationTokenSource _disposeCts = new();

    private volatile IReadOnlyList<AssetPackageStatus> _memberStatuses;
    private CancellationTokenSource? _activeCts;
    private AssetInstallStage? _installStage;
    private long _bytesReceived;
    private long _totalBytes;
    private AssetErrorState? _errorState;
    private bool _isSelectedForOnboarding;
    private bool _isInstalling;
    private bool _isUninstalling;
    private bool _disposed;
    private int _progressPostPending;

    public OptionalAssetPackageItemViewModel(
        string primaryPackageId,
        IReadOnlyList<AssetPackageStatus> initialStatuses,
        IAssetPackageManager manager,
        IStringLocalizer localizer,
        IUserMessageResolver messages,
        IUiThread uiThread,
        ILogger logger,
        Action onStateChanged)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(primaryPackageId);
        ArgumentNullException.ThrowIfNull(initialStatuses);
        if (initialStatuses.Count == 0)
            throw new ArgumentException("At least one member status is required.", nameof(initialStatuses));

        PackageId = primaryPackageId;
        MemberPackageIds = initialStatuses.Select(s => s.Definition.Id).ToArray();
        _memberStatuses = initialStatuses.ToArray();
        _manager = manager ?? throw new ArgumentNullException(nameof(manager));
        _localizer = localizer ?? throw new ArgumentNullException(nameof(localizer));
        _messages = messages ?? throw new ArgumentNullException(nameof(messages));
        _uiThread = uiThread ?? throw new ArgumentNullException(nameof(uiThread));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _onStateChanged = onStateChanged ?? throw new ArgumentNullException(nameof(onStateChanged));
    }

    public string PackageId { get; }

    public IReadOnlyList<string> MemberPackageIds { get; }

    public string Title => _localizer.Get(PackageId switch
    {
        AssetPackageIds.TtsVoicevoxNemo => ResourceKeys.Assets_VoicePackTitle,
        AssetPackageIds.OcrVerticalNdlocr => ResourceKeys.Assets_VerticalOcrTitle,
        _ => ResourceKeys.Assets_CoreTitle,
    });

    public string Description => _localizer.Get(PackageId switch
    {
        AssetPackageIds.TtsVoicevoxNemo => ResourceKeys.Assets_VoicePackDescription,
        AssetPackageIds.OcrVerticalNdlocr => ResourceKeys.Assets_VerticalOcrDescription,
        _ => ResourceKeys.Assets_CoreDescription,
    });

    public string AttributionNotice => PackageId == AssetPackageIds.OcrVerticalNdlocr
        ? _localizer.Get(ResourceKeys.Ocr_VerticalModelAttribution)
        : string.Empty;

    public bool HasAttributionNotice => AttributionNotice.Length > 0;

    public AssetPackageState State => ComputeAggregateState(_memberStatuses);

    public bool HasInstalledPayload => _memberStatuses.Any(s => s.Installed is not null);

    public bool IsInstalled => State is AssetPackageState.Installed or AssetPackageState.UpdateAvailable;

    public bool IsUpdateAvailable => State == AssetPackageState.UpdateAvailable;

    public bool NeedsUpgrade => State == AssetPackageState.UpgradeRequired;

    public bool ShowOnboardingOption => !IsInstalled;

    public long DisplaySizeBytes
    {
        get
        {
            var statuses = _memberStatuses;
            var state = ComputeAggregateState(statuses);
            if (state != AssetPackageState.Installed)
            {
                return statuses
                    .Where(s => s.State != AssetPackageState.Installed)
                    .Sum(s => Math.Max(0L, s.LatestCompatibleRelease?.SizeBytes ?? s.Installed?.SizeBytes ?? 0L));
            }
            return statuses.Sum(s => Math.Max(0L, s.Installed?.SizeBytes ?? s.LatestCompatibleRelease?.SizeBytes ?? 0L));
        }
    }

    public string SizeText => AssetManagementViewModel.FormatBytes(DisplaySizeBytes);

    public bool HasSizeText => SizeText.Length > 0;

    public bool IsInstalling
    {
        get
        {
            lock (_gate)
                return _isInstalling;
        }
    }

    public bool IsUninstalling
    {
        get
        {
            lock (_gate)
                return _isUninstalling;
        }
    }

    public bool IsBusy
    {
        get
        {
            lock (_gate)
                return _isInstalling || _isUninstalling;
        }
    }

    public double InstallProgress
    {
        get
        {
            lock (_gate)
            {
                return _totalBytes > 0
                    ? Math.Clamp(100.0 * _bytesReceived / _totalBytes, 0.0, 100.0)
                    : 0.0;
            }
        }
    }

    public bool IsInstallIndeterminate
    {
        get
        {
            lock (_gate)
                return _isInstalling && _totalBytes <= 0;
        }
    }

    public string ProgressDetail
    {
        get
        {
            lock (_gate)
            {
                if (!_isInstalling)
                    return string.Empty;
                var stage = AssetManagementViewModel.FormatStage(_localizer, _installStage);
                if (_totalBytes > 0 && _installStage == AssetInstallStage.Downloading)
                {
                    return $"{stage} ({AssetManagementViewModel.FormatBytes(_bytesReceived)} / {AssetManagementViewModel.FormatBytes(_totalBytes)})";
                }
                return stage;
            }
        }
    }

    public string StatusText
    {
        get
        {
            if (IsInstalling)
                return ProgressDetail;

            var statuses = _memberStatuses;
            var state = ComputeAggregateState(statuses);
            var primary = GetPrimaryStatus(statuses);
            return state switch
            {
                AssetPackageState.Installed => FormatVersionStatus(ResourceKeys.Assets_StateInstalled, primary.Installed?.Version),
                AssetPackageState.UpdateAvailable => primary.State == AssetPackageState.UpdateAvailable
                    ? FormatUpdateStatus(primary.Installed?.Version, primary.LatestCompatibleRelease?.Version)
                    : _localizer.Get(ResourceKeys.Assets_StateUpdateAvailable),
                AssetPackageState.UpgradeRequired => _localizer.Get(ResourceKeys.Assets_StateUpgradeRequired),
                _ => _localizer.Get(ResourceKeys.Assets_StateNotInstalled),
            };
        }
    }

    public string Error
    {
        get
        {
            AssetErrorState? error;
            lock (_gate)
                error = _errorState;
            return error is null ? string.Empty : error.Resolve(_localizer, _messages);
        }
    }

    public bool HasError => Error.Length > 0;

    public bool IsSelectedForOnboarding
    {
        get => _isSelectedForOnboarding;
        set
        {
            if (SetProperty(ref _isSelectedForOnboarding, value))
                _onStateChanged();
        }
    }

    public bool ShowInstallButton => !IsBusy && State == AssetPackageState.NotInstalled;

    public bool ShowUpdateButton => !IsBusy && State is AssetPackageState.UpdateAvailable or AssetPackageState.UpgradeRequired;

    public bool ShowCancelButton => IsInstalling;

    public bool ShowUninstallButton => !IsBusy && HasInstalledPayload;

    public bool ShowRetryInError => HasError && !IsBusy;

    public bool HasAnyUpdate
    {
        get
        {
            var statuses = _memberStatuses;
            return statuses.Any(s => s.Installed is not null
                && s.State is AssetPackageState.UpdateAvailable or AssetPackageState.UpgradeRequired);
        }
    }

    [RelayCommand]
    private Task InstallAsync() => InstallOrUpgradeAsync();

    [RelayCommand]
    private Task UpdateAsync() => InstallOrUpgradeAsync();

    [RelayCommand]
    private void Cancel() => CancelActive();

    [RelayCommand]
    private async Task UninstallAsync()
    {
        CancellationTokenSource? cts = null;
        lock (_gate)
        {
            if (_disposed || _isInstalling || _isUninstalling || !HasInstalledPayload)
                return;
            try
            {
                cts = CancellationTokenSource.CreateLinkedTokenSource(_disposeCts.Token);
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            _activeCts = cts;
            _errorState = null;
            _isUninstalling = true;
            _installStage = null;
            _bytesReceived = 0;
            _totalBytes = 0;
        }

        PostNotifyAll();
        try
        {
            var installedIds = _memberStatuses
                .Where(s => s.Installed is not null)
                .Select(s => s.Definition.Id)
                .ToArray();
            foreach (var memberId in installedIds)
            {
                cts.Token.ThrowIfCancellationRequested();
                await _manager.UninstallOptionalPackageAsync(memberId, cts.Token);
            }
            ApplyStatuses(ReadLatestMemberStatuses());
        }
        catch (OperationCanceledException)
        {
            // Ignore cancellation triggered during shutdown.
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Failed to uninstall optional asset package '{0}': {1}", PackageId, ex.Message);
            lock (_gate)
                _errorState = AssetErrorState.FromException(ex, ErrorCodes.AssetInstallFailed);
            ApplyStatuses(ReadLatestMemberStatuses());
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_activeCts, cts))
                    _activeCts = null;
                _isUninstalling = false;
            }
            cts.Dispose();
            PostNotifyAll();
        }
    }

    /// <summary>Runs install or upgrade for pending member packages only and returns true on success.</summary>
    internal async Task<bool> InstallOrUpgradeInternalAsync(CancellationToken callerToken = default)
    {
        var snapshot = _memberStatuses;
        var pending = snapshot
            .Where(s => s.State != AssetPackageState.Installed)
            .ToArray();
        if (pending.Length == 0)
            return IsInstalled;

        var expectedTotalBytes = pending.Sum(s => Math.Max(0L, s.LatestCompatibleRelease?.SizeBytes ?? 0L));

        CancellationTokenSource? cts = null;
        lock (_gate)
        {
            if (_disposed || _isInstalling || _isUninstalling)
                return IsInstalled;

            try
            {
                cts = CancellationTokenSource.CreateLinkedTokenSource(callerToken, _disposeCts.Token);
            }
            catch (ObjectDisposedException)
            {
                return false;
            }
            _activeCts = cts;
            _isInstalling = true;
            _errorState = null;
            _installStage = AssetInstallStage.Probing;
            _bytesReceived = 0;
            _totalBytes = expectedTotalBytes;
        }

        PostNotifyAll();

        try
        {
            long completedBytes = 0;
            for (var i = 0; i < pending.Length; i++)
            {
                cts.Token.ThrowIfCancellationRequested();
                var member = pending[i];
                var memberExpected = Math.Max(0L, member.LatestCompatibleRelease?.SizeBytes ?? 0L);
                var offsetBytes = completedBytes;

                var syncProgress = new AssetManagementViewModel.SynchronousProgress<AssetInstallProgress>(update =>
                {
                    if (update.Stage == AssetInstallStage.Completed)
                        return;
                    lock (_gate)
                    {
                        if (_disposed || !_isInstalling)
                            return;
                        _installStage = update.Stage;
                        if (pending.Length == 1)
                        {
                            _bytesReceived = update.BytesReceived;
                            if (update.TotalBytes is long singleTotal && singleTotal > 0)
                                _totalBytes = singleTotal;
                        }
                        else if (expectedTotalBytes > 0)
                        {
                            // Do not mix raw unknown-size bytes into an expected-total aggregate counter.
                            long currentBytes;
                            if (memberExpected > 0 && update.TotalBytes is long memberTotal && memberTotal > 0)
                            {
                                currentBytes = (long)Math.Round(
                                    memberExpected * Math.Clamp((double)update.BytesReceived / memberTotal, 0.0, 1.0));
                            }
                            else
                            {
                                currentBytes = memberExpected > 0
                                    ? Math.Min(update.BytesReceived, memberExpected)
                                    : 0L;
                            }
                            _bytesReceived = offsetBytes + currentBytes;
                            _totalBytes = expectedTotalBytes;
                        }
                        else
                        {
                            _bytesReceived = offsetBytes + update.BytesReceived;
                            if (update.TotalBytes is long total && total > 0)
                                _totalBytes = offsetBytes + total;
                        }
                    }
                    PostProgress();
                });

                await _manager.InstallOrUpgradePackageAsync(member.Definition.Id, syncProgress, cts.Token);
                completedBytes += memberExpected;
            }

            ApplyStatuses(ReadLatestMemberStatuses());
            return true;
        }
        catch (OperationCanceledException)
        {
            lock (_gate)
                _errorState = AssetErrorState.FromKey(ResourceKeys.Assets_InstallCancelled);
            ApplyStatuses(ReadLatestMemberStatuses());
            return false;
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Failed to install optional asset package '{0}': {1}", PackageId, ex.Message);
            lock (_gate)
                _errorState = AssetErrorState.FromException(ex, ErrorCodes.AssetDownloadFailed);
            ApplyStatuses(ReadLatestMemberStatuses());
            return false;
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_activeCts, cts))
                    _activeCts = null;
                _isInstalling = false;
                _installStage = null;
                _bytesReceived = 0;
                _totalBytes = 0;
            }
            cts.Dispose();
            PostNotifyAll();
        }
    }

    private Task InstallOrUpgradeAsync() => InstallOrUpgradeInternalAsync();

    internal void ApplyStatuses(IReadOnlyList<AssetPackageStatus> statuses)
    {
        ArgumentNullException.ThrowIfNull(statuses);
        if (statuses.Count == 0)
            return;

        _memberStatuses = statuses.ToArray();
        if (State == AssetPackageState.Installed)
        {
            lock (_gate)
                _errorState = null;
        }
        PostNotifyAll();
    }

    private AssetPackageStatus[] ReadLatestMemberStatuses()
        => MemberPackageIds.Select(_manager.GetStatus).ToArray();

    private AssetPackageStatus GetPrimaryStatus(IReadOnlyList<AssetPackageStatus> statuses)
        => statuses.FirstOrDefault(s => string.Equals(s.Definition.Id, PackageId, StringComparison.Ordinal))
            ?? statuses[0];

    private static AssetPackageState ComputeAggregateState(IReadOnlyList<AssetPackageStatus> statuses)
    {
        if (statuses.Any(s => s.State == AssetPackageState.UpgradeRequired))
            return AssetPackageState.UpgradeRequired;
        if (statuses.Any(s => s.State == AssetPackageState.NotInstalled))
            return AssetPackageState.NotInstalled;
        if (statuses.Any(s => s.State == AssetPackageState.UpdateAvailable))
            return AssetPackageState.UpdateAvailable;
        return AssetPackageState.Installed;
    }

    internal void RefreshLanguage() => NotifyAll();

    internal void CancelActive()
    {
        CancellationTokenSource? cts;
        lock (_gate)
            cts = _activeCts;
        AssetManagementViewModel.SafeCancel(cts);
    }

    public void Dispose()
    {
        CancellationTokenSource? active;
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            active = _activeCts;
        }

        // Cancel lifetime token and snapshot active token without disposing per-operation CTS
        // (each operation's own finally block owns disposal of its linked CTS).
        AssetManagementViewModel.SafeCancel(_disposeCts);
        AssetManagementViewModel.SafeCancel(active);
    }

    private string FormatVersionStatus(string key, string? version)
        => string.IsNullOrWhiteSpace(version)
            ? _localizer.Get(key)
            : $"{_localizer.Get(key)} · v{version}";

    private string FormatUpdateStatus(string? installedVersion, string? latestVersion)
        => !string.IsNullOrWhiteSpace(installedVersion) && !string.IsNullOrWhiteSpace(latestVersion)
            ? _localizer.Get(ResourceKeys.Assets_StateUpdateAvailableVersion, installedVersion, latestVersion)
            : _localizer.Get(ResourceKeys.Assets_StateUpdateAvailable);

    private void PostProgress()
    {
        if (Interlocked.Exchange(ref _progressPostPending, 1) != 0)
            return;

        _uiThread.Post(() =>
        {
            Interlocked.Exchange(ref _progressPostPending, 0);
            lock (_gate)
            {
                if (_disposed)
                    return;
            }
            OnPropertyChanged(nameof(InstallProgress));
            OnPropertyChanged(nameof(IsInstallIndeterminate));
            OnPropertyChanged(nameof(ProgressDetail));
            OnPropertyChanged(nameof(StatusText));
        });
    }

    private void PostNotifyAll()
    {
        _uiThread.Post(() =>
        {
            lock (_gate)
            {
                if (_disposed)
                    return;
            }
            NotifyAll();
        });
    }

    private void NotifyAll()
    {
        foreach (var name in new[]
        {
            nameof(Title), nameof(Description), nameof(AttributionNotice), nameof(HasAttributionNotice),
            nameof(State), nameof(HasInstalledPayload), nameof(IsInstalled), nameof(IsUpdateAvailable),
            nameof(NeedsUpgrade), nameof(ShowOnboardingOption), nameof(DisplaySizeBytes), nameof(SizeText),
            nameof(HasSizeText), nameof(IsInstalling), nameof(IsUninstalling), nameof(IsBusy),
            nameof(InstallProgress), nameof(IsInstallIndeterminate),
            nameof(ProgressDetail), nameof(StatusText), nameof(Error), nameof(HasError),
            nameof(ShowInstallButton), nameof(ShowUpdateButton), nameof(ShowCancelButton),
            nameof(ShowUninstallButton), nameof(ShowRetryInError), nameof(HasAnyUpdate),
        })
        {
            OnPropertyChanged(name);
        }
        _onStateChanged();
    }
}

/// <summary>
/// Single source of truth for onboarding and Settings asset management backed by <see cref="IAssetPackageManager"/>.
/// Presents the 7 Core packages as one indivisible non-uninstallable bundle and the 3 Optional packages grouped
/// into 2 feature cards (Voice Pack and Vertical OCR Pack).
/// Never exposes any external zip import functionality.
/// </summary>
public sealed partial class AssetManagementViewModel : ObservableObject, IDisposable
{
    private static readonly (string PrimaryPackageId, IReadOnlyList<string> MemberPackageIds)[] OptionalFeatureGroups =
    [
        (AssetPackageIds.TtsVoicevoxNemo, AssetPackageIds.VoicePackPackageIds),
        (AssetPackageIds.OcrVerticalNdlocr, AssetPackageIds.VerticalOcrPackageIds),
    ];
    private readonly IAssetPackageManager _manager;
    private readonly IStringLocalizer _localizer;
    private readonly IUserMessageResolver _messages;
    private readonly IUiThread _uiThread;
    private readonly ILogger _logger;
    private readonly object _gate = new();
    private readonly CancellationTokenSource _disposeCts = new();

    private volatile IReadOnlyList<AssetPackageStatus> _coreStatuses = [];
    private CancellationTokenSource? _coreCts;
    private CancellationTokenSource? _onboardingCts;
    private AssetInstallStage? _coreStage;
    private int _coreCompletedPackages;
    private int _coreTotalPackages;
    private long _coreBytesReceived;
    private long _coreTotalBytes;
    private AssetErrorState? _coreErrorState;
    private bool _isCoreInstalling;
    private bool _isCheckingUpdates;
    private bool _hasCheckedUpdates;
    private AssetErrorState? _updateCheckErrorState;
    private bool _isOnboardingSetupRunning;
    private bool _disposed;
    private int _progressPostPending;

    public AssetManagementViewModel(
        IAssetPackageManager manager,
        IStringLocalizer localizer,
        IUserMessageResolver messages,
        IUiThread uiThread,
        ILogger logger)
    {
        _manager = manager ?? throw new ArgumentNullException(nameof(manager));
        _localizer = localizer ?? throw new ArgumentNullException(nameof(localizer));
        _messages = messages ?? throw new ArgumentNullException(nameof(messages));
        _uiThread = uiThread ?? throw new ArgumentNullException(nameof(uiThread));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        var statuses = _manager.GetStatuses();
        _coreStatuses = FilterCore(statuses);

        OptionalPackages = OptionalFeatureGroups
            .Select(group => new OptionalAssetPackageItemViewModel(
                group.PrimaryPackageId,
                SelectMemberStatuses(statuses, group.MemberPackageIds),
                _manager, _localizer, _messages, _uiThread, _logger, NotifyAggregateState))
            .ToArray();

        _manager.PackageChanged += OnPackageChanged;
        _manager.CatalogRefreshed += OnCatalogRefreshed;
        _localizer.CultureChanged += OnCultureChanged;
    }

    public IReadOnlyList<OptionalAssetPackageItemViewModel> OptionalPackages { get; }

    public AssetPackageState CoreState => ComputeCoreState(_coreStatuses);

    public bool IsCoreReady => CoreState is AssetPackageState.Installed or AssetPackageState.UpdateAvailable;

    public bool NeedsCoreDownload => CoreState is AssetPackageState.NotInstalled or AssetPackageState.UpgradeRequired;

    public bool NeedsCoreUpgrade => CoreState == AssetPackageState.UpgradeRequired;

    public bool HasCoreUpdate => CoreState == AssetPackageState.UpdateAvailable;

    public bool IsAnyOptionalInstalling => OptionalPackages.Any(item => item.IsInstalling);

    public bool HasAnyUpdates =>
        CoreState is AssetPackageState.UpdateAvailable or AssetPackageState.UpgradeRequired
        || OptionalPackages.Any(item => item.HasAnyUpdate);

    public long CoreDownloadBytes
    {
        get
        {
            var statuses = _coreStatuses;
            var state = ComputeCoreState(statuses);
            if (state != AssetPackageState.Installed)
            {
                return statuses
                    .Where(s => s.State != AssetPackageState.Installed)
                    .Sum(s => Math.Max(0L, s.LatestCompatibleRelease?.SizeBytes ?? 0L));
            }
            return statuses.Sum(s => Math.Max(0L, s.Installed?.SizeBytes ?? 0L));
        }
    }

    public string CoreSizeText => FormatBytes(CoreDownloadBytes);

    public bool HasCoreSizeText => CoreSizeText.Length > 0;

    public string CoreTitle => _localizer.Get(ResourceKeys.Assets_CoreTitle);

    public string CoreDescription => _localizer.Get(
        NeedsCoreUpgrade ? ResourceKeys.Assets_CoreUpgradeDescription : ResourceKeys.Assets_CoreDescription);

    public string CoreRequiredBadge => _localizer.Get(ResourceKeys.Assets_RequiredBadge);

    public string CoreActionText => CoreState switch
    {
        AssetPackageState.NotInstalled => _localizer.Get(ResourceKeys.Assets_ActionDownload),
        AssetPackageState.UpdateAvailable or AssetPackageState.UpgradeRequired => _localizer.Get(ResourceKeys.Assets_ActionUpdate),
        _ => string.Empty,
    };

    public bool ShowCoreActionButton =>
        !IsCoreInstalling
        && CoreState is AssetPackageState.NotInstalled or AssetPackageState.UpdateAvailable or AssetPackageState.UpgradeRequired;

    public bool ShowCoreCancelButton => IsCoreInstalling;

    public bool IsCoreInstalling
    {
        get
        {
            lock (_gate)
                return _isCoreInstalling;
        }
    }

    public double CoreInstallProgress
    {
        get
        {
            lock (_gate)
            {
                return _coreTotalBytes > 0
                    ? Math.Clamp(100.0 * _coreBytesReceived / _coreTotalBytes, 0.0, 100.0)
                    : 0.0;
            }
        }
    }

    public bool IsCoreInstallIndeterminate
    {
        get
        {
            lock (_gate)
                return _isCoreInstalling && _coreTotalBytes <= 0;
        }
    }

    public string CoreProgressDetail
    {
        get
        {
            lock (_gate)
            {
                if (!_isCoreInstalling)
                    return string.Empty;
                var stage = _coreStage == AssetInstallStage.Completed && _coreCompletedPackages < _coreTotalPackages
                    ? _localizer.Get(ResourceKeys.Assets_StagePreparing)
                    : FormatStage(_localizer, _coreStage);
                var countText = _coreTotalPackages > 0
                    ? string.Create(CultureInfo.InvariantCulture, $" ({Math.Min(_coreCompletedPackages + 1, _coreTotalPackages)}/{_coreTotalPackages})")
                    : string.Empty;
                if (_coreTotalBytes > 0 && _coreStage == AssetInstallStage.Downloading)
                {
                    return $"{stage}{countText} — {FormatBytes(_coreBytesReceived)} / {FormatBytes(_coreTotalBytes)}";
                }
                return $"{stage}{countText}";
            }
        }
    }

    public string CoreStatusText
    {
        get
        {
            if (IsCoreInstalling)
                return CoreProgressDetail;

            return CoreState switch
            {
                AssetPackageState.Installed => _localizer.Get(ResourceKeys.Assets_StateInstalled),
                AssetPackageState.UpdateAvailable => _localizer.Get(ResourceKeys.Assets_StateUpdateAvailable),
                AssetPackageState.UpgradeRequired => _localizer.Get(ResourceKeys.Assets_StateUpgradeRequired),
                _ => _localizer.Get(ResourceKeys.Assets_StateNotInstalled),
            };
        }
    }

    public string CoreError
    {
        get
        {
            AssetErrorState? error;
            lock (_gate)
                error = _coreErrorState;
            return error is null ? string.Empty : error.Resolve(_localizer, _messages);
        }
    }

    public bool HasCoreError => CoreError.Length > 0;

    public bool IsCheckingUpdates => _isCheckingUpdates;

    public bool CanCheckForUpdates => !_isCheckingUpdates && !IsCoreInstalling;

    public string UpdateCheckStatusText
    {
        get
        {
            if (_isCheckingUpdates)
                return _localizer.Get(ResourceKeys.Assets_CheckingUpdates);
            AssetErrorState? error;
            lock (_gate)
                error = _updateCheckErrorState;
            if (error is not null)
                return error.Resolve(_localizer, _messages);
            if (!_hasCheckedUpdates)
                return string.Empty;
            return _localizer.Get(HasAnyUpdates
                ? ResourceKeys.Assets_UpdatesAvailableSummary
                : ResourceKeys.Assets_UpToDateSummary);
        }
    }

    public bool HasUpdateCheckStatusText => UpdateCheckStatusText.Length > 0;

    public bool IsOnboardingSetupRunning
    {
        get
        {
            lock (_gate)
                return _isOnboardingSetupRunning;
        }
    }

    public bool HasSelectedOptionalPackages => OptionalPackages.Any(item => item.ShowOnboardingOption && item.IsSelectedForOnboarding);

    public string OnboardingPrimaryButtonText => NeedsCoreUpgrade
        ? _localizer.Get(ResourceKeys.Assets_UpdateAndContinue)
        : _localizer.Get(ResourceKeys.Assets_DownloadAndContinue);

    [RelayCommand]
    private async Task CheckForUpdatesAsync()
    {
        CancellationTokenSource? cts = null;
        lock (_gate)
        {
            if (_disposed || _isCheckingUpdates)
                return;
            try
            {
                cts = CancellationTokenSource.CreateLinkedTokenSource(_disposeCts.Token);
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            _isCheckingUpdates = true;
            _updateCheckErrorState = null;
        }

        PostNotifyAll();
        try
        {
            await _manager.RefreshCatalogAsync(cts.Token);
            _hasCheckedUpdates = true;
            RefreshStatusesCore();
        }
        catch (OperationCanceledException)
        {
            // Ignore cancellation triggered during shutdown.
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Failed to refresh asset catalog: {0}", ex.Message);
            lock (_gate)
                _updateCheckErrorState = AssetErrorState.FromException(ex, ErrorCodes.AssetCatalogUnavailable);
        }
        finally
        {
            lock (_gate)
                _isCheckingUpdates = false;
            cts.Dispose();
            PostNotifyAll();
        }
    }

    [RelayCommand]
    private Task InstallOrUpdateCoreAsync() => InstallOrUpdateCoreInternalAsync();

    [RelayCommand]
    private void CancelCoreInstall()
    {
        CancellationTokenSource? coreCts;
        lock (_gate)
            coreCts = _coreCts;
        SafeCancel(coreCts);
    }

    /// <summary>
    /// Downloads Core first with unified progress; if Core succeeds, downloads checked optional packs.
    /// Optional pack failures are captured inline on the offending item and never throw or block onboarding.
    /// Returns true when Core is ready and all selected optional packs succeeded.
    /// </summary>
    public async Task<bool> InstallSelectedForOnboardingAsync(CancellationToken cancellationToken = default)
    {
        CancellationTokenSource? cts = null;
        lock (_gate)
        {
            if (_disposed || _isOnboardingSetupRunning)
                return IsCoreReady;
            try
            {
                cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _disposeCts.Token);
            }
            catch (ObjectDisposedException)
            {
                return false;
            }
            _onboardingCts = cts;
            _isOnboardingSetupRunning = true;
        }

        PostNotifyAll();
        try
        {
            if (!IsCoreReady)
            {
                var coreOk = await InstallOrUpdateCoreInternalAsync(cts.Token);
                if (!coreOk || !IsCoreReady)
                    return false;
            }

            var selected = OptionalPackages
                .Where(item => item.ShowOnboardingOption && item.IsSelectedForOnboarding)
                .ToArray();

            var allOptionalOk = true;
            foreach (var item in selected)
            {
                if (cts.Token.IsCancellationRequested)
                {
                    allOptionalOk = false;
                    break;
                }

                var ok = await item.InstallOrUpgradeInternalAsync(cts.Token);
                if (!ok)
                    allOptionalOk = false;
            }

            return allOptionalOk;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_onboardingCts, cts))
                    _onboardingCts = null;
                _isOnboardingSetupRunning = false;
            }
            cts.Dispose();
            PostNotifyAll();
        }
    }

    public void CancelAllActiveInstalls()
    {
        CancellationTokenSource? onboardingCts;
        CancellationTokenSource? coreCts;
        lock (_gate)
        {
            onboardingCts = _onboardingCts;
            coreCts = _coreCts;
        }
        SafeCancel(onboardingCts);
        SafeCancel(coreCts);
        foreach (var item in OptionalPackages)
            item.CancelActive();
    }

    public void RefreshStatuses()
    {
        if (_disposed)
            return;
        RefreshStatusesCore();
    }

    private async Task<bool> InstallOrUpdateCoreInternalAsync(CancellationToken callerToken = default)
    {
        var snapshot = _coreStatuses;
        var currentState = ComputeCoreState(snapshot);
        if (currentState == AssetPackageState.Installed)
            return true;

        var pendingPackages = snapshot.Where(s => s.State != AssetPackageState.Installed).ToArray();

        var expectedTotalBytes = pendingPackages.Sum(s => Math.Max(0L, s.LatestCompatibleRelease?.SizeBytes ?? 0L));

        CancellationTokenSource? cts = null;
        lock (_gate)
        {
            if (_disposed || _isCoreInstalling)
                return IsCoreReady;
            try
            {
                cts = CancellationTokenSource.CreateLinkedTokenSource(callerToken, _disposeCts.Token);
            }
            catch (ObjectDisposedException)
            {
                return false;
            }
            _coreCts = cts;
            _isCoreInstalling = true;
            _coreErrorState = null;
            _coreStage = AssetInstallStage.Probing;
            _coreCompletedPackages = 0;
            _coreTotalPackages = pendingPackages.Length;
            _coreBytesReceived = 0;
            _coreTotalBytes = expectedTotalBytes;
        }

        PostNotifyCore();

        try
        {
            if (currentState is AssetPackageState.NotInstalled or AssetPackageState.UpgradeRequired)
            {
                var syncProgress = new SynchronousProgress<CoreBundleInstallProgress>(p =>
                {
                    lock (_gate)
                    {
                        if (_disposed || !_isCoreInstalling)
                            return;
                        _coreCompletedPackages = p.CompletedPackages;
                        _coreTotalPackages = p.TotalPackages;
                        _coreStage = p.Stage;
                        _coreBytesReceived = p.AggregateBytesReceived;
                        if (p.AggregateTotalBytes > 0)
                            _coreTotalBytes = p.AggregateTotalBytes;
                    }
                    PostCoreProgress();
                });

                await _manager.InstallCoreBundleAsync(syncProgress, cts.Token);
            }
            else
            {
                long completedBytes = 0;
                for (var i = 0; i < pendingPackages.Length; i++)
                {
                    cts.Token.ThrowIfCancellationRequested();
                    var pkg = pendingPackages[i];
                    var pkgExpected = Math.Max(0L, pkg.LatestCompatibleRelease?.SizeBytes ?? 0L);
                    var pkgIndex = i;

                    var syncProgress = new SynchronousProgress<AssetInstallProgress>(p =>
                    {
                        if (p.Stage == AssetInstallStage.Completed)
                            return;
                        lock (_gate)
                        {
                            if (_disposed || !_isCoreInstalling)
                                return;
                            _coreCompletedPackages = pkgIndex;
                            _coreTotalPackages = pendingPackages.Length;
                            _coreStage = p.Stage;
                            var currentBytes = pkgExpected > 0 ? Math.Min(p.BytesReceived, pkgExpected) : p.BytesReceived;
                            _coreBytesReceived = completedBytes + currentBytes;
                            if (expectedTotalBytes > 0)
                                _coreTotalBytes = expectedTotalBytes;
                        }
                        PostCoreProgress();
                    });

                    await _manager.InstallOrUpgradePackageAsync(pkg.Definition.Id, syncProgress, cts.Token);
                    completedBytes += pkgExpected;
                }
            }

            return true;
        }
        catch (OperationCanceledException)
        {
            lock (_gate)
                _coreErrorState = AssetErrorState.FromKey(ResourceKeys.Assets_InstallCancelled);
            return false;
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Failed to install or update core asset bundle: {0}", ex.Message);
            lock (_gate)
                _coreErrorState = AssetErrorState.FromException(ex, ErrorCodes.AssetDownloadFailed);
            return false;
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_coreCts, cts))
                    _coreCts = null;
                _isCoreInstalling = false;
                _coreStage = null;
                _coreBytesReceived = 0;
                _coreTotalBytes = 0;
            }
            cts.Dispose();
            RefreshStatusesCore();
        }
    }

    private void RefreshStatusesCore()
    {
        var statuses = _manager.GetStatuses();
        var core = FilterCore(statuses);
        _coreStatuses = core;
        if (ComputeCoreState(core) == AssetPackageState.Installed)
        {
            lock (_gate)
                _coreErrorState = null;
        }
        foreach (var item in OptionalPackages)
        {
            var memberStatuses = SelectMemberStatuses(statuses, item.MemberPackageIds);
            if (memberStatuses.Length > 0)
                item.ApplyStatuses(memberStatuses);
        }
        PostNotifyAll();
    }

    private AssetPackageStatus[] SelectMemberStatuses(
        IReadOnlyList<AssetPackageStatus> allStatuses,
        IReadOnlyList<string> memberPackageIds)
        => memberPackageIds
            .Select(id => allStatuses.FirstOrDefault(s => string.Equals(s.Definition.Id, id, StringComparison.Ordinal))
                ?? _manager.GetStatus(id))
            .ToArray();

    private void OnPackageChanged(object? sender, string packageId)
    {
        if (_disposed)
            return;
        RefreshStatusesCore();
    }

    private void OnCatalogRefreshed(object? sender, EventArgs e)
    {
        if (_disposed)
            return;
        RefreshStatusesCore();
    }

    private void OnCultureChanged(object? sender, EventArgs e)
    {
        if (_disposed)
            return;
        _uiThread.Post(() =>
        {
            if (_disposed)
                return;
            foreach (var item in OptionalPackages)
                item.RefreshLanguage();
            NotifyAll();
        });
    }

    private void NotifyAggregateState()
    {
        OnPropertyChanged(nameof(HasAnyUpdates));
        OnPropertyChanged(nameof(IsAnyOptionalInstalling));
        OnPropertyChanged(nameof(HasSelectedOptionalPackages));
        OnPropertyChanged(nameof(UpdateCheckStatusText));
        OnPropertyChanged(nameof(HasUpdateCheckStatusText));
    }

    private void NotifyUpdateCheck()
    {
        OnPropertyChanged(nameof(IsCheckingUpdates));
        OnPropertyChanged(nameof(CanCheckForUpdates));
        OnPropertyChanged(nameof(UpdateCheckStatusText));
        OnPropertyChanged(nameof(HasUpdateCheckStatusText));
    }

    private void PostCoreProgress()
    {
        if (Interlocked.Exchange(ref _progressPostPending, 1) != 0)
            return;

        _uiThread.Post(() =>
        {
            Interlocked.Exchange(ref _progressPostPending, 0);
            lock (_gate)
            {
                if (_disposed)
                    return;
            }
            OnPropertyChanged(nameof(CoreInstallProgress));
            OnPropertyChanged(nameof(IsCoreInstallIndeterminate));
            OnPropertyChanged(nameof(CoreProgressDetail));
            OnPropertyChanged(nameof(CoreStatusText));
        });
    }

    private void PostNotifyCore()
    {
        _uiThread.Post(() =>
        {
            lock (_gate)
            {
                if (_disposed)
                    return;
            }
            NotifyCore();
        });
    }

    private void PostNotifyAll()
    {
        _uiThread.Post(() =>
        {
            lock (_gate)
            {
                if (_disposed)
                    return;
            }
            NotifyAll();
        });
    }

    private void NotifyCore()
    {
        foreach (var name in new[]
        {
            nameof(CoreState), nameof(IsCoreReady), nameof(NeedsCoreDownload), nameof(NeedsCoreUpgrade),
            nameof(HasCoreUpdate), nameof(HasAnyUpdates), nameof(CoreDownloadBytes), nameof(CoreSizeText),
            nameof(HasCoreSizeText), nameof(CoreTitle), nameof(CoreDescription), nameof(CoreRequiredBadge),
            nameof(CoreActionText), nameof(ShowCoreActionButton), nameof(ShowCoreCancelButton),
            nameof(IsCoreInstalling), nameof(CoreInstallProgress), nameof(IsCoreInstallIndeterminate),
            nameof(CoreProgressDetail), nameof(CoreStatusText), nameof(CoreError), nameof(HasCoreError),
            nameof(CanCheckForUpdates), nameof(OnboardingPrimaryButtonText),
        })
        {
            OnPropertyChanged(name);
        }
    }

    private void NotifyAll()
    {
        NotifyCore();
        NotifyUpdateCheck();
        OnPropertyChanged(nameof(IsOnboardingSetupRunning));
        OnPropertyChanged(nameof(IsAnyOptionalInstalling));
        OnPropertyChanged(nameof(HasSelectedOptionalPackages));
    }

    public void Dispose()
    {
        CancellationTokenSource? coreCts;
        CancellationTokenSource? onboardingCts;
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            coreCts = _coreCts;
            onboardingCts = _onboardingCts;
        }

        _manager.PackageChanged -= OnPackageChanged;
        _manager.CatalogRefreshed -= OnCatalogRefreshed;
        _localizer.CultureChanged -= OnCultureChanged;
        // Cancel lifetime token and snapshot active tokens without disposing per-operation CTS
        // (each operation's own finally block owns disposal of its linked CTS).
        SafeCancel(_disposeCts);
        SafeCancel(onboardingCts);
        SafeCancel(coreCts);
        foreach (var item in OptionalPackages)
            item.Dispose();
    }

    internal static void SafeCancel(CancellationTokenSource? cts)
    {
        if (cts is null)
            return;
        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Operation finished and disposed its linked CTS concurrently.
        }
    }

    private static AssetPackageState ComputeCoreState(IReadOnlyList<AssetPackageStatus> statuses)
    {
        if (statuses.Any(s => s.State == AssetPackageState.UpgradeRequired))
            return AssetPackageState.UpgradeRequired;
        if (statuses.Any(s => s.State == AssetPackageState.NotInstalled))
            return AssetPackageState.NotInstalled;
        if (statuses.Any(s => s.State == AssetPackageState.UpdateAvailable))
            return AssetPackageState.UpdateAvailable;
        return AssetPackageState.Installed;
    }

    private static AssetPackageStatus[] FilterCore(IReadOnlyList<AssetPackageStatus> statuses)
        => statuses.Where(s => s.Definition.Tier == AssetPackageTier.Core).ToArray();

    internal static string FormatBytes(long bytes)
    {
        if (bytes <= 0)
            return string.Empty;
        const double kb = 1024;
        const double mb = kb * 1024;
        const double gb = mb * 1024;
        if (bytes >= gb)
            return string.Create(CultureInfo.InvariantCulture, $"{bytes / gb:0.##} GB");
        if (bytes >= mb)
            return string.Create(CultureInfo.InvariantCulture, $"{bytes / mb:0.#} MB");
        if (bytes >= kb)
            return string.Create(CultureInfo.InvariantCulture, $"{bytes / kb:0} KB");
        return string.Create(CultureInfo.InvariantCulture, $"{bytes} B");
    }

    internal static string FormatStage(IStringLocalizer localizer, AssetInstallStage? stage)
        => localizer.Get(stage switch
        {
            AssetInstallStage.Probing => ResourceKeys.Assets_StageProbing,
            AssetInstallStage.Downloading => ResourceKeys.Assets_StageDownloading,
            AssetInstallStage.Verifying => ResourceKeys.Assets_StageVerifying,
            AssetInstallStage.Extracting => ResourceKeys.Assets_StageExtracting,
            AssetInstallStage.Installing => ResourceKeys.Assets_StageInstalling,
            AssetInstallStage.Completed => ResourceKeys.Assets_StateInstalled,
            _ => ResourceKeys.Assets_StagePreparing,
        });

    internal sealed class SynchronousProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }
}
