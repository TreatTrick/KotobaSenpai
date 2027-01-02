using KotobaSenpai.Core.Logging;
using KotobaSenpai.Core.Speech;

namespace KotobaSenpai.Core.Anki;

/// <summary>Coordinates validation, duplicate checking, deduplicated screenshot/audio upload, and note creation for AnkiConnect.</summary>
public sealed class AnkiExportCoordinator
{
    private readonly AnkiConnectPreferences _preferences;
    private readonly IAnkiConnectClient _client;
    private readonly IAnkiScreenshotProvider? _screenshotProvider;
    private readonly IAnkiAudioProvider? _audioProvider;
    private readonly ILogger? _logger;

    public AnkiExportCoordinator(
        AnkiConnectPreferences preferences,
        IAnkiConnectClient client,
        IAnkiScreenshotProvider? screenshotProvider = null,
        IAnkiAudioProvider? audioProvider = null,
        ILogger? logger = null)
    {
        _preferences = preferences ?? throw new ArgumentNullException(nameof(preferences));
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _screenshotProvider = screenshotProvider;
        _audioProvider = audioProvider;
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

        var hasScreenshotMapping = config.IncludeScreenshot && !string.IsNullOrWhiteSpace(config.ScreenshotField);
        var hasWordAudioMapping = !string.IsNullOrWhiteSpace(config.WordAudioField);
        var hasSentenceAudioMapping = !string.IsNullOrWhiteSpace(config.SentenceAudioField);

        // Pin the immutable frame snapshot before async I/O so background exports never grab a later scene.
        var screenshotCapture = hasScreenshotMapping ? _screenshotProvider?.CaptureCurrentReference() : null;

        // Check duplicate strictly before screenshot encoding, TTS synthesis, transcoding, or media upload.
        var candidatePayload = AnkiNotePayloadBuilder.Build(draft, config);
        if (candidatePayload.Fields.Count == 0
            && !hasScreenshotMapping
            && !hasWordAudioMapping
            && !hasSentenceAudioMapping)
        {
            return new AnkiExportResult(AnkiExportStatus.MissingFieldMapping);
        }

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

        string? storedScreenshotFileName = null;
        if (hasScreenshotMapping && screenshotCapture is not null)
        {
            var (fileName, fatalFailure) = await UploadScreenshotIfNeededAsync(
                endpoint, screenshotCapture, config.ScreenshotQuality, cancellationToken).ConfigureAwait(false);
            if (fatalFailure is not null)
                return fatalFailure;
            storedScreenshotFileName = fileName;
        }

        var resolvedAudioByPronunciation = new Dictionary<(int StyleId, string SerializedKana), string?>();
        string? storedWordAudioFileName = null;
        if (hasWordAudioMapping)
        {
            var (fileName, fatalFailure) = await ResolveAudioIfNeededAsync(
                endpoint, draft.WordUtterance, resolvedAudioByPronunciation, "word", cancellationToken).ConfigureAwait(false);
            if (fatalFailure is not null)
                return fatalFailure;
            storedWordAudioFileName = fileName;
        }

        string? storedSentenceAudioFileName = null;
        if (hasSentenceAudioMapping)
        {
            var (fileName, fatalFailure) = await ResolveAudioIfNeededAsync(
                endpoint, draft.SentenceUtterance, resolvedAudioByPronunciation, "sentence", cancellationToken).ConfigureAwait(false);
            if (fatalFailure is not null)
                return fatalFailure;
            storedSentenceAudioFileName = fileName;
        }

        var finalPayload = storedScreenshotFileName is null
            && storedWordAudioFileName is null
            && storedSentenceAudioFileName is null
            ? candidatePayload
            : AnkiNotePayloadBuilder.Build(
                draft,
                config,
                storedScreenshotFileName,
                storedWordAudioFileName,
                storedSentenceAudioFileName);

        if (finalPayload.Fields.Count == 0)
            return new AnkiExportResult(AnkiExportStatus.MissingFieldMapping);

        var addResult = await _client.AddNoteAsync(endpoint, finalPayload, cancellationToken).ConfigureAwait(false);
        if (!addResult.IsSuccess)
            return MapFailure(addResult.ErrorCode, addResult.ErrorMessage);

        return new AnkiExportResult(AnkiExportStatus.Added, addResult.Value);
    }

    private async Task<(string? FileName, AnkiExportResult? FatalFailure)> UploadScreenshotIfNeededAsync(
        AnkiConnectEndpoint endpoint,
        IAnkiScreenshotCapture screenshotCapture,
        AnkiScreenshotQuality quality,
        CancellationToken cancellationToken)
    {
        // Offload JPEG encoding and Base64 conversion from the caller (typically the UI thread).
        var screenshot = await Task
            .Run(() => screenshotCapture.Encode(quality), cancellationToken)
            .ConfigureAwait(false);
        if (screenshot is null
            || string.IsNullOrWhiteSpace(screenshot.FileName)
            || string.IsNullOrWhiteSpace(screenshot.Base64Data))
        {
            return (null, null);
        }

        var (exists, lookupFailure) = await CheckMediaExistsAsync(
            endpoint, screenshot.FileName, "screenshot", cancellationToken).ConfigureAwait(false);
        if (lookupFailure is not null)
            return (null, lookupFailure);
        if (exists)
            return (screenshot.FileName, null);

        var storeResult = await _client
            .StoreMediaFileAsync(endpoint, screenshot.FileName, screenshot.Base64Data, cancellationToken)
            .ConfigureAwait(false);
        if (storeResult.IsSuccess && !string.IsNullOrWhiteSpace(storeResult.Value))
            return (storeResult.Value, null);

        if (IsFatalMediaError(storeResult.ErrorCode))
            return (null, MapFailure(storeResult.ErrorCode, storeResult.ErrorMessage));

        _logger?.LogWarning("[ANKI] Failed to upload screenshot media: {0}", storeResult.ErrorMessage ?? "unknown error");
        return (null, null);
    }

