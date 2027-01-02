using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KotobaSenpai.App.Resources;
using KotobaSenpai.Core.Localization;
using KotobaSenpai.Core.Logging;
using KotobaSenpai.Core.Speech;
using KotobaSenpai.Core.Threading;

namespace KotobaSenpai.App.ViewModels;

public sealed partial class SpeechVoiceChoice(SpeechVoice voice, string displayLabel) : ObservableObject
{
    public SpeechVoice Voice { get; } = voice;

    public int StyleId => Voice.StyleId;

    public string Attribution => Voice.Attribution;

    [ObservableProperty]
    private string _displayLabel = displayLabel;
}

/// <summary>Owns Settings → Speech state: voice selection (all 9 VOICEVOX Nemo voices), preview playback, and fallback install.</summary>
public sealed partial class SpeechSettingsViewModel : ObservableObject, IDisposable
{
    private readonly SpeechPreferences _preferences;
    private readonly SpeechPlaybackCoordinator _speech;
    private readonly IVoicePackInstaller _installer;
    private readonly IStringLocalizer _localizer;
    private readonly IUiThread _uiThread;
    private readonly ILogger _logger;
    private OptionalAssetPackageItemViewModel? _assetPackage;
    private CancellationTokenSource? _installCts;
    private VoicePackInstallStage? _installStage;
    private string? _statusKey;
    private bool _isInstallingLocal;
    private double _installProgressLocal;
    private bool _isInstallIndeterminateLocal;
    private int _previewRequestVersion;
    private bool _disposed;

    [ObservableProperty]
    private bool _isPreviewLoading;

    public SpeechSettingsViewModel(
        SpeechPreferences preferences,
        SpeechPlaybackCoordinator speech,
        IVoicePackInstaller installer,
        IStringLocalizer localizer,
        IUiThread uiThread,
        ILogger logger)
    {
        _preferences = preferences ?? throw new ArgumentNullException(nameof(preferences));
        _speech = speech ?? throw new ArgumentNullException(nameof(speech));
        _installer = installer ?? throw new ArgumentNullException(nameof(installer));
        _localizer = localizer ?? throw new ArgumentNullException(nameof(localizer));
        _uiThread = uiThread ?? throw new ArgumentNullException(nameof(uiThread));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        Voices = SpeechVoiceCatalog.All
            .Select(voice => new SpeechVoiceChoice(voice, FormatVoiceLabel(voice)))
            .ToArray();
        _speech.AvailabilityChanged += OnAvailabilityChanged;
        _preferences.Changed += OnPreferenceChanged;
    }

    public IReadOnlyList<SpeechVoiceChoice> Voices { get; }

    public int SelectedStyleId
    {
        get => _preferences.SelectedStyleId;
        set
        {
            if (value == SelectedStyleId)
                return;
            _preferences.SelectedStyleId = value;
            OnPropertyChanged(nameof(SelectedStyleId));
        }
    }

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

    public bool IsVoicePackAvailable => _assetPackage is not null ? _assetPackage.IsInstalled : _speech.IsAvailable;

    public bool ShowInstallButton => _assetPackage is not null
        ? _assetPackage.ShowInstallButton
        : !IsVoicePackAvailable && !IsInstalling;

    public bool ShowUpdateButton => _assetPackage?.ShowUpdateButton ?? false;

    public bool ShowCancelButton => _assetPackage?.ShowCancelButton ?? false;

    public bool ShowUninstallButton => _assetPackage?.ShowUninstallButton ?? false;

    public string ErrorText => _assetPackage?.Error ?? string.Empty;

    public bool HasError => ErrorText.Length > 0;

    public bool IsInstalling => _assetPackage is not null ? _assetPackage.IsInstalling : _isInstallingLocal;

    public double InstallProgress => _assetPackage is not null ? _assetPackage.InstallProgress : _installProgressLocal;

    public bool IsInstallIndeterminate => _assetPackage is not null ? _assetPackage.IsInstallIndeterminate : _isInstallIndeterminateLocal;

    public string PreviewTooltip => _localizer.Get(IsVoicePackAvailable
        ? ResourceKeys.Speech_SpeakTooltip
        : ResourceKeys.Speech_UnavailableTooltip);

