using System.Collections.ObjectModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KotobaSenpai.App.Resources;
using KotobaSenpai.Core.Anki;
using KotobaSenpai.Core.Localization;
using KotobaSenpai.Core.Logging;
using KotobaSenpai.Core.Speech;
using KotobaSenpai.Core.Threading;

namespace KotobaSenpai.App.ViewModels;

public sealed partial class AnkiScreenshotQualityChoice(AnkiScreenshotQuality quality, string displayLabel) : ObservableObject
{
    public AnkiScreenshotQuality Quality { get; } = quality;

    [ObservableProperty]
    private string _displayLabel = displayLabel;
}

/// <summary>Owns Settings -> AnkiConnect state: connection settings, field mappings, setup guide actions, and deck/model discovery.</summary>
public sealed partial class AnkiConnectSettingsViewModel : ObservableObject, IDisposable
{
    private readonly AnkiConnectPreferences _preferences;
    private readonly IAnkiConnectClient _client;
    private readonly ISpeechSynthesizer _speechSynthesizer;
    private readonly IStringLocalizer _localizer;
    private readonly IUiThread _uiThread;
    private readonly ILogger _logger;
    private readonly Action<string> _copyToClipboard;
    private readonly AnkiConnectSettingsEditor _editor;
    private readonly LatestOperationSlot _connectionSlot = new();
    private readonly LatestOperationSlot _modelFieldsSlot = new();

    private bool _isBusy;
    private bool _isConnected;
    private string? _connectionStatusKey;
    private object[] _connectionStatusArgs = [];
    private string? _connectionHintKey;
    private string? _copyStatusKey;
    private string? _saveErrorKey;
    private int _disposed;

    public AnkiConnectSettingsViewModel(
        AnkiConnectPreferences preferences,
        IAnkiConnectClient client,
        ISpeechSynthesizer speechSynthesizer,
        IStringLocalizer localizer,
        IUiThread uiThread,
        ILogger logger,
        Action<string> copyToClipboard)
    {
        _preferences = preferences ?? throw new ArgumentNullException(nameof(preferences));
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _speechSynthesizer = speechSynthesizer ?? throw new ArgumentNullException(nameof(speechSynthesizer));
        _localizer = localizer ?? throw new ArgumentNullException(nameof(localizer));
        _uiThread = uiThread ?? throw new ArgumentNullException(nameof(uiThread));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _copyToClipboard = copyToClipboard ?? throw new ArgumentNullException(nameof(copyToClipboard));
        _editor = new AnkiConnectSettingsEditor(_preferences.Current);
        ScreenshotQualityOptions =
        [
            new(AnkiScreenshotQuality.Compact480p, FormatScreenshotQualityLabel(AnkiScreenshotQuality.Compact480p)),
            new(AnkiScreenshotQuality.Balanced720p, FormatScreenshotQualityLabel(AnkiScreenshotQuality.Balanced720p)),
            new(AnkiScreenshotQuality.Hd1080p, FormatScreenshotQualityLabel(AnkiScreenshotQuality.Hd1080p)),
        ];
        _speechSynthesizer.AvailabilityChanged += OnSpeechAvailabilityChanged;
    }

    public IReadOnlyList<AnkiScreenshotQualityChoice> ScreenshotQualityOptions { get; }

    public string AddOnCode => AnkiConnectConfiguration.AddOnCode;
    public string OfficialDownloadUrl => AnkiConnectConfiguration.OfficialDownloadUrl;

    public ObservableCollection<string> Decks { get; } = [];
    public ObservableCollection<string> Models { get; } = [];
    public ObservableCollection<string> ModelFields { get; } = [];

    public bool Enabled
    {
        get => _editor.Draft.Enabled;
        set => SetDraft(_editor.Draft.Enabled, value, (d, v) => d with { Enabled = v });
    }

    public string EndpointUrl
    {
        get => _editor.Draft.EndpointUrl;
        set
        {
            if (SetDraft(_editor.Draft.EndpointUrl, value, (d, v) => d with { EndpointUrl = v }))
                InvalidateConnectionState();
        }
    }

