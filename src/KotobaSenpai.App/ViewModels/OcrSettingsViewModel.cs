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

/// <summary>Owns Settings → OCR state: reading orientation selection and NDLOCR-Lite v2 model installation.</summary>
public sealed partial class OcrSettingsViewModel : ObservableObject, IDisposable
{
    private readonly OcrOrientationPreferences _preferences;
    private readonly INdlocrLiteModelInstaller _installer;
    private readonly IStringLocalizer _localizer;
    private readonly IUiThread _uiThread;
    private readonly ILogger _logger;
    private readonly object _gate = new();
    private CancellationTokenSource? _installCts;
    private long _installVersion;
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

    public bool IsVerticalModelAvailable => _installer.IsInstalled;

    public bool ShowInstallButton => !IsVerticalModelAvailable && !IsInstalling;

    public bool IsInstalling { get; private set; }

    public double InstallProgress { get; private set; }

    public bool IsInstallIndeterminate { get; private set; }

    public string AttributionNotice => _localizer.Get(ResourceKeys.Ocr_VerticalModelAttribution);

    public string ModelStatus
    {
        get
        {
            bool isInstalling;
            NdlocrLiteInstallStage? installStage;
            string? statusKey;
            lock (_gate)
            {
                isInstalling = IsInstalling;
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
        CancellationTokenSource cts;
        long version;
        lock (_gate)
        {
            if (_disposed || IsInstalling || IsVerticalModelAvailable)
                return;

            _installCts?.Cancel();
            _installCts?.Dispose();
            cts = new CancellationTokenSource();
            _installCts = cts;
            version = ++_installVersion;
            IsInstalling = true;
            _statusKey = null;
            _installStage = NdlocrLiteInstallStage.Downloading;
            InstallProgress = 0;
            IsInstallIndeterminate = true;
        }

        NotifyInstallState();

        var progress = new Progress<NdlocrLiteInstallProgress>(update =>
        {
            _uiThread.Post(() =>
            {
                lock (_gate)
                {
                    if (_disposed || version != _installVersion || !IsInstalling)
                        return;
                    _installStage = update.Stage;
                    if (update.ProgressPercent is double pct)
                    {
                        IsInstallIndeterminate = false;
                        InstallProgress = Math.Clamp(pct, 0, 100);
                    }
                    else
                    {
                        IsInstallIndeterminate = true;
                    }
                }
                OnPropertyChanged(nameof(InstallProgress));
                OnPropertyChanged(nameof(IsInstallIndeterminate));
                OnPropertyChanged(nameof(ModelStatus));
            });
        });

        try
        {
            await _installer.InstallAsync(progress, cts.Token);
            lock (_gate)
            {
                if (!_disposed && version == _installVersion)
                    _statusKey = null;
            }
        }
        catch (OperationCanceledException)
        {
            lock (_gate)
            {
                if (!_disposed && version == _installVersion)
                    _statusKey = ResourceKeys.Ocr_InstallCancelled;
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Failed to install NDLOCR-Lite v2 models: {0}", ex.Message);
            lock (_gate)
            {
                if (!_disposed && version == _installVersion)
                    _statusKey = ResourceKeys.Ocr_InstallFailed;
            }
        }
        finally
        {
            var shouldNotify = false;
            lock (_gate)
            {
                if (ReferenceEquals(_installCts, cts))
                    _installCts = null;
                if (version == _installVersion)
                {
                    IsInstalling = false;
                    _installStage = null;
                    IsInstallIndeterminate = false;
                    InstallProgress = 0;
                    shouldNotify = !_disposed;
                }
            }
            cts.Dispose();
            if (shouldNotify)
            {
                _uiThread.Post(() =>
                {
                    lock (_gate)
                    {
                        if (_disposed || version != _installVersion)
                            return;
                    }
                    NotifyInstallState();
                });
            }
        }
    }

    public void RefreshLanguage()
    {
        foreach (var choice in Orientations)
            choice.DisplayLabel = FormatOrientationLabel(choice.Orientation);
        OnPropertyChanged(nameof(SaveError));
        OnPropertyChanged(nameof(AttributionNotice));
        OnPropertyChanged(nameof(ModelStatus));
    }

    public void Dispose()
    {
        CancellationTokenSource? ctsToDispose;
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            _installVersion++;
            ctsToDispose = _installCts;
            _installCts = null;
        }

        _preferences.Changed -= OnPreferenceChanged;
        _installer.AvailabilityChanged -= OnAvailabilityChanged;
        if (ctsToDispose is not null)
        {
            // Cancel only; InstallVerticalModelAsync's finally block owns disposal so in-flight token registrations stay valid.
            try { ctsToDispose.Cancel(); }
            catch (ObjectDisposedException) { }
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
