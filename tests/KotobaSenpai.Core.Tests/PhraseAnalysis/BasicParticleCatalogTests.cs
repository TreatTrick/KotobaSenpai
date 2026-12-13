using KotobaSenpai.Core.Dictionary;
using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.Ocr;
using KotobaSenpai.Core.PhraseAnalysis;
using KotobaSenpai.Core.Session;
using KotobaSenpai.Core.Tokenization;

namespace KotobaSenpai.Core.Tests.PhraseAnalysis;

public sealed class BasicParticleCatalogTests
{
    [Theory]
    [InlineData("は", "助詞")]
    [InlineData("が", "助詞")]
    [InlineData("を", "助詞")]
    [InlineData("の", "助詞")]
    [InlineData("に", "助詞")]
    [InlineData("で", "助詞")]
    [InlineData("へ", "助詞")]
    [InlineData("と", "助詞")]
    [InlineData("も", "助詞")]
    [InlineData("や", "助詞")]
    [InlineData("か", "助詞")]
    [InlineData("ね", "助詞")]
    [InlineData("よ", "助詞")]
    [InlineData("な", "助詞")]
    [InlineData("わ", "助詞")]
    [InlineData("さ", "助詞")]
    [InlineData("ぞ", "助詞")]
    [InlineData("ぜ", "助詞")]
    [InlineData("て", "助詞")]
    [InlineData("だ", "助動詞")]
    [InlineData("です", "助動詞")]
    [InlineData("た", "助動詞")]
    [InlineData("ます", "助動詞")]
    public void Unmerged_basic_particles_and_auxiliaries_belong_to_the_catalog(string surface, string pos1)
        => Assert.True(BasicParticleCatalog.IsBasicFunctionalWord(surface, pos1, tokenCount: 1));

    [Fact]
    public void The_catalog_holds_exactly_23_unique_canonical_entries()
    {
        Assert.Equal(23, BasicParticleCatalog.Keys.Count);
        Assert.Equal(BasicParticleCatalog.EntryCount, BasicParticleCatalog.Keys.Distinct().Count());
        Assert.Equal(19, BasicParticleCatalog.Keys.Count(key => key.Pos1 == "助詞"));
        Assert.Equal(4, BasicParticleCatalog.Keys.Count(key => key.Pos1 == "助動詞"));
        Assert.All(BasicParticleCatalog.Keys, key => Assert.True(BasicParticleCatalog.TryGetCanonicalPos1(key.Surface, out var pos1) && pos1 == key.Pos1));
    }

    [Theory]
    [InlineData("こそ", "助詞")]
    [InlineData("さえ", "助詞")]
    [InlineData("すら", "助詞")]
    [InlineData("ばかり", "助詞")]
    [InlineData("ほど", "助詞")]
    [InlineData("くらい", "助詞")]
    [InlineData("だけ", "助詞")]
    [InlineData("しか", "助詞")]
    [InlineData("のに", "助詞")]
    [InlineData("ものの", "助詞")]
    [InlineData("ながら", "助詞")]
    [InlineData("かしら", "助詞")]
    [InlineData("でも", "助詞")]
    [InlineData("について", "助詞")]
    public void Nuance_and_compound_particles_stay_outside_the_catalog(string surface, string pos1)
        => Assert.False(BasicParticleCatalog.IsBasicFunctionalWord(surface, pos1, tokenCount: 1));

    [Theory]
    [InlineData("は", "名詞")]
    [InlineData("た", "助詞")]
    [InlineData("だ", "動詞")]
    [InlineData("頭", "名詞")]
    [InlineData("", "助詞")]
    public void Part_of_speech_mismatch_keeps_the_span_with_the_provider(string surface, string pos1)
        => Assert.False(BasicParticleCatalog.IsBasicFunctionalWord(surface, pos1, tokenCount: 1));

    [Theory]
    [InlineData("は")]
    [InlineData("でも")]
    [InlineData("頭を垂れる")]
    public void Multi_token_merged_spans_are_never_part_of_the_catalog(string surface)
        => Assert.False(BasicParticleCatalog.IsBasicFunctionalWord(surface, "助詞", tokenCount: 2));

