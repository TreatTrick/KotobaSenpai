using KotobaSenpai.Core.Logging;

namespace KotobaSenpai.Core.Anki;

/// <summary>Coordinates configuration validation, screenshot upload, duplicate checking, and note creation for AnkiConnect.</summary>
public sealed class AnkiExportCoordinator
{
    private readonly AnkiConnectPreferences _preferences;
    private readonly IAnkiConnectClient _client;
    private readonly IAnkiScreenshotProvider? _screenshotProvider;
    private readonly ILogger? _logger;

    public AnkiExportCoordinator(
        AnkiConnectPreferences preferences,
        IAnkiConnectClient client,
        IAnkiScreenshotProvider? screenshotProvider = null,
        ILogger? logger = null)
    {
        _preferences = preferences ?? throw new ArgumentNullException(nameof(preferences));
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _screenshotProvider = screenshotProvider;
        _logger = logger;
    }

    public event EventHandler? AvailabilityChanged
    {
        add => _preferences.Changed += value;
        remove => _preferences.Changed -= value;
    }

    public bool IsEnabled => _preferences.IsEnabled;

    public async Task<AnkiExportResult> AddCardAsync(AnkiCardDraft draft, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(draft);

        var config = _preferences.Current;
        if (!config.Enabled)
            return new AnkiExportResult(AnkiExportStatus.Disabled);

        if (string.IsNullOrWhiteSpace(config.DeckName) || string.IsNullOrWhiteSpace(config.ModelName))
            return new AnkiExportResult(AnkiExportStatus.NotConfigured);

        if (!config.HasAnyFieldMapping)
            return new AnkiExportResult(AnkiExportStatus.MissingFieldMapping);

        if (!AnkiConnectConfiguration.TryValidateEndpointUrl(config.EndpointUrl, out var normalizedUrl))
            return new AnkiExportResult(AnkiExportStatus.ConnectionFailed, Detail: "Invalid AnkiConnect endpoint URL.");

        var endpoint = new AnkiConnectEndpoint(normalizedUrl, config.ApiKey.Trim());

        // Check duplicate before uploading screenshot media to avoid orphan media files.
        var candidatePayload = AnkiNotePayloadBuilder.Build(draft, config);
        var hasScreenshotMapping = config.IncludeScreenshot && !string.IsNullOrWhiteSpace(config.ScreenshotField);
        if (candidatePayload.Fields.Count == 0 && !hasScreenshotMapping)
            return new AnkiExportResult(AnkiExportStatus.MissingFieldMapping);

        if (candidatePayload.Fields.Count > 0)
        {
            var canAddResult = await _client
                .CanAddNotesWithErrorDetailAsync(endpoint, [candidatePayload], cancellationToken)
                .ConfigureAwait(false);
            if (!canAddResult.IsSuccess)
                return MapFailure(canAddResult.ErrorCode, canAddResult.ErrorMessage);

            if (canAddResult.Value is { Count: > 0 } details && !details[0].CanAdd)
            {
                var detailError = details[0].Error;
                if (string.IsNullOrWhiteSpace(detailError))
                    return new AnkiExportResult(AnkiExportStatus.Duplicate);

                var classified = AnkiConnectJsonProtocol.ClassifyError(detailError);
                return classified == AnkiErrorCode.ApiError
                    ? new AnkiExportResult(AnkiExportStatus.RequestFailed, Detail: detailError)
                    : MapFailure(classified, detailError);
            }
        }

        string? storedFileName = null;
        if (config.IncludeScreenshot
            && !string.IsNullOrWhiteSpace(config.ScreenshotField)
            && _screenshotProvider is not null)
        {
            // Offload PNG/base64 encoding from the caller (typically the UI thread).
            var screenshot = await Task
                .Run(() => _screenshotProvider.TryCaptureCurrentScreenshot(draft.Word), cancellationToken)
                .ConfigureAwait(false);
            if (screenshot is not null && !string.IsNullOrWhiteSpace(screenshot.Base64Data))
            {
                var storeResult = await _client
                    .StoreMediaFileAsync(endpoint, screenshot.FileName, screenshot.Base64Data, cancellationToken)
                    .ConfigureAwait(false);
                if (storeResult.IsSuccess && !string.IsNullOrWhiteSpace(storeResult.Value))
                {
                    storedFileName = storeResult.Value;
                }
                else
                {
                    _logger?.LogWarning("[ANKI] Failed to upload screenshot media: {0}", storeResult.ErrorMessage ?? "unknown error");
                }
            }
        }

        var finalPayload = storedFileName is null
            ? candidatePayload
            : AnkiNotePayloadBuilder.Build(draft, config, storedFileName);

        if (finalPayload.Fields.Count == 0)
            return new AnkiExportResult(AnkiExportStatus.MissingFieldMapping);

        var addResult = await _client.AddNoteAsync(endpoint, finalPayload, cancellationToken).ConfigureAwait(false);
        if (!addResult.IsSuccess)
            return MapFailure(addResult.ErrorCode, addResult.ErrorMessage);

        return new AnkiExportResult(AnkiExportStatus.Added, addResult.Value);
    }

    private static AnkiExportResult MapFailure(AnkiErrorCode errorCode, string? message) => errorCode switch
    {
        AnkiErrorCode.ConnectionRefused or AnkiErrorCode.Timeout or AnkiErrorCode.InvalidEndpoint =>
            new AnkiExportResult(AnkiExportStatus.ConnectionFailed, Detail: message),
        AnkiErrorCode.InvalidApiKey =>
            new AnkiExportResult(AnkiExportStatus.InvalidApiKey, Detail: message),
        AnkiErrorCode.AddOnMissing =>
            new AnkiExportResult(AnkiExportStatus.AddOnMissing, Detail: message),
        AnkiErrorCode.DeckOrModelNotFound =>
            new AnkiExportResult(AnkiExportStatus.InvalidDeckOrModel, Detail: message),
        AnkiErrorCode.DuplicateNote =>
            new AnkiExportResult(AnkiExportStatus.Duplicate, Detail: message),
        _ =>
            new AnkiExportResult(AnkiExportStatus.RequestFailed, Detail: message),
    };
}
