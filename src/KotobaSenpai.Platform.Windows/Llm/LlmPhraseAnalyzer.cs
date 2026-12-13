using KotobaSenpai.Core.Diagnostics;
using KotobaSenpai.Core.PhraseAnalysis;
using System.Collections.Concurrent;
using System.Net.Http;
using System.Text.Json;
using KotobaSenpai.Core.Logging;
using KotobaSenpai.Core.Settings;
using KotobaSenpai.Core.Llm;

namespace KotobaSenpai.Platform.Windows.Llm;

/// <summary>
/// Protocol-agnostic adapter for <see cref="ILlmPhraseAnalyzer"/>. BYOK settings are read via <see cref="ISettingsService"/>;
/// transport, protocol resolution, authentication, error mapping, cancellation/timeout live here; the request/response envelope is handed to the
/// selected <see cref="ILlmProtocol"/>. Skips the call when no key is configured. Cancellation/timeout/transport/refusal/
/// malformed JSON are all mapped to retryable diagnostics rather than thrown through the recognition flow.
/// </summary>
public sealed class LlmPhraseAnalyzer : ILlmPhraseAnalyzer
{
    private readonly ISettingsService _settings;
    private readonly HttpClient _http;
    private readonly ILlmProtocol? _fixedProtocol;
    private readonly LlmProtocolRegistry _protocolRegistry;
    private readonly PhrasePromptBuilder _promptBuilder;
    private readonly PhraseResponseParser _parser;
    private readonly IDiagnosticReporter? _diagnostics;
    private readonly ILogger? _logger;
    private readonly ConcurrentDictionary<(string ProtocolId, string ConfiguredEndpoint, string Model), Uri> _preferredEndpoints = new();
    private readonly ConcurrentDictionary<(string ProtocolId, string ConfiguredEndpoint, string Model), LlmProtocolTuning> _acceptedTuning = new();