    public string ApiKey
    {
        get => _editor.Draft.ApiKey;
        set
        {
            if (SetDraft(_editor.Draft.ApiKey, value, (d, v) => d with { ApiKey = v }))
                InvalidateConnectionState();
        }
    }

    public string DeckName
    {
        get => _editor.Draft.DeckName;
        set
        {
            if (_editor.IsSyncingSelections)
                return;
            SetDraft(_editor.Draft.DeckName, value, (d, v) => d with { DeckName = v });
        }
    }

    public string ModelName
    {
        get => _editor.Draft.ModelName;
        set
        {
            if (_editor.IsSyncingSelections)
                return;
            if (!SetDraft(_editor.Draft.ModelName, value, (d, v) => d with { ModelName = v }) || !IsConnected)
                return;

            _modelFieldsSlot.Cancel();
            if (!string.IsNullOrWhiteSpace(value) && Models.Contains(value))
                _ = LoadModelFieldsAsync(value, replaceStaleFields: true);
            else
                ClearModelFields();
        }
    }

    public string WordField
    {
        get => _editor.Draft.WordField;
        set => SetFieldDraft(_editor.Draft.WordField, value, (d, v) => d with { WordField = v });
    }

    public string ReadingField
    {
        get => _editor.Draft.ReadingField;
        set => SetFieldDraft(_editor.Draft.ReadingField, value, (d, v) => d with { ReadingField = v });
    }

    public string PitchField
    {
        get => _editor.Draft.PitchField;
        set => SetFieldDraft(_editor.Draft.PitchField, value, (d, v) => d with { PitchField = v });
    }

    public string SentenceField
    {
        get => _editor.Draft.SentenceField;
        set => SetFieldDraft(_editor.Draft.SentenceField, value, (d, v) => d with { SentenceField = v });
    }

    public string MeaningField
    {
        get => _editor.Draft.MeaningField;
        set => SetFieldDraft(_editor.Draft.MeaningField, value, (d, v) => d with { MeaningField = v });
    }

    public string ScreenshotField
    {
        get => _editor.Draft.ScreenshotField;
        set => SetFieldDraft(_editor.Draft.ScreenshotField, value, (d, v) => d with { ScreenshotField = v });
    }

    public bool IncludeScreenshot
    {
        get => _editor.Draft.IncludeScreenshot;
        set
        {
            if (SetDraft(_editor.Draft.IncludeScreenshot, value, (d, v) => d with { IncludeScreenshot = v }))
                NotifyFieldMappingHealth();
        }
    }

    public AnkiScreenshotQuality ScreenshotQuality
    {
        get => _editor.Draft.ScreenshotQuality;
        set
        {
            if (!Enum.IsDefined(value))
                return;
            SetDraft(_editor.Draft.ScreenshotQuality, value, (d, v) => d with { ScreenshotQuality = v });
        }
    }

    public string WordAudioField
    {
        get => _editor.Draft.WordAudioField;
        set => SetFieldDraft(_editor.Draft.WordAudioField, value, (d, v) => d with { WordAudioField = v });
    }

    public string SentenceAudioField
    {
        get => _editor.Draft.SentenceAudioField;
        set => SetFieldDraft(_editor.Draft.SentenceAudioField, value, (d, v) => d with { SentenceAudioField = v });
    }

    public bool IsVoicePackAvailable => _speechSynthesizer.IsAvailable;

    public bool ShowAudioVoicePackHint => !IsVoicePackAvailable;

    public string AudioVoicePackHint => _localizer.Get(ResourceKeys.Anki_AudioVoicePackMissingHint);

