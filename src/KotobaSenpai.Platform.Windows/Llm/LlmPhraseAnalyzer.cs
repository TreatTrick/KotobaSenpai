using KotobaSenpai.Core.Diagnostics;
using KotobaSenpai.Core.Llm;
using KotobaSenpai.Core.Logging;
using KotobaSenpai.Core.PhraseAnalysis;
using KotobaSenpai.Core.Settings;
using System.Net.Http;
using System.Text.Json;

namespace KotobaSenpai.Platform.Windows.Llm;

/// <summary>
/// Protocol-agnostic adapter for <see cref="ILlmPhraseAnalyzer"/>. BYOK settings are read via <see cref="ISettingsService"/>;
/// transport, route memory, authentication, and compatibility downgrades are owned by <see cref="LlmRequestDispatcher"/>;
/// semantic content is built by <see cref="PhrasePromptBuilder"/>. Cancellation/timeout/transport/refusal/malformed JSON
/// are mapped to retryable diagnostics rather than thrown through the recognition flow.
/// </summary>
public sealed class LlmPhraseAnalyzer : ILlmPhraseAnalyzer
{
    private readonly ISettingsService _settings;
    private readonly ILlmProtocol? _fixedProtocol;
    private readonly PhrasePromptBuilder _promptBuilder;
    private readonly PhraseResponseParser _parser;
    private readonly IDiagnosticReporter? _diagnostics;
    private readonly ILogger? _logger;
    private readonly LlmRequestDispatcher _dispatcher;

    public LlmPhraseAnalyzer(
        ISettingsService settings,
        HttpClient httpClient,
        ILlmProtocol? protocol = null,
        PhrasePromptBuilder? promptBuilder = null,
        PhraseResponseParser? parser = null,
        IDiagnosticReporter? diagnostics = null,
        ILogger? logger = null,
        LlmProtocolRegistry? protocolRegistry = null)
        : this(
            settings,
            new LlmRequestDispatcher(httpClient ?? throw new ArgumentNullException(nameof(httpClient)),
                protocolRegistry ?? new LlmProtocolRegistry(), logger),
            protocol,
            promptBuilder,
            parser,
            diagnostics,
            logger)
    {
    }

    public LlmPhraseAnalyzer(
        ISettingsService settings,
        LlmRequestDispatcher dispatcher,
        ILlmProtocol? protocol = null,
        PhrasePromptBuilder? promptBuilder = null,
        PhraseResponseParser? parser = null,
        IDiagnosticReporter? diagnostics = null,
        ILogger? logger = null)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _fixedProtocol = protocol;
        _promptBuilder = promptBuilder ?? new PhrasePromptBuilder();
        _parser = parser ?? new PhraseResponseParser();
        _diagnostics = diagnostics;
        _logger = logger;
    }

    public Task<PhraseAnalysisResult> AnalyzeAsync(
        PhraseAnalysisRequest request,
        CancellationToken cancellationToken = default)
        => AnalyzeAsync(request, LlmConfiguration.Read(_settings), cancellationToken);

    public Task<PhraseAnalysisResult> AnalyzeAsync(
        PhraseAnalysisRequest request,
        LlmConfiguration configuration,
        CancellationToken cancellationToken = default)
        => AnalyzeCoreAsync(request, configuration, bypassRouteCache: false, cancellationToken);

    internal Task<PhraseAnalysisResult> ProbeSingleEndpointAsync(
        PhraseAnalysisRequest request,
        LlmConfiguration configuration,
        CancellationToken cancellationToken = default)
        => AnalyzeCoreAsync(request, configuration, bypassRouteCache: true, cancellationToken);

    private async Task<PhraseAnalysisResult> AnalyzeCoreAsync(
        PhraseAnalysisRequest request,
        LlmConfiguration configuration,
        bool bypassRouteCache,
        CancellationToken cancellationToken)
    {
        string? promptError = null;
        var dispatch = await _dispatcher.SendAsync(
            configuration,
            _fixedProtocol,
            profile =>
            {
                try
                {
                    var (systemPrompt, userContent) = _promptBuilder.Build(request, profile);
                    return new LlmRequestOptions(systemPrompt, userContent, configuration.Model)
                    {
                        IncludeSentenceTranslation = request.IncludeSentenceTranslation,
                    };
                }
                catch (RequestTooLargeException ex)
                {
                    promptError = ex.Message;
                    return null;
                }
            },
            bypassRouteCache,
            (_, requestBody, responseBody, _, _) =>
            {
                _diagnostics?.RecordLlmExchange(request.RecognitionId, request.SegmentId, requestBody, responseBody,
                    "[]", "[]");
            },
            cancellationToken).ConfigureAwait(false);

        if (promptError is not null)
            return new PhraseAnalysisResult(PhraseAnalysisOutcome.InvalidResponse, [], promptError);

        if (dispatch.Status != LlmRequestDispatcher.Status.Accepted)
        {
            return dispatch.Status switch
            {
                LlmRequestDispatcher.Status.InvalidConfiguration => new PhraseAnalysisResult(PhraseAnalysisOutcome.NoKey, [], null),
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

        var protocol = dispatch.Protocol!;
        var envelope = dispatch.Envelope!;
        var body = dispatch.RequestBody ?? string.Empty;
        var acceptedEndpoint = dispatch.Endpoint;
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
            // Protocol envelope or group structure mismatch (missing field / null text / non-JSON) -> retryable warning, not thrown through the recognition flow.
            _diagnostics?.RecordLlmExchange(request.RecognitionId, request.SegmentId, body, envelope, groupsJson, wordsJson);
            return new PhraseAnalysisResult(PhraseAnalysisOutcome.MalformedJson, [], ex.Message);
        }

        if (!bypassRouteCache)
            _dispatcher.RememberAcceptedRoute(configuration, acceptedEndpoint, dispatch.Tuning);

        // Capture the raw request/response and extracted arrays with one shared exchange stamp for offline inspection.
        _diagnostics?.RecordLlmExchange(request.RecognitionId, request.SegmentId, body, envelope, groupsJson, wordsJson);
        return new PhraseAnalysisResult(PhraseAnalysisOutcome.Success, groups, null)
        {
            Words = words,
            Translation = translation,
            Endpoint = acceptedEndpoint?.AbsoluteUri,
        };
    }
}
