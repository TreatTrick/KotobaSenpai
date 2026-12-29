using KotobaSenpai.Core.Diagnostics;
using KotobaSenpai.Core.Llm;
using KotobaSenpai.Core.Logging;
using KotobaSenpai.Core.PhraseAnalysis;
using System.Text.Json;

namespace KotobaSenpai.Platform.Windows.Llm;

/// <summary>
/// Shared execution pipeline for structured phrase-analysis requests used by both <see cref="LlmPhraseAnalyzer"/> and
/// <see cref="LlmConnectionDetector"/>: builds prompts, dispatches via <see cref="LlmRequestDispatcher"/>, extracts and
/// parses structured JSON, records optional diagnostics, and updates route memory when not probing.
/// </summary>
internal sealed class LlmPhraseAnalysisExecutor(
    LlmRequestDispatcher dispatcher,
    PhrasePromptBuilder? promptBuilder = null,
    PhraseResponseParser? parser = null,
    IDiagnosticReporter? diagnostics = null,
    ILogger? logger = null)
{
    private const int MaxMalformedJsonRetries = 1;

    private readonly LlmRequestDispatcher _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
    private readonly PhrasePromptBuilder _promptBuilder = promptBuilder ?? new PhrasePromptBuilder();
    private readonly PhraseResponseParser _parser = parser ?? new PhraseResponseParser();

    public async Task<PhraseAnalysisResult> ExecuteAsync(
        PhraseAnalysisRequest request,
        LlmConfiguration configuration,
        ILlmProtocol? fixedProtocol,
        bool bypassRouteCache,
        CancellationToken cancellationToken,
        bool allowBadRequestDowngrade = true)
    {
        var dispatchConfiguration = configuration;
        for (var parseAttempt = 0; ; parseAttempt++)
        {
            string? promptError = null;
            var dispatch = await _dispatcher.SendAsync(
                dispatchConfiguration,
                fixedProtocol,
                profile =>
                {
                    try
                    {
                        var (systemPrompt, userContent) = _promptBuilder.Build(request, profile);
                        return new LlmRequestOptions(systemPrompt, userContent, dispatchConfiguration.Model)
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
                diagnostics is null
                    ? null
                    : (_, requestBody, responseBody, _, _) =>
                        diagnostics.RecordLlmExchange(request.RecognitionId, request.SegmentId, requestBody, responseBody,
                            "[]", "[]"),
                cancellationToken,
                allowBadRequestDowngrade).ConfigureAwait(false);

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
            logger?.LogInformation("LLM {0} ({1}) returned {2} from {3} in {4} ms",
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
                    logger?.LogWarning("LLM {0} ({1}) recovered assistant JSON: {2}",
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
                diagnostics?.RecordLlmExchange(request.RecognitionId, request.SegmentId, body, envelope, groupsJson, wordsJson);
                if (!bypassRouteCache && parseAttempt < MaxMalformedJsonRetries)
                {
                    logger?.LogWarning("LLM {0} ({1}) returned malformed JSON; retrying once.",
                        request.SegmentId, protocol.PromptProfile);
                    dispatchConfiguration = acceptedEndpoint is not null
                        ? configuration with { Endpoint = acceptedEndpoint.AbsoluteUri }
                        : configuration;
                    continue;
                }
                return new PhraseAnalysisResult(PhraseAnalysisOutcome.MalformedJson, [], ex.Message);
            }

            if (!bypassRouteCache)
                _dispatcher.RememberAcceptedRoute(configuration, acceptedEndpoint, dispatch.Tuning);

            // Capture the raw request/response and extracted arrays with one shared exchange stamp for offline inspection.
            diagnostics?.RecordLlmExchange(request.RecognitionId, request.SegmentId, body, envelope, groupsJson, wordsJson);
            return new PhraseAnalysisResult(PhraseAnalysisOutcome.Success, groups, null)
            {
                Words = words,
                Translation = translation,
                Endpoint = acceptedEndpoint?.AbsoluteUri,
            };
        }
    }
}