    private async Task<(string? FileName, AnkiExportResult? FatalFailure)> ResolveAudioIfNeededAsync(
        AnkiConnectEndpoint endpoint,
        SpeechUtterance? utterance,
        Dictionary<(int StyleId, string SerializedKana), string?> resolvedCache,
        string slotName,
        CancellationToken cancellationToken)
    {
        if (utterance is not { HasContent: true } || _audioProvider is not { IsAvailable: true })
            return (null, null);

        var descriptor = _audioProvider.TryDescribe(utterance);
        if (descriptor is null || string.IsNullOrWhiteSpace(descriptor.PreferredFileName))
            return (null, null);

        var cacheKey = (descriptor.StyleId, descriptor.SerializedKana);
        if (resolvedCache.TryGetValue(cacheKey, out var cachedFileName))
            return (cachedFileName, null);

        var (preferredExists, preferredLookupFailure) = await CheckMediaExistsAsync(
            endpoint, descriptor.PreferredFileName, $"{slotName} audio", cancellationToken).ConfigureAwait(false);
        if (preferredLookupFailure is not null)
            return (null, preferredLookupFailure);
        if (preferredExists)
        {
            resolvedCache[cacheKey] = descriptor.PreferredFileName;
            return (descriptor.PreferredFileName, null);
        }

        AnkiAudioData? audioData;
        try
        {
            audioData = await _audioProvider
                .SynthesizeAndEncodeAsync(utterance, descriptor, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger?.LogWarning("[ANKI] Failed to synthesize {0} audio: {1}", slotName, ex.Message);
            resolvedCache[cacheKey] = null;
            return (null, null);
        }

        if (audioData is null
            || string.IsNullOrWhiteSpace(audioData.FileName)
            || string.IsNullOrWhiteSpace(audioData.Base64Data))
        {
            resolvedCache[cacheKey] = null;
            return (null, null);
        }

        // If the provider fell back to WAV (different from preferred MP3 filename), check existence before upload.
        if (!string.Equals(audioData.FileName, descriptor.PreferredFileName, StringComparison.Ordinal))
        {
            var (fallbackExists, fallbackLookupFailure) = await CheckMediaExistsAsync(
                endpoint, audioData.FileName, $"{slotName} audio", cancellationToken).ConfigureAwait(false);
            if (fallbackLookupFailure is not null)
                return (null, fallbackLookupFailure);
            if (fallbackExists)
            {
                resolvedCache[cacheKey] = audioData.FileName;
                return (audioData.FileName, null);
            }
        }

        var storeResult = await _client
            .StoreMediaFileAsync(endpoint, audioData.FileName, audioData.Base64Data, cancellationToken)
            .ConfigureAwait(false);
        if (storeResult.IsSuccess && !string.IsNullOrWhiteSpace(storeResult.Value))
        {
            resolvedCache[cacheKey] = storeResult.Value;
            return (storeResult.Value, null);
        }

        if (IsFatalMediaError(storeResult.ErrorCode))
            return (null, MapFailure(storeResult.ErrorCode, storeResult.ErrorMessage));

        _logger?.LogWarning("[ANKI] Failed to upload {0} audio media: {1}", slotName, storeResult.ErrorMessage ?? "unknown error");
        resolvedCache[cacheKey] = null;
        return (null, null);
    }

    private async Task<(bool Exists, AnkiExportResult? FatalFailure)> CheckMediaExistsAsync(
        AnkiConnectEndpoint endpoint,
        string fileName,
        string mediaLabel,
        CancellationToken cancellationToken)
    {
        var lookupResult = await _client
            .GetMediaFilesNamesAsync(endpoint, fileName, cancellationToken)
            .ConfigureAwait(false);
        if (lookupResult.IsSuccess)
        {
            var exists = lookupResult.Value?.Contains(fileName, StringComparer.Ordinal) == true;
            return (exists, null);
        }

        if (IsFatalMediaError(lookupResult.ErrorCode))
            return (false, MapFailure(lookupResult.ErrorCode, lookupResult.ErrorMessage));

        if (lookupResult.ErrorCode is AnkiErrorCode.AddOnMissing or AnkiErrorCode.ApiError)
        {
            _logger?.LogWarning(
                "[ANKI] Could not query existing {0} media via getMediaFilesNames ({1}); falling back to upload.",
                mediaLabel,
                lookupResult.ErrorMessage ?? lookupResult.ErrorCode.ToString());
            return (false, null);
        }

        _logger?.LogWarning(
            "[ANKI] Unexpected error querying existing {0} media via getMediaFilesNames ({1}); falling back to upload.",
            mediaLabel,
            lookupResult.ErrorMessage ?? lookupResult.ErrorCode.ToString());
        return (false, null);
    }

    private static bool IsFatalMediaError(AnkiErrorCode errorCode) => errorCode is
        AnkiErrorCode.ConnectionRefused
        or AnkiErrorCode.Timeout
        or AnkiErrorCode.InvalidEndpoint
        or AnkiErrorCode.InvalidApiKey;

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
