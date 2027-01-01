using System.ComponentModel;
using System.IO;
using System.Security.Cryptography;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KotobaSenpai.App.Resources;
using KotobaSenpai.Core.Localization;
using KotobaSenpai.Core.Logging;
using KotobaSenpai.Core.Ocr;
using KotobaSenpai.Core.Threading;

namespace KotobaSenpai.App.ViewModels;

public sealed partial class OcrOrientationChoice(OcrOrientationMode orientation, string displayLabel) : ObservableObject
{
    public OcrOrientationMode Orientation { get; } = orientation;

    [ObservableProperty]
    private string _displayLabel = displayLabel;
}

/// <summary>Owns Settings -> OCR state: reading orientation selection and NDLOCR-Lite v2 model installation.</summary>
public sealed partial class OcrSettingsViewModel : ObservableObject, IDisposable
{
    private readonly OcrOrientationPreferences _preferences;
    private readonly INdlocrLiteModelInstaller _installer;
    private readonly IStringLocalizer _localizer;
    private readonly IUiThread _uiThread;
    private readonly ILogger _logger;
    private readonly LatestOperationSlot _installSlot = new();
    private readonly object _gate = new();
    private OptionalAssetPackageItemViewModel? _assetPackage;
    private NdlocrLiteInstallStage? _installStage;
    private string? _statusKey;
    private string? _saveErrorKey;
    private bool _disposed;

    public OcrSettingsViewModel(
        OcrOrientationPreferences preferences,
        INdlocrLiteModelInstaller installer,
        IStringLocalizer localizer,
        IUiThread uiThread,
        ILogger logger)
    {
        _preferences = preferences ?? throw new ArgumentNullException(nameof(preferences));
        _installer = installer ?? throw new ArgumentNullException(nameof(installer));
        _localizer = localizer ?? throw new ArgumentNullException(nameof(localizer));
        _uiThread = uiThread ?? throw new ArgumentNullException(nameof(uiThread));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        Orientations =
        [
            new(OcrOrientationMode.Auto, FormatOrientationLabel(OcrOrientationMode.Auto)),
            new(OcrOrientationMode.Horizontal, FormatOrientationLabel(OcrOrientationMode.Horizontal)),
            new(OcrOrientationMode.Vertical, FormatOrientationLabel(OcrOrientationMode.Vertical)),
        ];

        _preferences.Changed += OnPreferenceChanged;
        _installer.AvailabilityChanged += OnAvailabilityChanged;
    }

    public IReadOnlyList<OcrOrientationChoice> Orientations { get; }

