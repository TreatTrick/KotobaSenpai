using KotobaSenpai.Core.Llm;
using KotobaSenpai.Core.Logging;
using KotobaSenpai.Core.PhraseAnalysis;
using KotobaSenpai.Core.Settings;
using System.Net.Http;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace KotobaSenpai.Platform.Windows.Llm;

/// <summary>
/// Implementation of <see cref="IParticleGlossaryGenerator"/> over the configured provider: one compact structured request
/// that asks for the 23 canonical basic particles/auxiliaries in the target explanation language. Shares the stateful
/// <see cref="LlmRequestDispatcher"/> with phrase analysis so learned working endpoints and HTTP-400 downgrades are reused.
/// Every failure returns <c>null</c> instead of throwing into the recognition flow.
/// </summary>
public sealed class LlmParticleGlossaryGenerator : IParticleGlossaryGenerator
{
    private static readonly JsonSerializerOptions LanguageJsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private const string SystemInstruction = """
        You write concise learner-facing glossaries for Japanese grammatical function words.
        Return exactly one JSON object with the top-level arrays `groups` and `words`.
        `groups` must be an empty array.
        `words` must contain exactly one entry per surface listed by the user, in the same order, and no other entries.
        Each entry must contain only `headword`, `pos`, `meaning`, `grammar`, and `reading` in that order.
        Copy `headword` exactly from the listed surface and set `reading` to the empty string.
        Write `pos` in the same concise Japanese part-of-speech notation the app already uses for content words, derived
        from the given unidic-pos1 (for example 助詞・格助詞 or 助動詞); do not translate `pos`.
        Write `meaning` and `grammar` exclusively in the target explanation language.
        Never produce bilingual text and never fall back to English or Chinese for `meaning` or `grammar`.
        Keep every `meaning` to one short contextual sense and every `grammar` to one short function note.
        """;

    private readonly ISettingsService _settings;
    private readonly LlmRequestDispatcher _dispatcher;
    private readonly PhraseResponseParser _parser;
    private readonly ILogger? _logger;

    public LlmParticleGlossaryGenerator(
        ISettingsService settings,
        HttpClient httpClient,
        LlmProtocolRegistry? protocolRegistry = null,
        PhraseResponseParser? parser = null,
        ILogger? logger = null)
        : this(
            settings,
            new LlmRequestDispatcher(httpClient ?? throw new ArgumentNullException(nameof(httpClient)),
                protocolRegistry ?? new LlmProtocolRegistry(), logger),
            parser,
            logger)
    {
    }

    public LlmParticleGlossaryGenerator(
        ISettingsService settings,
        LlmRequestDispatcher dispatcher,
        PhraseResponseParser? parser = null,
        ILogger? logger = null)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _parser = parser ?? new PhraseResponseParser();
        _logger = logger;
    }

    public async Task<IReadOnlyDictionary<(string Surface, string Pos1), BasicParticleEntry>?> GenerateAsync(
        string explanationLanguage,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(explanationLanguage))
            return null;

        var configuration = LlmConfiguration.Read(_settings);
        var (systemPrompt, userContent) = BuildPrompts(explanationLanguage.Trim());
        var dispatch = await _dispatcher.SendAsync(
            configuration,
            fixedProtocol: null,
            _ => new LlmRequestOptions(systemPrompt, userContent, configuration.Model)
            {
                IncludeSentenceTranslation = false,
            },
            bypassRouteCache: false,
            onRejected: null,
            cancellationToken).ConfigureAwait(false);
        if (dispatch.Status != LlmRequestDispatcher.Status.Accepted
            || dispatch.Envelope is not { } envelope
            || dispatch.Protocol is not { } protocol)
            return null;

        try
        {
            var payload = protocol.ExtractPayload(envelope, includeSentenceTranslation: false);
            var mapped = MapToCatalog(_parser.ParseWords(payload.Words));
            if (mapped is not null)
                _dispatcher.RememberAcceptedRoute(configuration, dispatch.Endpoint, dispatch.Tuning);
            return mapped;
        }
        catch (Exception ex) when (ex is PhraseResponseException or JsonException or KeyNotFoundException
            or InvalidOperationException or ArgumentNullException)
        {
            _logger?.LogWarning("Particle glossary response was unusable: {0}", ex.Message);
            return null;
        }
    }

    /// <summary>
    /// Keeps only entries whose headword is a canonical catalog surface, keyed by the catalog's own UniDic part of speech so
    /// a model that echoes a different POS cannot poison the cache. Completeness is validated by the coordinator.
    /// </summary>
    private static IReadOnlyDictionary<(string Surface, string Pos1), BasicParticleEntry>? MapToCatalog(
        IReadOnlyList<ParsedWordMeaning> words)
    {
        var entries = new Dictionary<(string Surface, string Pos1), BasicParticleEntry>(
            BasicParticleCatalog.EntryCount);
        foreach (var word in words)
        {
            if (!BasicParticleCatalog.TryGetCanonicalPos1(word.Headword, out var pos1))
                continue;
            entries[(word.Headword, pos1)] =
                new BasicParticleEntry(word.Headword, pos1, word.Pos, word.Meaning, word.Grammar);
        }
        return entries.Count > 0 ? entries : null;
    }

    private static (string SystemPrompt, string UserContent) BuildPrompts(string explanationLanguage)
    {
        var systemPrompt = string.Join('\n',
            SystemInstruction,
            "Target explanation language: "
                + JsonSerializer.Serialize(explanationLanguage, LanguageJsonOptions));

        var userContent = new StringBuilder(
            "Explain each of these Japanese function words in the target explanation language.\n");
        userContent.Append("surface|unidic-pos1\n");
        foreach (var key in BasicParticleCatalog.Keys)
            userContent.Append(key.Surface).Append('|').Append(key.Pos1).Append('\n');
        userContent.Append("Return exactly ").Append(BasicParticleCatalog.EntryCount)
            .Append(" `words` entries in this order.\n");
        return (systemPrompt, userContent.ToString());
    }
}
