using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KotobaSenpai.App.Resources;
using KotobaSenpai.Core.Anki;
using KotobaSenpai.Core.Localization;
using KotobaSenpai.Core.Logging;
using KotobaSenpai.Core.Threading;

namespace KotobaSenpai.App.ViewModels;

/// <summary>Owns Settings -> Anki state: connection settings, field mappings, setup guide actions, and deck/model discovery.</summary>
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
    private CancellationTokenSource? _activeCts;
    private bool _disposed;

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
            if (SetProperty(ref _endpointUrl, value))
                SaveCurrent();
        }
    }

    public string ApiKey
    {
        get => _apiKey;
        set
        {
            if (SetProperty(ref _apiKey, value))
                SaveCurrent();
        }
    }

    public string DeckName
    {
        get => _deckName;
        set
        {
            if (SetProperty(ref _deckName, value))
                SaveCurrent();
        }
    }

    public string ModelName
    {
        get => _modelName;
        set
        {
            if (SetProperty(ref _modelName, value))
            {
                SaveCurrent();
                if (!string.IsNullOrWhiteSpace(value) && IsConnected)
                    _ = LoadModelFieldsAsync(value);
            }
        }
    }

    public string WordField
    {
        get => _wordField;
        set
        {
            if (SetProperty(ref _wordField, value))
                SaveCurrent();
        }
    }

    public string ReadingField
    {
        get => _readingField;
        set
        {
            if (SetProperty(ref _readingField, value))
                SaveCurrent();
        }
    }

    public string PitchField
    {
        get => _pitchField;
        set
        {
            if (SetProperty(ref _pitchField, value))
                SaveCurrent();
        }
    }

    public string SentenceField
    {
        get => _sentenceField;
        set
        {
            if (SetProperty(ref _sentenceField, value))
                SaveCurrent();
        }
    }

    public string MeaningField
    {
        get => _meaningField;
        set
        {
            if (SetProperty(ref _meaningField, value))
                SaveCurrent();
        }
    }

    public string ScreenshotField
    {
        get => _screenshotField;
        set
        {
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
        if (IsBusy)
            return;

        if (!AnkiConnectConfiguration.TryValidateEndpointUrl(EndpointUrl, out var normalizedUrl))
        {
            IsConnected = false;
            SetStatus(ResourceKeys.Anki_Error_InvalidEndpoint, ResourceKeys.Anki_Hint_Endpoint);
            return;
        }

        _activeCts?.Cancel();
        _activeCts?.Dispose();
        var cts = new CancellationTokenSource();
        _activeCts = cts;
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
                    if (_disposed) return;
                    IsConnected = false;
                    ApplyErrorStatus(versionResult.ErrorCode);
                });
                return;
            }

            var decksResult = await _client.GetDeckNamesAsync(endpoint, token);
            if (!decksResult.IsSuccess)
            {
                _uiThread.Post(() =>
                {
                    if (_disposed) return;
                    IsConnected = false;
                    ApplyErrorStatus(decksResult.ErrorCode);
                });
                return;
            }

            var modelsResult = await _client.GetModelNamesAsync(endpoint, token);
            if (!modelsResult.IsSuccess)
            {
                _uiThread.Post(() =>
                {
                    if (_disposed) return;
                    IsConnected = false;
                    ApplyErrorStatus(modelsResult.ErrorCode);
                });
                return;
            }

            var decks = decksResult.Value ?? [];
            var models = modelsResult.Value ?? [];
            var effectiveModel = !string.IsNullOrWhiteSpace(ModelName) && models.Contains(ModelName)
                ? ModelName
                : models.Count > 0 ? models[0] : string.Empty;

            var fieldsResult = string.IsNullOrWhiteSpace(effectiveModel)
                ? null
                : await _client.GetModelFieldNamesAsync(endpoint, effectiveModel, token);

            _uiThread.Post(() =>
            {
                if (_disposed)
                    return;

                ReplaceItems(Decks, decks);
                ReplaceItems(Models, models);
                EnsureSelectedValue(Decks, DeckName, value => DeckName = value);
                // Set backing field directly before flipping IsConnected to avoid a duplicate field fetch.
                if (SetProperty(ref _modelName, effectiveModel, nameof(ModelName)))
                    SaveCurrent();
                IsConnected = true;

                if (fieldsResult is { IsSuccess: true } okFields)
                {
                    var fields = okFields.Value ?? [];
                    ReplaceItems(ModelFields, fields);
                    if (string.IsNullOrWhiteSpace(WordField) && fields.Count > 0)
                        WordField = fields[0];
                }

                SetStatus(ResourceKeys.Anki_Status_Connected, null, versionResult.Value);
            });
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Cancelled due to a newer connection test or view model disposal.
        }
        catch (Exception ex)
        {
            _logger.LogWarning("[ANKI] Connection test failed: {0}", ex.Message);
            _uiThread.Post(() =>
            {
                if (_disposed) return;
                IsConnected = false;
                SetStatus(ResourceKeys.Anki_Status_ConnectionFailed, ResourceKeys.Anki_Hint_NotRunning);
            });
        }
        finally
        {
            if (ReferenceEquals(_activeCts, cts))
                _activeCts = null;
            cts.Dispose();
            _uiThread.Post(() =>
            {
                if (!_disposed)
                    IsBusy = false;
            });
        }
    }

    private async Task LoadModelFieldsAsync(string modelName)
    {
        if (!AnkiConnectConfiguration.TryValidateEndpointUrl(EndpointUrl, out var normalizedUrl))
            return;

        var endpoint = new AnkiConnectEndpoint(normalizedUrl, ApiKey.Trim());
        var token = _activeCts?.Token ?? CancellationToken.None;
        AnkiConnectResult<IReadOnlyList<string>> fieldsResult;
        try
        {
            fieldsResult = await _client.GetModelFieldNamesAsync(endpoint, modelName, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return;
        }
        if (!fieldsResult.IsSuccess)
            return;

        _uiThread.Post(() =>
        {
            if (_disposed)
                return;

            var fields = fieldsResult.Value ?? [];
            ReplaceItems(ModelFields, fields);
            if (string.IsNullOrWhiteSpace(WordField) && fields.Count > 0)
                WordField = fields[0];
        });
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

    private void SaveCurrent()
    {
        if (_disposed)
            return;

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
    }

    private static void ReplaceItems(ObservableCollection<string> target, IReadOnlyList<string> source)
    {
        target.Clear();
        foreach (var item in source)
            target.Add(item);
    }

    private static void EnsureSelectedValue(ObservableCollection<string> options, string current, Action<string> assign)
    {
        if (!string.IsNullOrWhiteSpace(current) && options.Contains(current))
            return;
        if (options.Count > 0)
            assign(options[0]);
    }

    public void RefreshLanguage()
    {
        OnPropertyChanged(nameof(ConnectionStatus));
        OnPropertyChanged(nameof(ConnectionHint));
        OnPropertyChanged(nameof(CopyCodeStatus));
    }

    public void Dispose()
    {
        _disposed = true;
        _activeCts?.Cancel();
        _activeCts?.Dispose();
        _activeCts = null;
    }
}