    public OcrOrientationMode SelectedOrientation
    {
        get => _preferences.Current;
        set
        {
            if (value == SelectedOrientation || !Enum.IsDefined(value))
                return;
            try
            {
                _preferences.Current = value;
                _saveErrorKey = null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
            {
                _logger.LogWarning("Failed to save OCR text orientation: {0}", ex.Message);
                _saveErrorKey = ResourceKeys.Ocr_SaveFailed;
            }
            OnPropertyChanged(nameof(SelectedOrientation));
            OnPropertyChanged(nameof(SaveError));
        }
    }

    public string SaveError => _saveErrorKey is null ? string.Empty : _localizer.Get(_saveErrorKey);

    internal void AttachAssetPackage(OptionalAssetPackageItemViewModel assetPackage)
    {
        ArgumentNullException.ThrowIfNull(assetPackage);
        if (ReferenceEquals(_assetPackage, assetPackage))
            return;
        if (_assetPackage is not null)
            _assetPackage.PropertyChanged -= OnAssetPackageChanged;
        _assetPackage = assetPackage;
        _assetPackage.PropertyChanged += OnAssetPackageChanged;
        NotifyInstallState();
    }

    public bool IsVerticalModelAvailable => _assetPackage is not null ? _assetPackage.IsInstalled : _installer.IsInstalled;

    public bool ShowInstallButton => _assetPackage is not null
        ? _assetPackage.ShowInstallButton
        : !IsVerticalModelAvailable && !IsInstalling;

    public bool ShowUpdateButton => _assetPackage?.ShowUpdateButton ?? false;

    public bool ShowCancelButton => _assetPackage?.ShowCancelButton ?? false;

    public bool ShowUninstallButton => _assetPackage?.ShowUninstallButton ?? false;

    public string SizeText => _assetPackage?.SizeText ?? string.Empty;

    public bool HasSizeText => SizeText.Length > 0;

    public string ErrorText => _assetPackage?.Error ?? string.Empty;

    public bool HasError => ErrorText.Length > 0;

    public bool IsInstalling => _assetPackage is not null ? _assetPackage.IsInstalling : _isInstallingLocal;

    public double InstallProgress => _assetPackage is not null ? _assetPackage.InstallProgress : _installProgressLocal;

    public bool IsInstallIndeterminate => _assetPackage is not null ? _assetPackage.IsInstallIndeterminate : _isInstallIndeterminateLocal;

    private bool _isInstallingLocal;
    private double _installProgressLocal;
    private bool _isInstallIndeterminateLocal;

    public string AttributionNotice => _localizer.Get(ResourceKeys.Ocr_VerticalModelAttribution);

    public string ModelStatus
    {
        get
        {
            if (_assetPackage is not null)
                return _assetPackage.StatusText;

            bool isInstalling;
            NdlocrLiteInstallStage? installStage;
            string? statusKey;
            lock (_gate)
            {
                isInstalling = _isInstallingLocal;
                installStage = _installStage;
                statusKey = _statusKey;
            }

            if (isInstalling)
            {
                return _localizer.Get(installStage switch
                {
                    NdlocrLiteInstallStage.Verifying => ResourceKeys.Ocr_Verifying,
                    NdlocrLiteInstallStage.Installing => ResourceKeys.Ocr_Installing,
                    _ => ResourceKeys.Ocr_Downloading,
                });
            }
            if (statusKey is not null)
                return _localizer.Get(statusKey);
            return _localizer.Get(IsVerticalModelAvailable
                ? ResourceKeys.Ocr_VerticalModelReady
                : ResourceKeys.Ocr_VerticalModelMissing);
        }
    }

    [RelayCommand]
    private async Task InstallVerticalModelAsync()
    {
        if (_assetPackage is not null)
        {
            if (_assetPackage.IsBusy || _assetPackage.IsInstalled)
                return;
            await _assetPackage.InstallCommand.ExecuteAsync(null);
            return;
        }

        lock (_gate)
        {
            if (_disposed || _isInstallingLocal || IsVerticalModelAvailable)
                return;

            _isInstallingLocal = true;
            _statusKey = null;
            _installStage = NdlocrLiteInstallStage.Downloading;
            _installProgressLocal = 0;
            _isInstallIndeterminateLocal = true;
        }

        using var lease = _installSlot.BeginNext();
        if (!lease.IsCurrent)
        {
            lock (_gate)
            {
                _isInstallingLocal = false;
                _installStage = null;
                _isInstallIndeterminateLocal = false;
                _installProgressLocal = 0;
            }
            return;
        }

        NotifyInstallState();

        var progress = new Progress<NdlocrLiteInstallProgress>(update =>
        {
            _uiThread.Post(() =>
            {
                lock (_gate)
                {
                    if (_disposed || !lease.IsCurrent || !_isInstallingLocal)
                        return;
                    _installStage = update.Stage;
                    if (update.ProgressPercent is double pct)
                    {
                        _isInstallIndeterminateLocal = false;
                        _installProgressLocal = Math.Clamp(pct, 0, 100);
                    }
                    else
                    {
                        _isInstallIndeterminateLocal = true;
                    }
                }
                OnPropertyChanged(nameof(InstallProgress));
                OnPropertyChanged(nameof(IsInstallIndeterminate));
                OnPropertyChanged(nameof(ModelStatus));
            });
        });

        try
        {
            await _installer.InstallAsync(progress, lease.Token);
            lock (_gate)
            {
                if (!_disposed && lease.IsCurrent)
                    _statusKey = null;
            }
        }
        catch (OperationCanceledException)
        {
            lock (_gate)
            {
                if (!_disposed && lease.IsCurrent)
                    _statusKey = ResourceKeys.Ocr_InstallCancelled;
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Failed to install NDLOCR-Lite v2 models: {0}", ex.Message);
            lock (_gate)
            {
                if (!_disposed && lease.IsCurrent)
                    _statusKey = ResourceKeys.Ocr_InstallFailed;
            }
        }
        finally
        {
            var shouldNotify = false;
            lock (_gate)
            {
                if (lease.IsCurrent)
                {
                    _isInstallingLocal = false;
                    _installStage = null;
                    _isInstallIndeterminateLocal = false;
                    _installProgressLocal = 0;
                    shouldNotify = !_disposed;
                }
            }
            if (shouldNotify)
            {
                _uiThread.Post(() =>
                {
                    lock (_gate)
                    {
                        if (_disposed || !lease.IsCurrent)
                            return;
                    }
                    NotifyInstallState();
                });
            }
        }
    }

    [RelayCommand]
    private async Task UpdateVerticalModelAsync()
    {
        if (_assetPackage is not null && !_assetPackage.IsBusy)
            await _assetPackage.UpdateCommand.ExecuteAsync(null);
    }

    [RelayCommand]
    private void CancelVerticalModelInstall()
        => _assetPackage?.CancelActive();

    [RelayCommand]
    private async Task UninstallVerticalModelAsync()
    {
        if (_assetPackage is not null && !_assetPackage.IsBusy)
            await _assetPackage.UninstallCommand.ExecuteAsync(null);
    }

    public void RefreshLanguage()
    {
        foreach (var choice in Orientations)
            choice.DisplayLabel = FormatOrientationLabel(choice.Orientation);
        OnPropertyChanged(nameof(SaveError));
        OnPropertyChanged(nameof(AttributionNotice));
        OnPropertyChanged(nameof(ModelStatus));
        OnPropertyChanged(nameof(SizeText));
        OnPropertyChanged(nameof(HasSizeText));
        OnPropertyChanged(nameof(ErrorText));
        OnPropertyChanged(nameof(HasError));
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
        }

        _preferences.Changed -= OnPreferenceChanged;
        _installer.AvailabilityChanged -= OnAvailabilityChanged;
        if (_assetPackage is not null)
        {
            _assetPackage.PropertyChanged -= OnAssetPackageChanged;
            _assetPackage = null;
        }
        _installSlot.Dispose();
    }

    private void OnAssetPackageChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(OptionalAssetPackageItemViewModel.IsInstalled)
            or nameof(OptionalAssetPackageItemViewModel.IsInstalling)
            or nameof(OptionalAssetPackageItemViewModel.IsUninstalling)
            or nameof(OptionalAssetPackageItemViewModel.IsBusy)
            or nameof(OptionalAssetPackageItemViewModel.ShowInstallButton)
            or nameof(OptionalAssetPackageItemViewModel.ShowUpdateButton)
            or nameof(OptionalAssetPackageItemViewModel.ShowCancelButton)
            or nameof(OptionalAssetPackageItemViewModel.ShowUninstallButton)
            or nameof(OptionalAssetPackageItemViewModel.SizeText)
            or nameof(OptionalAssetPackageItemViewModel.HasSizeText)
            or nameof(OptionalAssetPackageItemViewModel.InstallProgress)
            or nameof(OptionalAssetPackageItemViewModel.IsInstallIndeterminate)
            or nameof(OptionalAssetPackageItemViewModel.StatusText)
            or nameof(OptionalAssetPackageItemViewModel.Error)
            or nameof(OptionalAssetPackageItemViewModel.HasError)
            or nameof(OptionalAssetPackageItemViewModel.State))
        {
            NotifyInstallState();
        }
    }

    private void OnPreferenceChanged(object? sender, EventArgs e)
    {
        _uiThread.Post(() =>
        {
            lock (_gate)
            {
                if (_disposed)
                    return;
            }
            OnPropertyChanged(nameof(SelectedOrientation));
        });
    }

    private void OnAvailabilityChanged(object? sender, EventArgs e)
    {
        _uiThread.Post(() =>
        {
            lock (_gate)
            {
                if (_disposed)
                    return;
                if (_installer.IsInstalled)
                    _statusKey = null;
            }
            NotifyInstallState();
        });
    }

    private void NotifyInstallState()
    {
        OnPropertyChanged(nameof(IsVerticalModelAvailable));
        OnPropertyChanged(nameof(ShowInstallButton));
        OnPropertyChanged(nameof(ShowUpdateButton));
        OnPropertyChanged(nameof(ShowCancelButton));
        OnPropertyChanged(nameof(ShowUninstallButton));
        OnPropertyChanged(nameof(SizeText));
        OnPropertyChanged(nameof(HasSizeText));
        OnPropertyChanged(nameof(ErrorText));
        OnPropertyChanged(nameof(HasError));
        OnPropertyChanged(nameof(IsInstalling));
        OnPropertyChanged(nameof(InstallProgress));
        OnPropertyChanged(nameof(IsInstallIndeterminate));
        OnPropertyChanged(nameof(ModelStatus));
    }

    private string FormatOrientationLabel(OcrOrientationMode orientation)
        => _localizer.Get(orientation switch
        {
            OcrOrientationMode.Auto => ResourceKeys.Ocr_Orientation_Auto,
            OcrOrientationMode.Vertical => ResourceKeys.Ocr_Orientation_Vertical,
            _ => ResourceKeys.Ocr_Orientation_Horizontal,
        });
}