    public LlmPhraseAnalyzer(
        ISettingsService settings,
        HttpClient httpClient,
        ILlmProtocol? protocol = null,
        PhrasePromptBuilder? promptBuilder = null,
        PhraseResponseParser? parser = null,
        IDiagnosticReporter? diagnostics = null,
        ILogger? logger = null,
        LlmProtocolRegistry? protocolRegistry = null)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _http = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _fixedProtocol = protocol;
        _protocolRegistry = protocolRegistry ?? new LlmProtocolRegistry();
        _promptBuilder = promptBuilder ?? new PhrasePromptBuilder();
        _parser = parser ?? new PhraseResponseParser();
        _diagnostics = diagnostics;
        _logger = logger;
    }

    public Task<PhraseAnalysisResult> AnalyzeAsync(
        PhraseAnalysisRequest request,
        CancellationToken cancellationToken = default)
        => AnalyzeAsync(request, LlmConfiguration.Read(_settings), cancellationToken);

    public async Task<PhraseAnalysisResult> AnalyzeAsync(
        PhraseAnalysisRequest request,
        LlmConfiguration configuration,
        CancellationToken cancellationToken = default,
        bool singleEndpoint = false)
    {
        var (protocolId, endpoint, apiKey, model) = configuration;
        if (string.IsNullOrWhiteSpace(apiKey) || string.IsNullOrWhiteSpace(endpoint) || string.IsNullOrWhiteSpace(model))
            return new PhraseAnalysisResult(PhraseAnalysisOutcome.NoKey, [], null);
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var endpointUri)
            || (endpointUri.Scheme != Uri.UriSchemeHttp && endpointUri.Scheme != Uri.UriSchemeHttps))
            return new PhraseAnalysisResult(PhraseAnalysisOutcome.NoKey, [], null);

        var protocol = _fixedProtocol ?? _protocolRegistry.Resolve(protocolId);

        string systemPrompt, userContent;
        try
        {
            (systemPrompt, userContent) = _promptBuilder.Build(request, protocol.PromptProfile);
        }
        catch (RequestTooLargeException ex)
        {
            return new PhraseAnalysisResult(PhraseAnalysisOutcome.InvalidResponse, [], ex.Message);
        }

        var route = (LlmProtocolIds.Normalize(protocolId), endpoint, model);
        var candidates = singleEndpoint ? [endpointUri] : protocol.GetAnalysisCandidates(endpointUri, model);
        if (!singleEndpoint && _preferredEndpoints.TryGetValue(route, out var preferred)
            && candidates.Contains(preferred) && candidates[0] != preferred)
            candidates = [preferred, .. candidates.Where(candidate => candidate != preferred)];

        // Start from the request shape this route already accepted, so a previously rejected optional field is never
        // sent again on the happy path. Single-endpoint probes always start from the protocol default so a learned
        // downgrade cannot make a probe pass while the real analysis path would have failed.
        var initialTuning = !singleEndpoint && _acceptedTuning.TryGetValue(route, out var cachedTuning)
            ? cachedTuning
            : LlmProtocolTuning.Default;
        var dispatch = await new LlmRequestDispatcher(_logger).SendAsync(
            protocol,
            _http,
            configuration,
            new LlmRequestOptions(systemPrompt, userContent, model)
            {
                IncludeSentenceTranslation = request.IncludeSentenceTranslation,
            },
            candidates,
            initialTuning,
            singleEndpoint,
            (candidate, requestBody, responseBody, statusCode, _) =>
            {
                _diagnostics?.RecordLlmExchange(request.RecognitionId, request.SegmentId, requestBody, responseBody,
                    "[]", "[]");
                if (!singleEndpoint
                    && statusCode is System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.MethodNotAllowed)
                    _preferredEndpoints.TryRemove(new(route, candidate));
            },
            cancellationToken).ConfigureAwait(false);

        if (dispatch.Status != LlmRequestDispatcher.Status.Accepted)
        {
            return dispatch.Status switch
            {
                LlmRequestDispatcher.Status.Timeout => new PhraseAnalysisResult(PhraseAnalysisOutcome.Timeout, [], null),
                LlmRequestDispatcher.Status.Cancelled => new PhraseAnalysisResult(PhraseAnalysisOutcome.Cancelled, [], null),
                LlmRequestDispatcher.Status.TransportError =>
                    new PhraseAnalysisResult(PhraseAnalysisOutcome.TransportError, [], dispatch.TransportMessage),
                _ => dispatch.StatusCode is { } status
                    ? new PhraseAnalysisResult(PhraseAnalysisOutcome.Refused, [],
                        $"Provider refused with HTTP {status} after trying {dispatch.EndpointsTried} endpoint(s).")
                    { ProviderStatusCode = status }
                    : new PhraseAnalysisResult(PhraseAnalysisOutcome.Refused, [],
                        "No analysis endpoint accepted the request."),
            };
        }

        var envelope = dispatch.Envelope!;
        var body = dispatch.RequestBody ?? string.Empty;
        var acceptedEndpoint = dispatch.Endpoint;
        var acceptedTuning = dispatch.Tuning;
        _logger?.LogInformation("LLM {0} ({1}) returned {2} from {3} in {4} ms",
            request.SegmentId, protocol.PromptProfile, dispatch.StatusCode ?? 0,
            acceptedEndpoint?.GetLeftPart(UriPartial.Path) ?? "<none>", dispatch.ElapsedMilliseconds);

        string groupsJson = "[]";
        string wordsJson = "[]";
        IReadOnlyList<ParsedPhraseGroup> groups;
        IReadOnlyList<ParsedWordMeaning> words;
        string? translation;
        try
        {
            var payload = protocol.ExtractPayload(envelope, request.IncludeSentenceTranslation);
            if (payload.RecoveryNote is not null)
                _logger?.LogWarning("LLM {0} ({1}) recovered assistant JSON: {2}",
                    request.SegmentId, protocol.PromptProfile, payload.RecoveryNote);
            groupsJson = payload.Groups.GetRawText();
            wordsJson = payload.Words.GetRawText();
            groups = _parser.ParseGroups(payload.Groups);
            words = _parser.ParseWords(payload.Words);
            translation = payload.Translation;
        }
        catch (Exception ex) when (ex is PhraseResponseException or JsonException or KeyNotFoundException or InvalidOperationException or ArgumentNullException)
        {
            // Protocol envelope or group structure mismatch (missing field / null text / non-JSON) → retryable warning, not thrown through the recognition flow.
            _diagnostics?.RecordLlmExchange(request.RecognitionId, request.SegmentId, body, envelope, groupsJson, wordsJson);
            return new PhraseAnalysisResult(PhraseAnalysisOutcome.MalformedJson, [], ex.Message);
        }

        if (!singleEndpoint && acceptedEndpoint is not null)
            _preferredEndpoints[route] = acceptedEndpoint;
        // Remember the request shape this route accepted so later requests succeed in a single round trip.
        if (!singleEndpoint)
            _acceptedTuning[route] = acceptedTuning;

        // Capture the raw request/response and extracted arrays with one shared exchange stamp for offline inspection.
        _diagnostics?.RecordLlmExchange(request.RecognitionId, request.SegmentId, body, envelope, groupsJson, wordsJson);
        return new PhraseAnalysisResult(PhraseAnalysisOutcome.Success, groups, null) { Words = words, Translation = translation, Endpoint = acceptedEndpoint?.AbsoluteUri };
    }
}