    [Theory]
    [InlineData("Simplified Chinese")]
    [InlineData("Chinese")]
    [InlineData("简体中文")]
    [InlineData("中文")]
    [InlineData("zh-CN")]
    [InlineData("English")]
    [InlineData("english")]
    [InlineData("en")]
    public void Built_in_languages_resolve_to_a_complete_glossary_without_io(string language)
    {
        Assert.True(BasicParticleCatalog.IsBuiltInLanguage(language));
        Assert.True(BasicParticleCatalog.TryGetBuiltIn(language, out var glossary));
        Assert.Equal(BasicParticleCatalog.EntryCount, glossary.Count);
        Assert.All(BasicParticleCatalog.Keys, key =>
        {
            Assert.True(glossary.TryGetValue(key, out var entry));
            Assert.False(string.IsNullOrWhiteSpace(entry.Pos));
            Assert.False(string.IsNullOrWhiteSpace(entry.Meaning));
            Assert.False(string.IsNullOrWhiteSpace(entry.Grammar));
        });
    }

    [Theory]
    [InlineData("French")]
    [InlineData("Korean")]
    [InlineData("日本語")]
    [InlineData("")]
    [InlineData(null)]
    public void Custom_or_missing_languages_have_no_built_in_glossary(string? language)
    {
        Assert.False(BasicParticleCatalog.IsBuiltInLanguage(language));
        Assert.False(BasicParticleCatalog.TryGetBuiltIn(language, out var glossary));
        Assert.Empty(glossary);
    }

    [Fact]
    public void Built_in_glossaries_are_localized_and_resolvable_by_surface()
    {
        Assert.True(BasicParticleCatalog.TryGetBuiltIn("Simplified Chinese", out var chinese));
        Assert.True(BasicParticleCatalog.TryGetBuiltIn("English", out var english));

        Assert.True(BasicParticleCatalog.TryResolve(chinese, "は", out var chineseWa));
        Assert.True(BasicParticleCatalog.TryResolve(english, "は", out var englishWa));

        Assert.Equal("助詞・係助詞", chineseWa.Pos);
        Assert.Contains("主题", chineseWa.Meaning);
        Assert.Contains("topic", englishWa.Meaning);
        Assert.NotEqual(chineseWa.Grammar, englishWa.Grammar);

        Assert.False(BasicParticleCatalog.TryResolve(english, "こそ", out _));
        Assert.False(BasicParticleCatalog.TryResolve(null, "は", out _));
    }

    [Fact]
    public void Incomplete_or_out_of_bounds_generations_are_rejected()
    {
        var complete = CompleteGlossary();
        Assert.Equal(BasicParticleCatalog.EntryCount, BasicParticleCatalog.Validate(complete)!.Count);

        var missingOne = complete
            .Where(pair => pair.Key.Surface != "ます")
            .ToDictionary(pair => pair.Key, pair => pair.Value);
        Assert.Null(BasicParticleCatalog.Validate(missingOne));

        var blankMeaning = complete
            .ToDictionary(pair => pair.Key, pair => pair.Value with { Meaning = "  " });
        Assert.Null(BasicParticleCatalog.Validate(blankMeaning));

        var oversizedGrammar = complete
            .ToDictionary(pair => pair.Key, pair => pair.Value with
            {
                Grammar = new string('a', ParsedWordMeaning.MaxGrammarLength + 1),
            });
        Assert.Null(BasicParticleCatalog.Validate(oversizedGrammar));

        Assert.Null(BasicParticleCatalog.Validate(null));
    }

    [Fact]
    public void Skipped_span_flag_defaults_to_false_for_directly_built_spans()
        => Assert.False(new LocalSpanSummary("は", "ハ", "は", [SentenceTokenId.Parse("l0:t0")]).SkipLlmWordMeaning);

    internal static IReadOnlyDictionary<(string Surface, string Pos1), BasicParticleEntry> CompleteGlossary(
        string meaning = "meaning", string grammar = "grammar", string pos = "pos")
        => BasicParticleCatalog.Keys.ToDictionary(
            key => key,
            key => new BasicParticleEntry(key.Surface, key.Pos1, pos, meaning, grammar));
}

