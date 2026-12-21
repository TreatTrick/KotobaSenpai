using KotobaSenpai.Core.Llm;
using KotobaSenpai.Core.Logging;
using KotobaSenpai.Core.PhraseAnalysis;
using KotobaSenpai.Core.Settings;
using KotobaSenpai.Core.Tokenization;
using System.Net.Http;
using System.Text.Json;

namespace KotobaSenpai.Platform.Windows.Llm;

/// <summary>
/// Tries existing protocol/address candidates through the shared <see cref="LlmRequestDispatcher"/> and validates responses
/// with the production prompt builder, response parser, and semantic validators.
/// </summary>
public sealed class LlmConnectionDetector : ILlmConnectionDetector
{
    private readonly LlmRequestDispatcher _dispatcher;
    private readonly LlmProtocolRegistry _registry;
    private readonly SentenceTranslationPreferences? _sentenceTranslation;
    private readonly PhrasePromptBuilder _promptBuilder;
    private readonly PhraseResponseParser _parser;

    public LlmConnectionDetector(
        HttpClient httpClient,
        LlmProtocolRegistry registry,
        SentenceTranslationPreferences? sentenceTranslation = null,
        PhrasePromptBuilder? promptBuilder = null,
        PhraseResponseParser? parser = null,
        ILogger? logger = null)
        : this(
            new LlmRequestDispatcher(httpClient ?? throw new ArgumentNullException(nameof(httpClient)),
                registry ?? throw new ArgumentNullException(nameof(registry)), logger),
            registry,
            sentenceTranslation,
            promptBuilder,
            parser)
    {
    }

    public LlmConnectionDetector(
        LlmRequestDispatcher dispatcher,
        LlmProtocolRegistry registry,
        SentenceTranslationPreferences? sentenceTranslation = null,
        PhrasePromptBuilder? promptBuilder = null,
        PhraseResponseParser? parser = null)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _sentenceTranslation = sentenceTranslation;
        _promptBuilder = promptBuilder ?? new PhrasePromptBuilder();
        _parser = parser ?? new PhraseResponseParser();
    }

    public async Task<LlmDetectionResult> CheckAsync(LlmConfiguration configuration, CancellationToken cancellationToken = default)
    {
        var request = CreateSample(_sentenceTranslation?.Enabled ?? true);
        var result = await ExecuteProbeAsync(request, configuration, bypassRouteCache: false, cancellationToken).ConfigureAwait(false);
        return Validate(request, configuration, result);
    }

    public async Task<LlmDetectionResult> DetectAsync(LlmConfiguration candidate, CancellationToken cancellationToken = default)
    {
        var request = CreateSample(_sentenceTranslation?.Enabled ?? true);
        var last = new LlmDetectionResult(null, AgentResultCode.UnsupportedProtocol);
        foreach (var protocolId in AgentApiContract.ProtocolOrder)
        {
            var protocol = _registry.Resolve(protocolId);
            var endpoint = protocol.NormalizeEndpointForProtocol(new Uri(candidate.Endpoint), candidate.Model);
            foreach (var address in protocol.GetAnalysisCandidates(endpoint, candidate.Model))
            {
                if (cancellationToken.IsCancellationRequested)
                    return new(null, AgentResultCode.Cancelled);
                var configuration = candidate with { Protocol = protocolId, Endpoint = address.AbsoluteUri };
                var result = await ExecuteProbeAsync(request, configuration, bypassRouteCache: true, cancellationToken).ConfigureAwait(false);
                last = Validate(request, configuration, result);
                if (last.Succeeded || last.Code is AgentResultCode.Cancelled or AgentResultCode.Timeout or AgentResultCode.TransportError or AgentResultCode.RateLimited or AgentResultCode.ProviderUnavailable or AgentResultCode.RedirectRejected)
                    return last;
            }
        }
        return last;
    }

    private async Task<PhraseAnalysisResult> ExecuteProbeAsync(
        PhraseAnalysisRequest request,
        LlmConfiguration configuration,
        bool bypassRouteCache,
        CancellationToken cancellationToken)
    {
        string? promptError = null;
        var dispatch = await _dispatcher.SendAsync(
            configuration,
            fixedProtocol: null,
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
            onRejected: null,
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

        try
        {
            var payload = dispatch.Protocol!.ExtractPayload(dispatch.Envelope!, request.IncludeSentenceTranslation);
            var groups = _parser.ParseGroups(payload.Groups);
            var words = _parser.ParseWords(payload.Words);
            if (!bypassRouteCache)
                _dispatcher.RememberAcceptedRoute(configuration, dispatch.Endpoint, dispatch.Tuning);
            return new PhraseAnalysisResult(PhraseAnalysisOutcome.Success, groups, null)
            {
                Words = words,
                Translation = payload.Translation,
                Endpoint = dispatch.Endpoint?.AbsoluteUri,
            };
        }
        catch (Exception ex) when (ex is PhraseResponseException or JsonException or KeyNotFoundException or InvalidOperationException or ArgumentNullException)
        {
            return new PhraseAnalysisResult(PhraseAnalysisOutcome.MalformedJson, [], ex.Message);
        }
    }

    private static LlmDetectionResult Validate(PhraseAnalysisRequest request, LlmConfiguration configuration, PhraseAnalysisResult result)
    {
        if (result.Succeeded)
        {
            var words = WordMeaningValidator.ValidateAndBuild(result.Words, request.LocalSpans);
            var groups = PhraseGroupValidator.ValidateAndBuild(result.Groups, request.Tokens.ToDictionary(token => token.Id));
            return words.ValidWords.Count > 0 || groups.ValidGroups.Count > 0 ? new(configuration)
                : new(null, AgentResultCode.InvalidAnalysis, "The response contained no valid word meanings or phrase groups.");
        }
        var code = result.Outcome switch
        {
            PhraseAnalysisOutcome.Cancelled => AgentResultCode.Cancelled,
            PhraseAnalysisOutcome.Timeout => AgentResultCode.Timeout,
            PhraseAnalysisOutcome.TransportError => AgentResultCode.TransportError,
            PhraseAnalysisOutcome.MalformedJson or PhraseAnalysisOutcome.InvalidResponse => AgentResultCode.InvalidAnalysis,
            _ => result.ProviderStatusCode switch
            {
                401 or 403 => AgentResultCode.AuthenticationFailed,
                429 => AgentResultCode.RateLimited,
                >= 500 => AgentResultCode.ProviderUnavailable,
                >= 300 and < 400 => AgentResultCode.RedirectRejected,
                _ => AgentResultCode.IncompatibleProtocol,
            },
        };
        return new(null, code, $"{configuration.Protocol}: {configuration.Endpoint}. {result.Warning ?? result.Outcome.ToString()}");
    }

    public static PhraseAnalysisRequest CreateSample(bool includeSentenceTranslation = true)
    {
        var token = new Token("日本語", "日本語", "日本語", "にほんご", "にほんご", "ニホンゴ",
            new PartsOfSpeech("名詞", "普通名詞", "一般", ""), "", "", "", 0);
        var reference = new SentenceTokenReference(0, 0, 0, 0, token, []);
        return new(Guid.NewGuid(), "connection-test", "日本語", [reference],
            [new LocalSpanSummary(token.Surface, token.Reading, token.Lemma, [reference.Id])
            {
                LocalPos = token.PartsOfSpeech.Pos1,
            }], includeSentenceTranslation: includeSentenceTranslation);
    }
}
