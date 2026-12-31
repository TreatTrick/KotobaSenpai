using System.Collections.ObjectModel;
using System.IO;
using System.Security.Cryptography;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KotobaSenpai.App.Resources;
using KotobaSenpai.Core.Anki;
using KotobaSenpai.Core.Localization;
using KotobaSenpai.Core.Logging;
using KotobaSenpai.Core.Threading;

namespace KotobaSenpai.App.ViewModels;

/// <summary>Owns Settings → AnkiConnect state: connection settings, field mappings, setup guide actions, and deck/model discovery.</summary>
public sealed partial class AnkiConnectSettingsViewModel : ObservableObject, IDisposable
{
    private readonly AnkiConnectPreferences _preferences;
    private readonly IAnkiConnectClient _client;
    private readonly IStringLocalizer _localizer;
    private readonly IUiThread _uiThread;
    private readonly ILogger _logger;
    private readonly Action<string> _copyToClipboard;

    private bool _enabled;
    private string _endpointUrl = AnkiConnectConfiguration.DefaultEndpointUrl;
    private string _apiKey = string.Empty;
    private string _deckName = string.Empty;
    private string _modelName = string.Empty;
    private string _wordField = string.Empty;
    private string _readingField = string.Empty;
    private string _pitchField = string.Empty;
    private string _sentenceField = string.Empty;
    private string _meaningField = string.Empty;
    private string _screenshotField = string.Empty;
    private bool _includeScreenshot = true;
    private string _tags = AnkiConnectConfiguration.DefaultTags;
    private bool _isBusy;
    private bool _isConnected;
    private string? _connectionStatusKey;
    private object[] _connectionStatusArgs = [];
    private string? _connectionHintKey;
    private string? _copyStatusKey;
    private string? _saveErrorKey;
    private readonly object _ctsGate = new();
    private CancellationTokenSource? _activeCts;
    private CancellationTokenSource? _modelFieldsCts;
    private long _testConnectionVersion;
    private long _modelFieldsVersion;
    private bool _disposed;
    private bool _suppressSelectionWrites;
    private bool _suppressFieldWrites;

    public AnkiConnectSettingsViewModel(
        AnkiConnectPreferences preferences,
        IAnkiConnectClient client,
        IStringLocalizer localizer,
        IUiThread uiThread,
        ILogger logger,
        Action<string> copyToClipboard)
    {
        _preferences = preferences ?? throw new ArgumentNullException(nameof(preferences));
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _localizer = localizer ?? throw new ArgumentNullException(nameof(localizer));
        _uiThread = uiThread ?? throw new ArgumentNullException(nameof(uiThread));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _copyToClipboard = copyToClipboard ?? throw new ArgumentNullException(nameof(copyToClipboard));

        LoadFromPreferences(_preferences.Current);
    }

    public string AddOnCode => AnkiConnectConfiguration.AddOnCode;
    public string OfficialDownloadUrl => AnkiConnectConfiguration.OfficialDownloadUrl;

    public ObservableCollection<string> Decks { get; } = [];
    public ObservableCollection<string> Models { get; } = [];
    public ObservableCollection<string> ModelFields { get; } = [];

    public bool Enabled
    {
        get => _enabled;
        set
        {
            if (SetProperty(ref _enabled, value))
                SaveCurrent();
        }
    }

    public string EndpointUrl
    {
        get => _endpointUrl;
        set
        {
            if (SetProperty(ref _endpointUrl, value) && SaveCurrent())
                InvalidateConnectionState();
        }
    }

    public string ApiKey
    {
        get => _apiKey;
        set
        {
            if (SetProperty(ref _apiKey, value) && SaveCurrent())
                InvalidateConnectionState();
        }
    }

    public string DeckName
    {
        get => _deckName;
        set
        {
            if (_suppressSelectionWrites)
                return;
            if (SetProperty(ref _deckName, value))
                SaveCurrent();
        }
    }