    public string Tags
    {
        get => _editor.Draft.Tags;
        set => SetDraft(_editor.Draft.Tags, value, (d, v) => d with { Tags = v });
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                OnPropertyChanged(nameof(CanTestConnection));
                OnPropertyChanged(nameof(CanCreateRecommendedTemplate));
            }
        }
    }

    public bool CanTestConnection => !IsBusy;

    public bool CanCreateRecommendedTemplate => !IsBusy;

    public bool IsConnected
    {
        get => _isConnected;
        private set
        {
            if (SetProperty(ref _isConnected, value))
                NotifyFieldMappingHealth();
        }
    }

    public string FieldMappingSummary
    {
        get
        {
            var health = _editor.EvaluateFieldMappingHealth(ModelFields, IsConnected);
            return _localizer.Get(ResourceKeys.Anki_FieldMappingSummary, health.MappedCount, health.TotalCount);
        }
    }

    public bool HasMissingMappedFields
        => _editor.EvaluateFieldMappingHealth(ModelFields, IsConnected).HasMissingFields;

    public IReadOnlyList<string> MissingMappedFields
        => _editor.EvaluateFieldMappingHealth(ModelFields, IsConnected).MissingFields;

    public string FieldMappingWarningBadge
    {
        get
        {
            var health = _editor.EvaluateFieldMappingHealth(ModelFields, IsConnected);
            return health.HasMissingFields
                ? _localizer.Get(ResourceKeys.Anki_FieldMappingWarningBadge, health.MissingFields.Count)
                : string.Empty;
        }
    }

    public string MissingFieldsWarning
    {
        get
        {
            var health = _editor.EvaluateFieldMappingHealth(ModelFields, IsConnected);
            return health.HasMissingFields
                ? _localizer.Get(ResourceKeys.Anki_FieldMappingWarningInline, string.Join(", ", health.MissingFields))
                : string.Empty;
        }
    }

    public string ConnectionStatus
        => _connectionStatusKey is null
            ? string.Empty
            : _localizer.Get(_connectionStatusKey, _connectionStatusArgs);

    public string ConnectionHint
        => _connectionHintKey is null ? string.Empty : _localizer.Get(_connectionHintKey);

    public string CopyCodeStatus
        => _copyStatusKey is null ? string.Empty : _localizer.Get(_copyStatusKey);

    public string SaveError
        => _saveErrorKey is null ? string.Empty : _localizer.Get(_saveErrorKey);

    [RelayCommand]
    private void CopyAddOnCode()
    {
        try
        {
            _copyToClipboard(AddOnCode);
            _copyStatusKey = ResourceKeys.Anki_CodeCopied;
        }
        catch (Exception ex)
        {
            _logger.LogWarning("[ANKI] Failed to copy AnkiConnect add-on code: {0}", ex.Message);
            _copyStatusKey = ResourceKeys.Anki_CodeCopyFailed;
        }
        OnPropertyChanged(nameof(CopyCodeStatus));
    }

    [RelayCommand]
    private async Task TestConnectionAsync()
    {
        if (IsBusy || IsDisposed())
            return;

        if (!AnkiConnectConfiguration.TryValidateEndpointUrl(EndpointUrl, out var normalizedUrl))
        {
            CancelAllRequests();
            IsConnected = false;
            ClearModelFields();
            SetStatus(ResourceKeys.Anki_Error_InvalidEndpoint, ResourceKeys.Anki_Hint_Endpoint);
            return;
        }

        _modelFieldsSlot.Cancel();
        using var lease = _connectionSlot.BeginNext();
        if (lease.Token.IsCancellationRequested)
            return;

        var version = lease.Version;
        var token = lease.Token;
        IsBusy = true;
        SetStatus(ResourceKeys.Anki_Status_Testing, null);
        var endpoint = new AnkiConnectEndpoint(normalizedUrl, ApiKey.Trim());

        try
        {
            var versionResult = await _client.GetVersionAsync(endpoint, token);
            if (!versionResult.IsSuccess)
            {
                PostConnectionFailure(version, versionResult.ErrorCode);
                return;
            }

            if (versionResult.Value < AnkiConnectConfiguration.ProtocolVersion)
            {
                PostConnectionFailure(version, AnkiErrorCode.AddOnMissing);
                return;
            }

            var decksResult = await _client.GetDeckNamesAsync(endpoint, token);
            if (!decksResult.IsSuccess)
            {
                PostConnectionFailure(version, decksResult.ErrorCode);
                return;
            }

            var modelsResult = await _client.GetModelNamesAsync(endpoint, token);
            if (!modelsResult.IsSuccess)
            {
                PostConnectionFailure(version, modelsResult.ErrorCode);
                return;
            }

            var decks = decksResult.Value ?? [];
            var models = modelsResult.Value ?? [];
            var prefetchedModel = AnkiConnectSettingsEditor.ResolvePrefetchModel(_editor.Draft.ModelName, models);
            var fieldsResult = string.IsNullOrWhiteSpace(prefetchedModel)
                ? null
                : await _client.GetModelFieldNamesAsync(endpoint, prefetchedModel, token);

            _uiThread.Post(() =>
            {
                if (!_connectionSlot.IsCurrent(version))
                    return;

                // Merge against the live draft inside the UI callback so edits made during awaits are preserved.
                var merge = _editor.MergeSelections(decks, models);
                UpdateSelections(decks, models, merge);
                IsConnected = true;
                _modelFieldsSlot.Cancel();

                var plan = AnkiConnectSettingsEditor.PlanModelFields(
                    _editor.Draft.ModelName, prefetchedModel, Models, fieldsResult);
                switch (plan.Action)
                {
                    case AnkiModelFieldsAction.ApplyPrefetched:
                        UpdateModelFields(plan.Fields, replaceStaleFields: false);
                        break;
                    case AnkiModelFieldsAction.Reload:
                        _ = LoadModelFieldsAsync(plan.ModelToReload, replaceStaleFields: true);
                        break;
                    default:
                        ClearModelFields();
                        break;
                }

                SetStatus(ResourceKeys.Anki_Status_Connected, null, versionResult.Value);
            });
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Cancelled due to a newer connection test, endpoint/key change, or view model disposal.
        }
        catch (Exception ex)
        {
            _logger.LogWarning("[ANKI] Connection test failed: {0}", ex.Message);
            PostConnectionFailure(version, AnkiErrorCode.ConnectionRefused);
        }
        finally
        {
            _uiThread.Post(() =>
            {
                if (_connectionSlot.IsCurrent(version))
                    IsBusy = false;
            });
        }
    }

    [RelayCommand]
    private async Task CreateRecommendedTemplateAsync()
    {
        if (IsBusy || IsDisposed())
            return;

        if (!AnkiConnectConfiguration.TryValidateEndpointUrl(EndpointUrl, out var normalizedUrl))
        {
            CancelAllRequests();
            IsConnected = false;
            ClearModelFields();
            SetStatus(ResourceKeys.Anki_Error_InvalidEndpoint, ResourceKeys.Anki_Hint_Endpoint);
            return;
        }

        _modelFieldsSlot.Cancel();
        using var lease = _connectionSlot.BeginNext();
        if (lease.Token.IsCancellationRequested)
            return;

        var version = lease.Version;
        var token = lease.Token;
        IsBusy = true;
        SetStatus(ResourceKeys.Anki_Status_CreatingTemplate, null);
        var endpoint = new AnkiConnectEndpoint(normalizedUrl, ApiKey.Trim());

        try
        {
            var versionResult = await _client.GetVersionAsync(endpoint, token);
            if (!versionResult.IsSuccess)
            {
                PostConnectionFailure(version, versionResult.ErrorCode);
                return;
            }

            if (versionResult.Value < AnkiConnectConfiguration.ProtocolVersion)
            {
                PostConnectionFailure(version, AnkiErrorCode.AddOnMissing);
                return;
            }

            var decksResult = await _client.GetDeckNamesAsync(endpoint, token);
            if (!decksResult.IsSuccess)
            {
                PostConnectionFailure(version, decksResult.ErrorCode);
                return;
            }

            var modelsResult = await _client.GetModelNamesAsync(endpoint, token);
            if (!modelsResult.IsSuccess)
            {
                PostConnectionFailure(version, modelsResult.ErrorCode);
                return;
            }

            var decks = decksResult.Value ?? [];
            var models = modelsResult.Value ?? [];
            var created = false;

            if (!models.Contains(KotobaSenpaiAnkiTemplate.ModelName, StringComparer.Ordinal))
            {
                var createResult = await _client.CreateModelAsync(endpoint, KotobaSenpaiAnkiTemplate.CreatePayload(), token);
                if (!createResult.IsSuccess)
                {
                    if (createResult.ErrorCode == AnkiErrorCode.ModelAlreadyExists)
                    {
                        created = false;
                    }
                    else if (createResult.ErrorCode is AnkiErrorCode.InvalidApiKey
                        or AnkiErrorCode.AddOnMissing
                        or AnkiErrorCode.ConnectionRefused
                        or AnkiErrorCode.Timeout
                        or AnkiErrorCode.InvalidEndpoint)
                    {
                        PostConnectionFailure(version, createResult.ErrorCode);
                        return;
                    }
                    else
                    {
                        PostTemplateFailure(version);
                        return;
                    }
                }
                else
                {
                    created = true;
                }

                var refreshedModels = await _client.GetModelNamesAsync(endpoint, token);
                if (!refreshedModels.IsSuccess)
                {
                    PostConnectionFailure(version, refreshedModels.ErrorCode);
                    return;
                }

                models = refreshedModels.Value ?? [];
            }

            var fieldsResult = await _client.GetModelFieldNamesAsync(endpoint, KotobaSenpaiAnkiTemplate.ModelName, token);
            if (!fieldsResult.IsSuccess)
            {
                PostConnectionFailure(version, fieldsResult.ErrorCode);
                return;
            }

            var fields = fieldsResult.Value ?? KotobaSenpaiAnkiTemplate.Fields;
            var statusKey = created
                ? ResourceKeys.Anki_Status_TemplateCreated
                : ResourceKeys.Anki_Status_TemplateSelected;

            _uiThread.Post(() =>
            {
                if (!_connectionSlot.IsCurrent(version))
                    return;

                var selectedDeck = string.IsNullOrWhiteSpace(_editor.Draft.DeckName) && decks.Count > 0
                    ? decks[0]
                    : _editor.Draft.DeckName;
                var merge = new AnkiSelectionMerge(
                    selectedDeck,
                    KotobaSenpaiAnkiTemplate.ModelName,
                    DeckChanged: !string.Equals(_editor.Draft.DeckName, selectedDeck, StringComparison.Ordinal),
                    ModelChanged: !string.Equals(_editor.Draft.ModelName, KotobaSenpaiAnkiTemplate.ModelName, StringComparison.Ordinal));

                if (!UpdateSelections(decks, models, merge))
                {
                    ClearStatus();
                    return;
                }
                IsConnected = true;
                _modelFieldsSlot.Cancel();
                UpdateModelFields(fields, replaceStaleFields: true);
                SetStatus(statusKey, null);
            });
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Cancelled due to a newer request, endpoint/key change, or view model disposal.
        }
        catch (Exception ex)
        {
            _logger.LogWarning("[ANKI] Recommended template creation failed: {0}", ex.Message);
            PostConnectionFailure(version, AnkiErrorCode.ConnectionRefused);
        }
        finally
        {
            _uiThread.Post(() =>
            {
                if (_connectionSlot.IsCurrent(version))
                    IsBusy = false;
            });
        }
    }

    private async Task LoadModelFieldsAsync(string modelName, bool replaceStaleFields)
    {
        if (IsDisposed())
            return;

        if (!AnkiConnectConfiguration.TryValidateEndpointUrl(EndpointUrl, out var normalizedUrl))
        {
            ClearModelFields();
            return;
        }

        using var lease = _modelFieldsSlot.BeginNext();
        if (lease.Token.IsCancellationRequested)
            return;

        var version = lease.Version;
        var endpoint = new AnkiConnectEndpoint(normalizedUrl, ApiKey.Trim());

        try
        {
            var fieldsResult = await _client.GetModelFieldNamesAsync(endpoint, modelName, lease.Token);
            if (!IsCurrentModelFieldsLoad(version, modelName))
                return;

            _uiThread.Post(() =>
            {
                if (!IsCurrentModelFieldsLoad(version, modelName) || !IsConnected)
                    return;

                if (fieldsResult.IsSuccess)
                    UpdateModelFields(fieldsResult.Value ?? [], replaceStaleFields);
                else
                    ClearModelFields();
            });
        }
        catch (OperationCanceledException) when (lease.Token.IsCancellationRequested)
        {
            // Superseded by another model selection, endpoint/key change, connection test, or disposal.
        }
        catch (Exception ex)
        {
            _logger.LogWarning("[ANKI] Failed to load fields for note type '{0}': {1}", modelName, ex.Message);
            _uiThread.Post(() =>
            {
                if (IsCurrentModelFieldsLoad(version, modelName) && IsConnected)
                    ClearModelFields();
            });
        }
    }

    public void RefreshLanguage()
    {
        foreach (var option in ScreenshotQualityOptions)
            option.DisplayLabel = FormatScreenshotQualityLabel(option.Quality);
        OnPropertyChanged(nameof(AudioVoicePackHint));
        OnPropertyChanged(nameof(ConnectionStatus));
        OnPropertyChanged(nameof(ConnectionHint));
        OnPropertyChanged(nameof(CopyCodeStatus));
        OnPropertyChanged(nameof(SaveError));
        NotifyFieldMappingHealth();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _speechSynthesizer.AvailabilityChanged -= OnSpeechAvailabilityChanged;
        _connectionSlot.Dispose();
        _modelFieldsSlot.Dispose();
    }

    private void OnSpeechAvailabilityChanged(object? sender, EventArgs e)
    {
        _uiThread.Post(() =>
        {
            if (IsDisposed())
                return;
            OnPropertyChanged(nameof(IsVoicePackAvailable));
            OnPropertyChanged(nameof(ShowAudioVoicePackHint));
            OnPropertyChanged(nameof(AudioVoicePackHint));
        });
    }

    private string FormatScreenshotQualityLabel(AnkiScreenshotQuality quality) => quality switch
    {
        AnkiScreenshotQuality.Compact480p => _localizer.Get(ResourceKeys.Anki_ScreenshotQuality_480p),
        AnkiScreenshotQuality.Hd1080p => _localizer.Get(ResourceKeys.Anki_ScreenshotQuality_1080p),
        _ => _localizer.Get(ResourceKeys.Anki_ScreenshotQuality_720p),
    };

    private bool IsDisposed() => Volatile.Read(ref _disposed) != 0;

    private bool IsCurrentModelFieldsLoad(long version, string modelName)
        => _modelFieldsSlot.IsCurrent(version)
            && string.Equals(_editor.Draft.ModelName, modelName, StringComparison.Ordinal);

    private void CancelAllRequests()
    {
        _connectionSlot.Cancel();
        _modelFieldsSlot.Cancel();
    }

    private void PostConnectionFailure(long version, AnkiErrorCode errorCode)
    {
        _uiThread.Post(() =>
        {
            if (!_connectionSlot.IsCurrent(version))
                return;
            _modelFieldsSlot.Cancel();
            IsConnected = false;
            ClearModelFields();
            ApplyErrorStatus(errorCode);
        });
    }

    private void PostTemplateFailure(long version)
    {
        _uiThread.Post(() =>
        {
            if (!_connectionSlot.IsCurrent(version))
                return;
            _modelFieldsSlot.Cancel();
            IsConnected = false;
            ClearModelFields();
            SetStatus(ResourceKeys.Anki_Status_TemplateFailed, ResourceKeys.Anki_Hint_TemplateFailed);
        });
    }

    private void InvalidateConnectionState()
    {
        CancelAllRequests();
        IsBusy = false;
        IsConnected = false;
        ClearModelFields();
        _connectionStatusKey = null;
        _connectionStatusArgs = [];
        _connectionHintKey = null;
        OnPropertyChanged(nameof(ConnectionStatus));
        OnPropertyChanged(nameof(ConnectionHint));
    }

    private void ApplyErrorStatus(AnkiErrorCode errorCode)
    {
        var (statusKey, hintKey) = errorCode switch
        {
            AnkiErrorCode.InvalidEndpoint => (ResourceKeys.Anki_Error_InvalidEndpoint, ResourceKeys.Anki_Hint_Endpoint),
            AnkiErrorCode.InvalidApiKey => (ResourceKeys.Anki_Status_InvalidApiKey, ResourceKeys.Anki_Hint_ApiKey),
            AnkiErrorCode.AddOnMissing => (ResourceKeys.Anki_Status_AddOnMissing, ResourceKeys.Anki_Hint_InstallAddOn),
            _ => (ResourceKeys.Anki_Status_ConnectionFailed, ResourceKeys.Anki_Hint_NotRunning),
        };
        SetStatus(statusKey, hintKey);
    }

    private void ClearStatus()
    {
        _connectionStatusKey = null;
        _connectionStatusArgs = [];
        _connectionHintKey = null;
        OnPropertyChanged(nameof(ConnectionStatus));
        OnPropertyChanged(nameof(ConnectionHint));
    }

    private void SetStatus(string statusKey, string? hintKey, params object[] args)
    {
        _connectionStatusKey = statusKey;
        _connectionStatusArgs = args;
        _connectionHintKey = hintKey;
        OnPropertyChanged(nameof(ConnectionStatus));
        OnPropertyChanged(nameof(ConnectionHint));
    }

    private bool SetFieldDraft(
        string current,
        string value,
        Func<AnkiConnectConfiguration, string, AnkiConnectConfiguration> apply,
        [CallerMemberName] string? propertyName = null)
    {
        if (_editor.IsSyncingFields || !SetDraft(current, value, apply, propertyName))
            return false;

        NotifyFieldMappingHealth();
        return true;
    }

    private bool SetDraft<T>(
        T current,
        T value,
        Func<AnkiConnectConfiguration, T, AnkiConnectConfiguration> apply,
        [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(current, value))
            return false;

        _editor.UpdateDraft(d => apply(d, value));
        OnPropertyChanged(propertyName);
        return SaveCurrent();
    }

    private bool SaveCurrent()
    {
        if (IsDisposed())
            return false;

        try
        {
            _preferences.Save(_editor.Draft);
            if (_saveErrorKey is not null)
            {
                _saveErrorKey = null;
                OnPropertyChanged(nameof(SaveError));
            }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        {
            _logger.LogWarning("[ANKI] Failed to persist settings: {0}", ex.Message);
            _editor.Load(_preferences.Current);
            NotifyPersistedProperties();
            _saveErrorKey = ResourceKeys.Anki_Error_SaveFailed;
            OnPropertyChanged(nameof(SaveError));
            return false;
        }
    }

    private void NotifyPersistedProperties()
    {
        OnPropertyChanged(nameof(Enabled));
        OnPropertyChanged(nameof(EndpointUrl));
        OnPropertyChanged(nameof(ApiKey));
        OnPropertyChanged(nameof(DeckName));
        OnPropertyChanged(nameof(ModelName));
        NotifyFieldBindings();
        OnPropertyChanged(nameof(IncludeScreenshot));
        OnPropertyChanged(nameof(ScreenshotQuality));
        OnPropertyChanged(nameof(Tags));
        NotifyFieldMappingHealth();
    }

    private void NotifyFieldMappingHealth()
    {
        OnPropertyChanged(nameof(FieldMappingSummary));
        OnPropertyChanged(nameof(HasMissingMappedFields));
        OnPropertyChanged(nameof(MissingMappedFields));
        OnPropertyChanged(nameof(FieldMappingWarningBadge));
        OnPropertyChanged(nameof(MissingFieldsWarning));
    }

    private void NotifyFieldBindings()
    {
        OnPropertyChanged(nameof(WordField));
        OnPropertyChanged(nameof(ReadingField));
        OnPropertyChanged(nameof(PitchField));
        OnPropertyChanged(nameof(SentenceField));
        OnPropertyChanged(nameof(MeaningField));
        OnPropertyChanged(nameof(ScreenshotField));
        OnPropertyChanged(nameof(WordAudioField));
        OnPropertyChanged(nameof(SentenceAudioField));
    }

    private bool UpdateSelections(
        IReadOnlyList<string> decks,
        IReadOnlyList<string> models,
        AnkiSelectionMerge merge)
    {
        bool decksListChanged;
        bool modelsListChanged;
        using (_editor.BeginSelectionSync())
        {
            decksListChanged = ReplaceItems(Decks, decks);
            modelsListChanged = ReplaceItems(Models, models);
        }

        // Update draft directly before flipping IsConnected to avoid a duplicate field fetch.
        _editor.UpdateDraft(d => d with { DeckName = merge.SelectedDeck, ModelName = merge.SelectedModel });

        if ((merge.DeckChanged || merge.ModelChanged) && !SaveCurrent())
            return false;

        if (merge.DeckChanged || decksListChanged)
            OnPropertyChanged(nameof(DeckName));
        if (merge.ModelChanged || modelsListChanged)
            OnPropertyChanged(nameof(ModelName));
        return true;
    }

    private void UpdateModelFields(IReadOnlyList<string> fields, bool replaceStaleFields)
    {
        var saved = _editor.Draft;
        bool fieldsChanged;
        using (_editor.BeginFieldSync())
            fieldsChanged = ReplaceItems(ModelFields, fields);

        _editor.UpdateDraft(d => d with
        {
            WordField = saved.WordField,
            ReadingField = saved.ReadingField,
            PitchField = saved.PitchField,
            SentenceField = saved.SentenceField,
            MeaningField = saved.MeaningField,
            ScreenshotField = saved.ScreenshotField,
            WordAudioField = saved.WordAudioField,
            SentenceAudioField = saved.SentenceAudioField,
        });

        var resolution = _editor.ReconcileFieldMappings(fields, replaceStaleFields);
        if (resolution.Changed)
        {
            _editor.UpdateDraft(d => d with
            {
                WordField = resolution.Mappings.WordField,
                ReadingField = resolution.Mappings.ReadingField,
                PitchField = resolution.Mappings.PitchField,
                SentenceField = resolution.Mappings.SentenceField,
                MeaningField = resolution.Mappings.MeaningField,
                ScreenshotField = resolution.Mappings.ScreenshotField,
                WordAudioField = resolution.Mappings.WordAudioField,
                SentenceAudioField = resolution.Mappings.SentenceAudioField,
            });
            if (!SaveCurrent())
                return;
        }

        if (fieldsChanged || resolution.Changed)
            NotifyFieldBindings();

        NotifyFieldMappingHealth();
    }

    private void ClearModelFields()
        => UpdateModelFields([], replaceStaleFields: false);

    private static bool ReplaceItems(ObservableCollection<string> target, IReadOnlyList<string> source)
    {
        if (target.SequenceEqual(source, StringComparer.Ordinal))
            return false;

        var sourceSet = new HashSet<string>(source, StringComparer.Ordinal);
        for (var i = target.Count - 1; i >= 0; i--)
        {
            if (!sourceSet.Contains(target[i]))
                target.RemoveAt(i);
        }

        for (var i = 0; i < source.Count; i++)
        {
            var item = source[i];
            if (i < target.Count)
            {
                if (string.Equals(target[i], item, StringComparison.Ordinal))
                    continue;

                var existingIndex = -1;
                for (var j = i + 1; j < target.Count; j++)
                {
                    if (string.Equals(target[j], item, StringComparison.Ordinal))
                    {
                        existingIndex = j;
                        break;
                    }
                }

                if (existingIndex >= 0)
                    target.Move(existingIndex, i);
                else
                    target.Insert(i, item);
            }
            else
            {
                target.Add(item);
            }
        }

        while (target.Count > source.Count)
            target.RemoveAt(target.Count - 1);

        return true;
    }
}