public sealed class SentenceTokenBuilderParticleTests
{
    [Fact]
    public void Basic_particles_and_auxiliaries_are_marked_while_content_words_and_merges_are_not()
    {
        var tokens = Builder().Build([Line("私は友達とでも会った")], new SentenceSegment([0]));

        Assert.True(SpanOf(tokens, "は").SkipLlmWordMeaning);
        Assert.True(SpanOf(tokens, "と").SkipLlmWordMeaning);
        Assert.True(SpanOf(tokens, "た").SkipLlmWordMeaning);
        // A nuance/compound particle and a verb stem must keep a provider explanation.
        Assert.False(SpanOf(tokens, "でも").SkipLlmWordMeaning);
        Assert.False(SpanOf(tokens, "友達").SkipLlmWordMeaning);
        Assert.False(SpanOf(tokens, "会っ").SkipLlmWordMeaning);
    }

    [Fact]
    public void Multi_token_merged_span_is_never_marked_even_when_it_ends_with_a_basic_particle()
    {
        var tokens = Builder(mergeFirstTwoTokens: true).Build([Line("顔を見る")], new SentenceSegment([0]));

        var merged = tokens.LocalSpans[0];
        Assert.Equal("顔を", merged.Surface);
        Assert.False(merged.SkipLlmWordMeaning);
    }

    private static LocalSpanSummary SpanOf(SentenceTokenBuilder.SegmentTokens tokens, string surface)
        => tokens.LocalSpans.First(span => span.Surface == surface);

    private static SentenceTokenBuilder Builder(bool mergeFirstTwoTokens = false)
        => new(
            new ScriptedTokenizer(
            [
                ("私", "代名詞"), ("は", "助詞"), ("友達", "名詞"), ("と", "助詞"), ("でも", "助詞"),
                ("会っ", "動詞"), ("た", "助動詞"), ("顔", "名詞"), ("を", "助詞"), ("見る", "動詞"),
            ]),
            new PerTokenSpanResolver(mergeFirstTwoTokens));

    internal static OcrLine Line(string text)
        => new(text.Select((character, index) => new OcrWord(character.ToString(), new ScreenRect(index * 10, 0, 10, 20))).ToArray());

    internal sealed class ScriptedTokenizer(IReadOnlyList<(string Surface, string Pos1)> script) : ITokenizer
    {
        public IReadOnlyList<Token> Tokenize(string? text)
        {
            var result = new List<Token>();
            var remaining = text ?? string.Empty;
            var offset = 0;
            while (remaining.Length > 0)
            {
                (string Surface, string Pos1)? match = null;
                foreach (var item in script)
                {
                    if (!remaining.StartsWith(item.Surface, StringComparison.Ordinal))
                        continue;
                    match = item;
                    break;
                }
                if (match is not { } token)
                    throw new InvalidOperationException($"No scripted token matches '{remaining}'.");
                result.Add(new Token(token.Surface, token.Surface, token.Surface, token.Surface, token.Surface,
                    token.Surface, new PartsOfSpeech(token.Pos1, "", "", ""), "", "", "", offset));
                offset += token.Surface.Length;
                remaining = remaining[token.Surface.Length..];
            }
            return result;
        }
    }

    /// <summary>Mirrors TokenBoundarySpanResolver's fallback: one span per token, or one merged span for the first two.</summary>
    internal sealed class PerTokenSpanResolver(bool mergeFirstTwoTokens) : ITokenSpanResolver
    {
        public IReadOnlyList<LookupSpan> Resolve(IReadOnlyList<Token> tokens)
        {
            var spans = new List<LookupSpan>();
            for (var index = 0; index < tokens.Count; index++)
            {
                if (mergeFirstTwoTokens && index == 0 && tokens.Count > 1)
                {
                    spans.Add(new LookupSpan([tokens[0], tokens[1]], tokens[0].Lemma, []));
                    index++;
                    continue;
                }
                spans.Add(new LookupSpan([tokens[index]], tokens[index].Lemma, []));
            }
            return spans;
        }
    }
}