    public string ModelName
    {
        get => _modelName;
        set
        {
            if (_suppressSelectionWrites)
                return;
            if (SetProperty(ref _modelName, value))
            {
                if (!SaveCurrent())
                    return;
                if (IsConnected)
                {
                    CancelModelFieldsLoad();
                    if (!string.IsNullOrWhiteSpace(value) && Models.Contains(value))
                        _ = LoadModelFieldsAsync(value);
                    else
                        ClearModelFields();
                }
            }
        }
    }

    public string WordField
    {
        get => _wordField;
        set
        {
            if (_suppressFieldWrites)
                return;
            if (SetProperty(ref _wordField, value))
                SaveCurrent();
        }
    }

    public string ReadingField
    {
        get => _readingField;
        set
        {
            if (_suppressFieldWrites)
                return;
            if (SetProperty(ref _readingField, value))
                SaveCurrent();
        }
    }

    public string PitchField
    {
        get => _pitchField;
        set
        {
            if (_suppressFieldWrites)
                return;
            if (SetProperty(ref _pitchField, value))
                SaveCurrent();
        }
    }

    public string SentenceField
    {
        get => _sentenceField;
        set
        {
            if (_suppressFieldWrites)
                return;
            if (SetProperty(ref _sentenceField, value))
                SaveCurrent();
        }
    }

    public string MeaningField
    {
        get => _meaningField;
        set
        {
            if (_suppressFieldWrites)
                return;
            if (SetProperty(ref _meaningField, value))
                SaveCurrent();
        }
    }

    public string ScreenshotField
    {
        get => _screenshotField;
        set
        {
            if (_suppressFieldWrites)
                return;
            if (SetProperty(ref _screenshotField, value))
                SaveCurrent();
        }
    }

    public bool IncludeScreenshot
    {
        get => _includeScreenshot;
        set
        {
            if (SetProperty(ref _includeScreenshot, value))
                SaveCurrent();
        }
    }

