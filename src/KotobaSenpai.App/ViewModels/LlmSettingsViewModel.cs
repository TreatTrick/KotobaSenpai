using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KotobaSenpai.App.Resources;
using KotobaSenpai.Core.Llm;
using KotobaSenpai.Core.Localization;
using KotobaSenpai.Core.Settings;
using KotobaSenpai.Core.Threading;

namespace KotobaSenpai.App.ViewModels;

public sealed partial class LlmProtocolChoice(string id, string name) : ObservableObject
{
    public string Id { get; } = id;

    [ObservableProperty]
    private string _name = name;
}

public sealed partial class LlmSettingsViewModel : ObservableObject, IDisposable
{
    private readonly ISettingsService _settings;
    private readonly ILlmModelCatalog _catalog;
    private readonly IStringLocalizer _localizer;
    private readonly LlmConfigurationService _configuration;
    private readonly LlmAnalysisPreferences _llmPreferences;
    private readonly LatestOperationSlot _fetchSlot = new();
    private readonly LatestOperationSlot _configurationSlot = new();

    private string? _modelStatusKey;
    private object[] _modelStatusArguments = [];
    private bool _disposed;
    private bool _syncingEnabled;
    private string? _configurationStatusKey;
    private string? _promptCopyStatusKey;
    private AgentResultCode? _validationErrorCode;
    private string? _validationErrorKey;
    private string? _validationErrorDetail;

    public LlmSettingsViewModel(ISettingsService settings, ILlmModelCatalog catalog, IStringLocalizer localizer,
        LlmConfigurationService configuration, LlmAnalysisPreferences llmPreferences)
    {
        _settings = settings;
        _catalog = catalog;
        _localizer = localizer;
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        _llmPreferences = llmPreferences ?? throw new ArgumentNullException(nameof(llmPreferences));
        var initial = LlmSettingsPreferences.Load(settings);
        _protocol = initial.Protocol;
        _endpoint = initial.Endpoint;
        _apiKey = initial.ApiKey;
        _model = initial.Model;
        _isLlmEnabled = _llmPreferences.Enabled;
        RefreshProtocolChoices();
        IsConfigurationUsable = _configuration.GetStatus().Verified;
        _llmPreferences.Changed += OnLlmPreferencesChanged;
        _localizer.CultureChanged += OnCultureChanged;
    }