public sealed class PhraseRunAssemblerGlossaryTests
{
    [Fact]
    public void Skipped_particles_receive_the_request_glossary_meanings_in_successful_segments()
    {
        var run = Build("Simplified Chinese", PhraseAnalysisOutcome.Success);

        var tomo = Assert.Single(run.Words, word => word.Headword == "友達");
        Assert.Equal("friend", tomo.Meaning);
        var particle = Assert.Single(run.Words, word => word.Headword == "は");
        Assert.Contains("主题", particle.Meaning);
        Assert.Equal("s0", particle.SegmentId);
        Assert.Equal(1, particle.SpanIndex);
        Assert.Equal("ハ", particle.Reading);
    }

    [Fact]
    public void A_custom_language_glossary_snapshot_is_used_verbatim()
    {
        var french = BasicParticleCatalog.Keys.ToDictionary(
            key => key,
            key => new BasicParticleEntry(key.Surface, key.Pos1, "pos", "marqueur de thème", "particule"));
        var run = Build("French", PhraseAnalysisOutcome.Success, glossary: french as IReadOnlyDictionary<(string Surface, string Pos1), BasicParticleEntry>);

        var particle = Assert.Single(run.Words, word => word.Headword == "は");
        Assert.Equal("marqueur de thème", particle.Meaning);
    }

    [Fact]
    public void A_language_without_a_glossary_snapshot_never_synthesizes_built_in_meanings()
    {
        var run = Build("French", PhraseAnalysisOutcome.Success, glossary: null);
        Assert.DoesNotContain(run.Words, word => word.Headword == "は");
    }

    [Fact]
    public void Failed_segments_get_no_local_glossary_meanings()
    {
        var run = Build("Simplified Chinese", PhraseAnalysisOutcome.Timeout);
        Assert.Empty(run.Words);
        Assert.False(run.SuccessfulSegmentIds.Contains("s0"));
        Assert.NotNull(run.Warning);
    }

    [Fact]
    public void An_echoed_particle_entry_is_tolerated_without_a_warning_or_a_duplicate()
    {
        var run = Build("Simplified Chinese", PhraseAnalysisOutcome.Success, echoSkippedParticle: true);

        Assert.Null(run.Warning);
        var particle = Assert.Single(run.Words, word => word.Headword == "は");
        // The local glossary wins so learners always see the concise local wording.
        Assert.Contains("主题", particle.Meaning);
        Assert.Single(run.Sentences);
    }

    private static PhraseAnalysisRun Build(string language, PhraseAnalysisOutcome outcome, bool echoSkippedParticle = false,
        IReadOnlyDictionary<(string Surface, string Pos1), BasicParticleEntry>? glossary = null)
    {
        var epoch = new SessionEpoch();
        var assembler = new PhraseRunAssembler(epoch);
        var tokens = new[]
        {
            Reference(0, "友達", "名詞"),
            Reference(1, "は", "助詞"),
        };
        var spans = new[]
        {
            new LocalSpanSummary("友達", "トモダチ", "友達", [tokens[0].Id]) { SpanIndex = 0 },
            new LocalSpanSummary("は", "ハ", "は", [tokens[1].Id]) { SpanIndex = 1, SkipLlmWordMeaning = true },
        };
        var request = new PhraseAnalysisRequest(Guid.NewGuid(), "s0", "友達は", tokens, spans, language,
            includeSentenceTranslation: false)
        {
            BasicGlossary = glossary
                ?? (BasicParticleCatalog.TryGetBuiltIn(language, out var builtIn) ? builtIn : null),
        };
        var echo = echoSkippedParticle
            ? new[] { new ParsedWordMeaning("は", "助詞", "As for", "Topic marker.") }
            : [];
        var result = new PhraseAnalysisResult(outcome, [])
        {
            Words = [new ParsedWordMeaning("友達", "名詞", "friend", "noun"), .. echo],
        };
        return assembler.BuildRun([request], [result], epoch.Capture().Value);
    }

    private static SentenceTokenReference Reference(int index, string surface, string pos1)
        => new(index, 0, index, index * surface.Length, Token(surface, pos1), [new ScreenRect(index * 10, 0, 10, 20)]);

    private static Token Token(string surface, string pos1)
        => new(surface, surface, surface, surface, surface, surface,
            new PartsOfSpeech(pos1, "", "", ""), "", "", "", 0);
}