    public string Tags
    {
        get => _tags;
        set
        {
            if (SetProperty(ref _tags, value))
                SaveCurrent();
        }
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
                OnPropertyChanged(nameof(CanTestConnection));
        }
    }

    public bool CanTestConnection => !IsBusy;

    public bool IsConnected
    {
        get => _isConnected;
        private set => SetProperty(ref _isConnected, value);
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

        var started = StartTestConnection();
        if (started is null)
            return;
        var (cts, version) = started.Value;
        var token = cts.Token;

        IsBusy = true;
        SetStatus(ResourceKeys.Anki_Status_Testing, null);
        var endpoint = new AnkiConnectEndpoint(normalizedUrl, ApiKey.Trim());

        try
        {
            var versionResult = await _client.GetVersionAsync(endpoint, token);
            if (!versionResult.IsSuccess)
            {
                _uiThread.Post(() =>
                {
                    if (!IsCurrentTestConnection(version)) return;
                    CancelModelFieldsLoad();
                    IsConnected = false;
                    ClearModelFields();
                    ApplyErrorStatus(versionResult.ErrorCode);
                });
                return;
            }

            if (versionResult.Value < AnkiConnectConfiguration.ProtocolVersion)
            {
                _uiThread.Post(() =>
                {
                    if (!IsCurrentTestConnection(version)) return;
                    CancelModelFieldsLoad();
                    IsConnected = false;
                    ClearModelFields();
                    ApplyErrorStatus(AnkiErrorCode.AddOnMissing);
                });
                return;
            }

            var decksResult = await _client.GetDeckNamesAsync(endpoint, token);
            if (!decksResult.IsSuccess)
            {
                _uiThread.Post(() =>
                {
                    if (!IsCurrentTestConnection(version)) return;
                    CancelModelFieldsLoad();
                    IsConnected = false;
                    ClearModelFields();
                    ApplyErrorStatus(decksResult.ErrorCode);
                });
                return;
            }

            var modelsResult = await _client.GetModelNamesAsync(endpoint, token);
            if (!modelsResult.IsSuccess)
            {
                _uiThread.Post(() =>
                {
                    if (!IsCurrentTestConnection(version)) return;
                    CancelModelFieldsLoad();
                    IsConnected = false;
                    ClearModelFields();
                    ApplyErrorStatus(modelsResult.ErrorCode);
                });
                return;
            }

            var decks = decksResult.Value ?? [];
            var models = modelsResult.Value ?? [];
            // Only auto-select the first entry when the user has not configured one.
            var initialModel = ModelName;
            var effectiveModel = string.IsNullOrWhiteSpace(initialModel) && models.Count > 0
                ? models[0]
                : initialModel;
            if (!models.Contains(effectiveModel))
                effectiveModel = string.Empty;

            var fieldsResult = string.IsNullOrWhiteSpace(effectiveModel)
                ? null
                : await _client.GetModelFieldNamesAsync(endpoint, effectiveModel, token);

            _uiThread.Post(() =>
            {
                if (!IsCurrentTestConnection(version))
                    return;

                // Snapshot inside the UI callback so edits made during awaits or while queued are preserved.
                var currentDeck = _deckName;
                var currentModel = _modelName;
                var selectedDeck = string.IsNullOrWhiteSpace(currentDeck) && decks.Count > 0 ? decks[0] : currentDeck;
                var selectedModel = string.IsNullOrWhiteSpace(currentModel) && models.Count > 0 ? models[0] : currentModel;

                UpdateSelections(decks, models, selectedDeck, selectedModel);
                IsConnected = true;
                CancelModelFieldsLoad();

                if (string.Equals(_modelName, effectiveModel, StringComparison.Ordinal))
                {
                    if (fieldsResult is { IsSuccess: true } okFields)
                        UpdateModelFields(okFields.Value ?? [], autoSelectWordField: true);
                    else
                        ClearModelFields();
                }
                else if (!string.IsNullOrWhiteSpace(_modelName) && Models.Contains(_modelName))
                {
                    _ = LoadModelFieldsAsync(_modelName);
                }
                else
                {
                    ClearModelFields();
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
            _uiThread.Post(() =>
            {
                if (!IsCurrentTestConnection(version)) return;
                CancelModelFieldsLoad();
                IsConnected = false;
                ClearModelFields();
                SetStatus(ResourceKeys.Anki_Status_ConnectionFailed, ResourceKeys.Anki_Hint_NotRunning);
            });
        }
        finally
        {
            ReleaseActiveCts(cts);
            _uiThread.Post(() =>
            {
                if (IsCurrentTestConnection(version))
                    IsBusy = false;
            });
        }
    }

    private async Task LoadModelFieldsAsync(string modelName)
    {
        if (IsDisposed())
            return;

        if (!AnkiConnectConfiguration.TryValidateEndpointUrl(EndpointUrl, out var normalizedUrl))
        {
            ClearModelFields();
            return;
        }

        var started = StartModelFieldsLoad();
        if (started is null)
            return;
        var (cts, version) = started.Value;
        var token = cts.Token;
        var endpoint = new AnkiConnectEndpoint(normalizedUrl, ApiKey.Trim());

        try
        {
            var fieldsResult = await _client.GetModelFieldNamesAsync(endpoint, modelName, token);
            if (!IsCurrentModelFieldsVersion(version, modelName))
                return;

            if (!fieldsResult.IsSuccess)
            {
                _uiThread.Post(() =>
                {
                    if (IsCurrentModelFieldsVersion(version, modelName) && IsConnected)
                        ClearModelFields();
                });
                return;
            }

            _uiThread.Post(() =>
            {
                if (!IsCurrentModelFieldsVersion(version, modelName) || !IsConnected)
                    return;

                UpdateModelFields(fieldsResult.Value ?? [], autoSelectWordField: true);
            });
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Superseded by another model selection, endpoint/key change, connection test, or disposal.
        }
        catch (Exception ex)
        {
            _logger.LogWarning("[ANKI] Failed to load fields for note type '{0}': {1}", modelName, ex.Message);
            _uiThread.Post(() =>
            {
                if (IsCurrentModelFieldsVersion(version, modelName) && IsConnected)
                    ClearModelFields();
            });
        }
        finally
        {
            ReleaseModelFieldsCts(cts);
        }
    }

    private bool IsDisposed()
    {
        lock (_ctsGate)
            return _disposed;
    }

    private (CancellationTokenSource Cts, long Version)? StartTestConnection()
    {
        lock (_ctsGate)
        {
            if (_disposed)
                return null;
            _modelFieldsVersion++;
            _modelFieldsCts?.Cancel();
            _modelFieldsCts = null;
            _activeCts?.Cancel();
            var cts = new CancellationTokenSource();
            _activeCts = cts;
            var version = ++_testConnectionVersion;
            return (cts, version);
        }
    }

    private bool IsCurrentTestConnection(long version)
    {
        lock (_ctsGate)
            return !_disposed && _testConnectionVersion == version;
    }

    private void ReleaseActiveCts(CancellationTokenSource cts)
    {
        lock (_ctsGate)
        {
            if (ReferenceEquals(_activeCts, cts))
                _activeCts = null;
            cts.Dispose();
        }
    }

    private (CancellationTokenSource Cts, long Version)? StartModelFieldsLoad()
    {
        lock (_ctsGate)
        {
            if (_disposed)
                return null;
            _modelFieldsCts?.Cancel();
            var cts = new CancellationTokenSource();
            _modelFieldsCts = cts;
            var version = ++_modelFieldsVersion;
            return (cts, version);
        }
    }

    private void CancelModelFieldsLoad()
    {
        lock (_ctsGate)
        {
            _modelFieldsVersion++;
            _modelFieldsCts?.Cancel();
            _modelFieldsCts = null;
        }
    }

    private void CancelAllRequests()
    {
        lock (_ctsGate)
        {
            _testConnectionVersion++;
            _activeCts?.Cancel();
            _activeCts = null;
            _modelFieldsVersion++;
            _modelFieldsCts?.Cancel();
            _modelFieldsCts = null;
        }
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

    private bool IsCurrentModelFieldsVersion(long version, string modelName)
    {
        lock (_ctsGate)
            return !_disposed
                && _modelFieldsVersion == version
                && string.Equals(_modelName, modelName, StringComparison.Ordinal);
    }

    private void ReleaseModelFieldsCts(CancellationTokenSource cts)
    {
        lock (_ctsGate)
        {
            if (ReferenceEquals(_modelFieldsCts, cts))
                _modelFieldsCts = null;
            cts.Dispose();
        }
    }

    private void ApplyErrorStatus(AnkiErrorCode errorCode)
    {
        switch (errorCode)
        {
            case AnkiErrorCode.InvalidEndpoint:
                SetStatus(ResourceKeys.Anki_Error_InvalidEndpoint, ResourceKeys.Anki_Hint_Endpoint);
                break;
            case AnkiErrorCode.InvalidApiKey:
                SetStatus(ResourceKeys.Anki_Status_InvalidApiKey, ResourceKeys.Anki_Hint_ApiKey);
                break;
            case AnkiErrorCode.AddOnMissing:
                SetStatus(ResourceKeys.Anki_Status_AddOnMissing, ResourceKeys.Anki_Hint_InstallAddOn);
                break;
            case AnkiErrorCode.Timeout:
            case AnkiErrorCode.ConnectionRefused:
            default:
                SetStatus(ResourceKeys.Anki_Status_ConnectionFailed, ResourceKeys.Anki_Hint_NotRunning);
                break;
        }
    }

    private void SetStatus(string statusKey, string? hintKey, params object[] args)
    {
        _connectionStatusKey = statusKey;
        _connectionStatusArgs = args;
        _connectionHintKey = hintKey;
        OnPropertyChanged(nameof(ConnectionStatus));
        OnPropertyChanged(nameof(ConnectionHint));
    }

    private void LoadFromPreferences(AnkiConnectConfiguration config)
    {
        _enabled = config.Enabled;
        _endpointUrl = config.EndpointUrl;
        _apiKey = config.ApiKey;
        _deckName = config.DeckName;
        _modelName = config.ModelName;
        _wordField = config.WordField;
        _readingField = config.ReadingField;
        _pitchField = config.PitchField;
        _sentenceField = config.SentenceField;
        _meaningField = config.MeaningField;
        _screenshotField = config.ScreenshotField;
        _includeScreenshot = config.IncludeScreenshot;
        _tags = config.Tags;
    }

    private bool SaveCurrent()
    {
        if (IsDisposed())
            return false;

        try
        {
            _preferences.Save(new AnkiConnectConfiguration
            {
                Enabled = _enabled,
                EndpointUrl = _endpointUrl,
                ApiKey = _apiKey,
                DeckName = _deckName,
                ModelName = _modelName,
                WordField = _wordField,
                ReadingField = _readingField,
                PitchField = _pitchField,
                SentenceField = _sentenceField,
                MeaningField = _meaningField,
                ScreenshotField = _screenshotField,
                IncludeScreenshot = _includeScreenshot,
                Tags = _tags,
            });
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
            LoadFromPreferences(_preferences.Current);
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
        OnPropertyChanged(nameof(Tags));
    }

    private void NotifyFieldBindings()
    {
        OnPropertyChanged(nameof(WordField));
        OnPropertyChanged(nameof(ReadingField));
        OnPropertyChanged(nameof(PitchField));
        OnPropertyChanged(nameof(SentenceField));
        OnPropertyChanged(nameof(MeaningField));
        OnPropertyChanged(nameof(ScreenshotField));
    }

    private void UpdateSelections(
        IReadOnlyList<string> decks,
        IReadOnlyList<string> models,
        string selectedDeck,
        string selectedModel)
    {
        var deckChanged = !string.Equals(_deckName, selectedDeck, StringComparison.Ordinal);
        var modelChanged = !string.Equals(_modelName, selectedModel, StringComparison.Ordinal);
        bool decksListChanged;
        bool modelsListChanged;

        _suppressSelectionWrites = true;
        try
        {
            decksListChanged = ReplaceItems(Decks, decks);
            modelsListChanged = ReplaceItems(Models, models);
        }
        finally
        {
            _suppressSelectionWrites = false;
        }

        // Update backing fields directly before flipping IsConnected to avoid a duplicate field fetch.
        _deckName = selectedDeck;
        _modelName = selectedModel;

        if ((deckChanged || modelChanged) && !SaveCurrent())
            return;

        if (deckChanged || decksListChanged)
            OnPropertyChanged(nameof(DeckName));
        if (modelChanged || modelsListChanged)
            OnPropertyChanged(nameof(ModelName));
    }

    private void UpdateModelFields(IReadOnlyList<string> fields, bool autoSelectWordField)
    {
        var word = _wordField;
        var reading = _readingField;
        var pitch = _pitchField;
        var sentence = _sentenceField;
        var meaning = _meaningField;
        var screenshot = _screenshotField;

        bool fieldsChanged;
        _suppressFieldWrites = true;
        try
        {
            fieldsChanged = ReplaceItems(ModelFields, fields);
        }
        finally
        {
            _suppressFieldWrites = false;
        }

        _wordField = word;
        _readingField = reading;
        _pitchField = pitch;
        _sentenceField = sentence;
        _meaningField = meaning;
        _screenshotField = screenshot;

        if (fieldsChanged)
            NotifyFieldBindings();

        if (autoSelectWordField && string.IsNullOrWhiteSpace(_wordField) && fields.Count > 0)
            WordField = fields[0];
    }

    private void ClearModelFields()
        => UpdateModelFields([], autoSelectWordField: false);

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

    public void RefreshLanguage()
    {
        OnPropertyChanged(nameof(ConnectionStatus));
        OnPropertyChanged(nameof(ConnectionHint));
        OnPropertyChanged(nameof(CopyCodeStatus));
        OnPropertyChanged(nameof(SaveError));
    }

    public void Dispose()
    {
        lock (_ctsGate)
        {
            if (_disposed)
                return;
            _disposed = true;
            _testConnectionVersion++;
            _activeCts?.Cancel();
            _activeCts = null;
            _modelFieldsVersion++;
            _modelFieldsCts?.Cancel();
            _modelFieldsCts = null;
        }
    }
}