    public ObservableCollection<LlmModelInfo> Models { get; } = [];
    public ObservableCollection<LlmProtocolChoice> Protocols { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowLocalModeNotice))]
    private bool _isLlmEnabled = true;

    public bool ShowLocalModeNotice => !IsLlmEnabled;
    public string LocalModeNotice => _localizer.Get(ResourceKeys.Llm_LocalModeNotice);

    partial void OnIsLlmEnabledChanged(bool value)
    {
        if (_syncingEnabled)
            return;
        _llmPreferences.Enabled = value;
    }

    private void OnLlmPreferencesChanged(object? sender, EventArgs e)
    {
        if (_disposed || IsLlmEnabled == _llmPreferences.Enabled)
            return;
        _syncingEnabled = true;
        try
        {
            IsLlmEnabled = _llmPreferences.Enabled;
        }
        finally
        {
            _syncingEnabled = false;
        }
    }

    [ObservableProperty]
    private string _protocol = LlmProtocolIds.OpenAiResponses;

    [ObservableProperty]
    private string _endpoint = string.Empty;

    [ObservableProperty]
    private string _apiKey = string.Empty;

    [ObservableProperty]
    private string _model = string.Empty;

    [ObservableProperty]
    private bool _isFetchingModels;

    [ObservableProperty]
    private bool _isApiKeyVisible;

    [ObservableProperty]
    private string _modelStatus = string.Empty;

    [ObservableProperty]
    private string _configurationStatus = string.Empty;

    [ObservableProperty]
    private string _promptCopyStatus = string.Empty;

    [ObservableProperty]
    private bool _isPromptCopied;

    [ObservableProperty]
    private bool _isCheckingConfiguration;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ConfigurationValidationMessage))]
    private bool _isConfigurationUsable;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ConfigurationValidationMessage))]
    private bool _isConfigurationUnavailable;

    [ObservableProperty]
    private string _configurationErrorDetails = string.Empty;

    public string ConfigurationValidationMessage => IsConfigurationUsable ? _localizer.Get("Agent_ConfigurationUsable")
        : IsConfigurationUnavailable ? _localizer.Get("Agent_ConfigurationUnavailable") : string.Empty;

    partial void OnProtocolChanged(string value)
    {
        LlmSettingsPreferences.SaveProtocol(_settings, value);
        OnFieldSaved();
        CancelStaleFetch();
    }

    partial void OnEndpointChanged(string value)
    {
        LlmSettingsPreferences.SaveEndpoint(_settings, value);
        OnFieldSaved();
        CancelStaleFetch();
    }

    partial void OnApiKeyChanged(string value)
    {
        LlmSettingsPreferences.SaveApiKey(_settings, value);
        OnFieldSaved();
        CancelStaleFetch();
    }

    partial void OnModelChanged(string value)
    {
        LlmSettingsPreferences.SaveModel(_settings, value);
        OnFieldSaved();
    }

    private void OnFieldSaved()
    {
        _configurationSlot.Cancel();
        IsCheckingConfiguration = false;
        SetValidation(null);
        SetConfigurationStatus(null);
    }

    public string? CreateAgentPrompt(string? cliPath)
    {
        if (string.IsNullOrWhiteSpace(cliPath))
        {
            SetPromptCopyStatus("Agent_ToolMissing");
            return null;
        }
        return AgentPromptBuilder.Build(_localizer, cliPath);
    }

    public void ReportPromptCopy(bool succeeded) => SetPromptCopyStatus(succeeded ? "Agent_PromptCopied" : "Agent_CopyFailed", succeeded);
    public void ReportErrorCopy(bool succeeded) => SetConfigurationStatus(succeeded ? "Agent_ErrorCopied" : "Agent_ErrorCopyFailed");

    [RelayCommand]
    private void CancelConfiguration()
    {
        if (!IsCheckingConfiguration)
            return;
        _configurationSlot.Cancel();
        IsCheckingConfiguration = false;
        SetConfigurationStatus(ResourceKeys.Llm_FetchCancelled);
    }

    [RelayCommand]
    private async Task CheckConfigurationAsync(CancellationToken cancellationToken)
    {
        if (IsCheckingConfiguration || _disposed)
            return;

        using var lease = _configurationSlot.BeginNext(cancellationToken);
        if (lease.Token.IsCancellationRequested && !lease.IsCurrent)
            return;

        IsCheckingConfiguration = true;
        SetValidation(null);
        SetConfigurationStatus("Agent_Checking");
        try
        {
            var result = await _configuration.CheckCurrentAsync(lease.Token);
            if (_disposed || !lease.IsCurrent)
                return;
            SetConfigurationStatus(result.Code == AgentResultCode.Cancelled ? ResourceKeys.Llm_FetchCancelled : null);
            if (result.Code == AgentResultCode.Ok)
            {
                IsLlmEnabled = true;
                SetValidation(true);
            }
            else if (result.Code != AgentResultCode.Cancelled)
                SetValidation(false, result.Code, result.ErrorDetail);
        }
        catch (OperationCanceledException)
        {
            if (!_disposed && lease.IsCurrent)
                SetConfigurationStatus(ResourceKeys.Llm_FetchCancelled);
        }
        catch (Exception)
        {
            if (!_disposed && lease.IsCurrent)
            {
                SetConfigurationStatus(null);
                SetLocalValidationFailure("Agent_CheckFailed");
            }
        }
        finally
        {
            if (!_disposed && lease.IsCurrent)
                IsCheckingConfiguration = false;
        }
    }

    private void SetConfigurationStatus(string? key)
    {
        _configurationStatusKey = key;
        ConfigurationStatus = key is null ? string.Empty : _localizer.Get(key);
    }

    private void SetPromptCopyStatus(string key, bool copied = false)
    {
        _promptCopyStatusKey = key;
        PromptCopyStatus = _localizer.Get(key);
        IsPromptCopied = copied;
    }

    private void SetValidation(bool? usable, AgentResultCode? errorCode = null, string? detail = null)
    {
        IsConfigurationUsable = usable == true;
        IsConfigurationUnavailable = usable == false;
        _validationErrorCode = errorCode;
        _validationErrorKey = null;
        _validationErrorDetail = detail;
        RefreshValidationError();
    }

    /// <summary>Failure raised by the page itself rather than by the shared use case, so it carries a resource key.</summary>
    private void SetLocalValidationFailure(string resourceKey)
    {
        IsConfigurationUsable = false;
        IsConfigurationUnavailable = true;
        _validationErrorCode = null;
        _validationErrorKey = resourceKey;
        _validationErrorDetail = null;
        RefreshValidationError();
    }

    /// <summary>Maps a Core result code to its localized explanation; this mapping belongs to the presentation layer.</summary>
    private static string KeyFor(AgentResultCode code) => code switch
    {
        AgentResultCode.MissingApiKey => ResourceKeys.Llm_ApiKeyRequired,
        AgentResultCode.MissingEndpoint or AgentResultCode.InvalidEndpoint => ResourceKeys.Llm_EndpointRequired,
        AgentResultCode.MissingModel => "Agent_ModelRequired",
        AgentResultCode.AuthenticationFailed => ResourceKeys.Llm_AuthenticationFailed,
        AgentResultCode.Timeout => ResourceKeys.Llm_Timeout,
        AgentResultCode.TransportError => "Agent_ConnectionFailed",
        AgentResultCode.RateLimited => "Agent_RateLimited",
        AgentResultCode.ProviderUnavailable => "Agent_ProviderUnavailable",
        AgentResultCode.Conflict => "Agent_Conflict",
        _ => "Agent_ValidationFailed",
    };

    private void RefreshValidationError()
    {
        if (_validationErrorCode is null && _validationErrorKey is null)
        {
            ConfigurationErrorDetails = string.Empty;
            return;
        }
        var key = _validationErrorKey ?? KeyFor(_validationErrorCode!.Value);
        var wire = _validationErrorCode is { } mapped ? mapped.ToWire() : "check_failed";
        var text = $"{_localizer.Get(key)} [{wire}]";
        if (!string.IsNullOrWhiteSpace(_validationErrorDetail))
            text += Environment.NewLine + _validationErrorDetail;
        ConfigurationErrorDetails = string.IsNullOrEmpty(ApiKey) ? text
            : text.Replace(ApiKey, "[REDACTED]", StringComparison.Ordinal)
                .Replace(Uri.EscapeDataString(ApiKey), "[REDACTED]", StringComparison.Ordinal);
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task FetchModelsAsync()
    {
        _fetchSlot.Cancel();
        IsFetchingModels = false;
        if (string.IsNullOrWhiteSpace(Endpoint))
        {
            SetModelStatus(ResourceKeys.Llm_EndpointRequired);
            return;
        }
        if (string.IsNullOrWhiteSpace(ApiKey))
        {
            SetModelStatus(ResourceKeys.Llm_ApiKeyRequired);
            return;
        }

        using var lease = _fetchSlot.BeginNext();
        if (lease.Token.IsCancellationRequested)
            return;

        IsFetchingModels = true;
        SetModelStatus(ResourceKeys.Llm_LoadingModels);
        try
        {
            var result = await _catalog.GetModelsAsync(new LlmModelCatalogRequest(Endpoint, ApiKey, Protocol), lease.Token);
            if (_disposed || !lease.IsCurrent)
                return;
            if (result.Succeeded)
            {
                Models.Clear();
                foreach (var entry in result.Models)
                    Models.Add(entry);
                if (Models.Count == 0)
                    SetModelStatus(ResourceKeys.Llm_NoModels);
                else
                    SetModelStatus(ResourceKeys.Llm_ModelsLoaded, Models.Count);
            }
            else
            {
                SetModelStatus(result.Failure switch
                {
                    LlmModelCatalogFailure.Authentication => ResourceKeys.Llm_AuthenticationFailed,
                    LlmModelCatalogFailure.Timeout => ResourceKeys.Llm_Timeout,
                    LlmModelCatalogFailure.Unsupported or LlmModelCatalogFailure.NotFound => ResourceKeys.Llm_CatalogUnavailable,
                    LlmModelCatalogFailure.Empty => ResourceKeys.Llm_NoModels,
                    LlmModelCatalogFailure.MissingEndpoint => ResourceKeys.Llm_EndpointRequired,
                    LlmModelCatalogFailure.MissingApiKey => ResourceKeys.Llm_ApiKeyRequired,
                    LlmModelCatalogFailure.Cancelled => ResourceKeys.Llm_FetchCancelled,
                    _ => ResourceKeys.Llm_FetchFailed,
                });
            }
        }
        catch (OperationCanceledException) when (lease.Token.IsCancellationRequested)
        {
        }
        catch
        {
            if (!_disposed && lease.IsCurrent)
                SetModelStatus(ResourceKeys.Llm_FetchFailed);
        }
        finally
        {
            if (!_disposed && lease.IsCurrent)
                IsFetchingModels = false;
        }
    }

    [RelayCommand]
    private void ToggleApiKeyVisibility() => IsApiKeyVisible = !IsApiKeyVisible;

    private void RefreshProtocolChoices()
    {
        foreach (var option in LlmProtocolIds.Options)
        {
            var name = _localizer.Get(option.DisplayNameKey);
            if (Protocols.FirstOrDefault(choice => choice.Id == option.Id) is { } existing)
                existing.Name = name;
            else
                Protocols.Add(new LlmProtocolChoice(option.Id, name));
        }
    }

    private void OnCultureChanged(object? sender, EventArgs e)
    {
        RefreshProtocolChoices();
        if (_modelStatusKey is not null)
            ModelStatus = _localizer.Get(_modelStatusKey, _modelStatusArguments);
        if (_configurationStatusKey is not null)
            ConfigurationStatus = _localizer.Get(_configurationStatusKey);
        if (_promptCopyStatusKey is not null)
            PromptCopyStatus = _localizer.Get(_promptCopyStatusKey);
        OnPropertyChanged(nameof(ConfigurationValidationMessage));
        OnPropertyChanged(nameof(LocalModeNotice));
        RefreshValidationError();
    }

    private void SetModelStatus(string key, params object[] args)
    {
        _modelStatusKey = key;
        _modelStatusArguments = args;
        ModelStatus = _localizer.Get(key, args);
    }

    private void CancelStaleFetch()
    {
        if (!IsFetchingModels)
            return;
        _fetchSlot.Cancel();
        IsFetchingModels = false;
        _modelStatusKey = null;
        ModelStatus = string.Empty;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _llmPreferences.Changed -= OnLlmPreferencesChanged;
        _localizer.CultureChanged -= OnCultureChanged;
        _configurationSlot.Dispose();
        _fetchSlot.Dispose();
    }
}