    public string VoicePackStatus
    {
        get
        {
            if (_assetPackage is not null)
                return _assetPackage.StatusText;

            if (IsInstalling)
            {
                return _localizer.Get(_installStage switch
                {
                    VoicePackInstallStage.Verifying => ResourceKeys.Speech_Verifying,
                    VoicePackInstallStage.Extracting => ResourceKeys.Speech_Extracting,
                    _ => ResourceKeys.Speech_Downloading,
                });
            }
            if (_statusKey is not null)
                return _localizer.Get(_statusKey);
            return _localizer.Get(IsVoicePackAvailable
                ? ResourceKeys.Speech_VoicePackReady
                : ResourceKeys.Speech_VoicePackMissing);
        }
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task PreviewVoiceAsync()
    {
        if (!IsVoicePackAvailable || _disposed)
            return;

        var requestVersion = Interlocked.Increment(ref _previewRequestVersion);
        SetPreviewLoading(requestVersion, false);
        await _speech.SpeakAsync(
            SpeechProsodyBuilder.FromPreviewSample(),
            SelectedStyleId,
            CancellationToken.None,
            phase => SetPreviewLoading(requestVersion, phase == SpeechPlaybackPhase.Loading));
    }

    [RelayCommand]
    private async Task InstallVoicePackAsync()
    {
        if (_assetPackage is not null)
        {
            if (_assetPackage.IsBusy || _assetPackage.IsInstalled)
                return;
            await _assetPackage.InstallCommand.ExecuteAsync(null);
            return;
        }

        if (_isInstallingLocal || IsVoicePackAvailable)
            return;

        _installCts?.Cancel();
        _installCts?.Dispose();
        var cts = new CancellationTokenSource();
        _installCts = cts;

        _isInstallingLocal = true;
        _statusKey = null;
        _installStage = VoicePackInstallStage.Downloading;
        _installProgressLocal = 0;
        _isInstallIndeterminateLocal = true;
        NotifyInstallState();

        var progress = new Progress<VoicePackInstallProgress>(update =>
        {
            _uiThread.Post(() =>
            {
                if (_disposed || !_isInstallingLocal)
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
                OnPropertyChanged(nameof(InstallProgress));
                OnPropertyChanged(nameof(IsInstallIndeterminate));
                OnPropertyChanged(nameof(VoicePackStatus));
            });
        });

        try
        {
            await _installer.InstallAsync(progress, cts.Token);
            _statusKey = null;
        }
        catch (OperationCanceledException)
        {
            _statusKey = ResourceKeys.Speech_InstallCancelled;
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Failed to install VOICEVOX Nemo voice pack: {0}", ex.Message);
            _statusKey = ResourceKeys.Speech_InstallFailed;
        }
        finally
        {
            if (ReferenceEquals(_installCts, cts))
                _installCts = null;
            cts.Dispose();
            _isInstallingLocal = false;
            _installStage = null;
            _isInstallIndeterminateLocal = false;
            _installProgressLocal = 0;
            NotifyInstallState();
        }
    }

    [RelayCommand]
    private async Task UpdateVoicePackAsync()
    {
        if (_assetPackage is not null && !_assetPackage.IsBusy)
            await _assetPackage.UpdateCommand.ExecuteAsync(null);
    }

    [RelayCommand]
    private void CancelVoicePackInstall()
        => _assetPackage?.CancelActive();

    [RelayCommand]
    private async Task UninstallVoicePackAsync()
    {
        if (_assetPackage is not null && !_assetPackage.IsBusy)
            await _assetPackage.UninstallCommand.ExecuteAsync(null);
    }

    public void RefreshLanguage()
    {
        foreach (var choice in Voices)
            choice.DisplayLabel = FormatVoiceLabel(choice.Voice);
        OnPropertyChanged(nameof(PreviewTooltip));
        OnPropertyChanged(nameof(VoicePackStatus));
        OnPropertyChanged(nameof(ErrorText));
        OnPropertyChanged(nameof(HasError));
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        ResetPreviewLoading();
        _speech.AvailabilityChanged -= OnAvailabilityChanged;
        _preferences.Changed -= OnPreferenceChanged;
        if (_assetPackage is not null)
        {
            _assetPackage.PropertyChanged -= OnAssetPackageChanged;
            _assetPackage = null;
        }
        _installCts?.Cancel();
        _installCts?.Dispose();
        _installCts = null;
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

    private void SetPreviewLoading(int requestVersion, bool isLoading)
    {
        void Apply()
        {
            if (_disposed || requestVersion != Volatile.Read(ref _previewRequestVersion))
                return;
            IsPreviewLoading = isLoading;
        }

        if (_uiThread.CheckAccess())
            Apply();
        else
            _uiThread.Post(Apply);
    }

    private void OnAvailabilityChanged(object? sender, EventArgs e)
    {
        _uiThread.Post(() =>
        {
            if (_disposed)
                return;
            if (_speech.IsAvailable)
                _statusKey = null;
            NotifyInstallState();
        });
    }

    private void OnPreferenceChanged(object? sender, EventArgs e)
    {
        _uiThread.Post(() =>
        {
            if (!_disposed)
                OnPropertyChanged(nameof(SelectedStyleId));
        });
    }

    private void ResetPreviewLoading()
    {
        Interlocked.Increment(ref _previewRequestVersion);
        if (_uiThread.CheckAccess())
            IsPreviewLoading = false;
        else
            _uiThread.Post(() => IsPreviewLoading = false);
    }

    private void NotifyInstallState()
    {
        if (!IsVoicePackAvailable)
            ResetPreviewLoading();
        OnPropertyChanged(nameof(IsVoicePackAvailable));
        OnPropertyChanged(nameof(ShowInstallButton));
        OnPropertyChanged(nameof(ShowUpdateButton));
        OnPropertyChanged(nameof(ShowCancelButton));
        OnPropertyChanged(nameof(ShowUninstallButton));
        OnPropertyChanged(nameof(ErrorText));
        OnPropertyChanged(nameof(HasError));
        OnPropertyChanged(nameof(IsInstalling));
        OnPropertyChanged(nameof(InstallProgress));
        OnPropertyChanged(nameof(IsInstallIndeterminate));
        OnPropertyChanged(nameof(PreviewTooltip));
        OnPropertyChanged(nameof(VoicePackStatus));
    }

    private string FormatVoiceLabel(SpeechVoice voice)
    {
        var nameKey = voice.Code switch
        {
            "female1" => ResourceKeys.Speech_Voice_Female1,
            "female2" => ResourceKeys.Speech_Voice_Female2,
            "female3" => ResourceKeys.Speech_Voice_Female3,
            "female4" => ResourceKeys.Speech_Voice_Female4,
            "female5" => ResourceKeys.Speech_Voice_Female5,
            "female6" => ResourceKeys.Speech_Voice_Female6,
            "male1" => ResourceKeys.Speech_Voice_Male1,
            "male2" => ResourceKeys.Speech_Voice_Male2,
            "male3" => ResourceKeys.Speech_Voice_Male3,
            _ => voice.SpeakerName,
        };
        var localizedName = _localizer.Get(nameKey);
        return $"{localizedName} ({voice.Attribution})";
    }
}
