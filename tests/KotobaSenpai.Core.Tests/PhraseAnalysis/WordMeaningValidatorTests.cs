using KotobaSenpai.Core.Dictionary;
using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.Ocr;
using KotobaSenpai.Core.PhraseAnalysis;
using KotobaSenpai.Core.Tokenization;

namespace KotobaSenpai.Core.Tests.PhraseAnalysis;

public sealed class WordMeaningValidatorTests
{
    [Fact]
    public void A_skipped_particle_never_consumes_a_meaning_returned_for_the_same_surface()
    {
        // 学校で元気でいる: the first で is a case particle (skipped, served locally) and the second is the copula
        // 助動詞 (requested). The model answers only for the requested chunk, so the meaning must bind to the second span.
        var spans = new[]
        {
            Span("学校", 0),
            Span("で", 1, skipped: true),
            Span("元気", 2),
            Span("で", 3),
        };
        var parsed = new[] { new ParsedWordMeaning("で", "助動詞", "copula", "asserting state") };

        var result = WordMeaningValidator.ValidateAndBuild(parsed, spans, skipLocallyExplainedWords: true);

        var word = Assert.Single(result.ValidWords);
        Assert.Equal(3, word.SpanIndex);
        Assert.Equal("copula", word.Meaning);
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public void An_echoed_skipped_entry_is_absorbed_silently_even_when_the_same_surface_was_also_requested()
    {
        // The model answers for the requested で and also echoes the skipped で. The second entry must be absorbed by the
        // skipped-occurrence budget instead of being reported as "no remaining local span".
        var spans = new[]
        {
            Span("学校", 0),
            Span("で", 1, skipped: true),
            Span("元気", 2),
            Span("で", 3),
        };
        var parsed = new[]
        {
            new ParsedWordMeaning("で", "助動詞", "copula", "asserting state"),
            new ParsedWordMeaning("で", "格助詞", "at", "location particle"),
        };

        var result = WordMeaningValidator.ValidateAndBuild(parsed, spans, skipLocallyExplainedWords: true);

        Assert.Single(result.ValidWords);
        Assert.Empty(result.Warnings);
        Assert.Equal(0, result.DroppedCount);
    }

    [Fact]
    public void A_meaning_echoed_for_a_skipped_only_surface_is_ignored_without_a_warning()
    {
        var spans = new[] { Span("友達", 0), Span("は", 1, skipped: true) };
        var parsed = new[]
        {
            new ParsedWordMeaning("は", "助詞", "as for", "topic marker"),
            new ParsedWordMeaning("友達", "名詞", "friend", "noun"),
        };

        var result = WordMeaningValidator.ValidateAndBuild(parsed, spans, skipLocallyExplainedWords: true);

        var word = Assert.Single(result.ValidWords);
        Assert.Equal("友達", word.Headword);
        Assert.Empty(result.Warnings);
        Assert.Equal(0, result.DroppedCount);
    }

    [Fact]
    public void Skipped_particles_are_still_validated_when_no_local_glossary_was_used()
    {
        var spans = new[] { Span("友達", 0), Span("は", 1, skipped: true) };
        var parsed = new[]
        {
            new ParsedWordMeaning("は", "助詞", "as for", "topic marker"),
            new ParsedWordMeaning("友達", "名詞", "friend", "noun"),
        };

        var result = WordMeaningValidator.ValidateAndBuild(parsed, spans, skipLocallyExplainedWords: false);

        Assert.Equal(2, result.ValidWords.Count);
        Assert.Equal(1, Assert.Single(result.ValidWords, word => word.Headword == "は").SpanIndex);
    }

    [Fact]
    public void An_extra_duplicate_beyond_the_remaining_occurrences_is_still_warned_about()
    {
        var spans = new[] { Span("友達", 0), Span("は", 1, skipped: true) };
        var parsed = new[]
        {
            new ParsedWordMeaning("は", "助詞", "first", "grammar"),
            new ParsedWordMeaning("は", "助詞", "second", "grammar"),
        };

        var result = WordMeaningValidator.ValidateAndBuild(parsed, spans, skipLocallyExplainedWords: true);

        Assert.Empty(result.ValidWords);
        Assert.Single(result.Warnings);
        Assert.Equal(1, result.DroppedCount);
    }

    [Fact]
    public void Blank_or_omitted_pos_falls_back_to_local_pos_and_preserves_explicit_overrides()
    {
        var spans = new[]
        {
            Span("分かって", 0, localPos: "動詞"),
            Span("青子", 1, localPos: "名詞"),
        };
        var parsed = new[]
        {
            new ParsedWordMeaning("分かって", "", "understand", "continuative verb with て", "わかって"),
            new ParsedWordMeaning("青子", "固有名詞", "Aoko", "character name", "あおこ"),
        };

        var result = WordMeaningValidator.ValidateAndBuild(parsed, spans);

        Assert.Equal(2, result.ValidWords.Count);
        Assert.Equal("動詞", result.ValidWords[0].Pos);
        Assert.Equal("固有名詞", result.ValidWords[1].Pos);
        Assert.Empty(result.Warnings);
        Assert.Equal(0, result.DroppedCount);
    }

    [Fact]
    public void Blank_pos_is_rejected_when_local_pos_is_missing_or_explicit_pos_overflows()
    {
        var spans = new[]
        {
            Span("謎", 0, localPos: ""),
            Span("本", 1, localPos: "名詞"),
        };
        var parsed = new[]
        {
            new ParsedWordMeaning("謎", "", "mystery", "noun"),
            new ParsedWordMeaning("本", new string('あ', ParsedWordMeaning.MaxPosLength + 1), "book", "noun"),
        };

        var result = WordMeaningValidator.ValidateAndBuild(parsed, spans);

        Assert.Empty(result.ValidWords);
        Assert.Equal(2, result.DroppedCount);
        Assert.Contains(result.Warnings, warning => warning.Contains("missing pos", StringComparison.Ordinal));
        Assert.Contains(result.Warnings, warning => warning.Contains("pos too long", StringComparison.Ordinal));
    }

    [Fact]
    public void Sentence_token_builder_populates_local_pos_except_for_wildcard_or_punctuation()
    {
        var tokenizer = new ScriptedTokenizer(
        [
            ("明日", "名詞"),
            ("謎", "*"),
            ("。", "補助記号"),
        ]);
        var builder = new SentenceTokenBuilder(tokenizer, new PerTokenSpanResolver());
        var line = new OcrLine(
        [
            new OcrWord("明", new ScreenRect(0, 0, 10, 20)),
            new OcrWord("日", new ScreenRect(10, 0, 10, 20)),
            new OcrWord("謎", new ScreenRect(20, 0, 10, 20)),
            new OcrWord("。", new ScreenRect(30, 0, 10, 20)),
        ]);

        var tokens = builder.Build([line], new SentenceSegment([0]));

        Assert.Equal("名詞", tokens.LocalSpans[0].LocalPos);
        Assert.Equal(string.Empty, tokens.LocalSpans[1].LocalPos);
        Assert.Equal(string.Empty, tokens.LocalSpans[2].LocalPos);
    }

    [Fact]
    public void Explicit_span_index_binds_repeated_headwords_accurately_even_out_of_order_or_partial()
    {
        var spans = new[]
        {
            Span("人", 0),
            Span("と", 1),
            Span("人", 2),
        };
        var parsed = new[]
        {
            new ParsedWordMeaning("人", "名詞", "second person", "object", "ひと", spanIndex: 2),
        };

        var result = WordMeaningValidator.ValidateAndBuild(parsed, spans);

        var word = Assert.Single(result.ValidWords);
        Assert.Equal(2, word.SpanIndex);
        Assert.Equal("second person", word.Meaning);
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public void Explicit_span_index_absorbs_echoed_skipped_particle_and_binds_requested_duplicate()
    {
        var spans = new[]
        {
            Span("学校", 0),
            Span("で", 1, skipped: true),
            Span("元気", 2),
            Span("で", 3),
        };
        var parsed = new[]
        {
            new ParsedWordMeaning("で", "格助詞", "at", "location particle", spanIndex: 1),
            new ParsedWordMeaning("で", "助動詞", "copula", "asserting state", spanIndex: 3),
        };

        var result = WordMeaningValidator.ValidateAndBuild(parsed, spans, skipLocallyExplainedWords: true);

        var word = Assert.Single(result.ValidWords);
        Assert.Equal(3, word.SpanIndex);
        Assert.Equal("copula", word.Meaning);
        Assert.Empty(result.Warnings);
        Assert.Equal(0, result.DroppedCount);
    }

    [Fact]
    public void Missing_span_index_falls_back_to_surface_fifo_order()
    {
        var spans = new[]
        {
            Span("人", 0),
            Span("と", 1),
            Span("人", 2),
        };
        var parsed = new[]
        {
            new ParsedWordMeaning("人", "名詞", "first", "subject"),
            new ParsedWordMeaning("人", "名詞", "second", "object"),
        };

        var result = WordMeaningValidator.ValidateAndBuild(parsed, spans);

        Assert.Equal([0, 2], result.ValidWords.Select(w => w.SpanIndex!.Value).ToArray());
        Assert.Equal(["first", "second"], result.ValidWords.Select(w => w.Meaning).ToArray());
    }

    [Fact]
    public void Inflected_single_verb_with_multiple_dictionary_readings_gets_derived_candidates()
    {
        var token = new Token("止めた", "止める", "止める", "とめた", "とめる", "トメタ",
            new PartsOfSpeech("動詞", "一般", "", ""), "下一段-マ行", "連用形-一般", "", 0);
        var entries = new[]
        {
            new DictionaryEntry("止める", "とめる", [], ["とめる", "やめる"]),
        };
        var span = new LookupSpan([token], "止める", entries);
        var builder = new SentenceTokenBuilder(new StaticTokenTokenizer([token]), new StaticSpanResolver([span]));
        var line = new OcrLine("止めた".Select((ch, idx) => new OcrWord(ch.ToString(), new ScreenRect(idx * 10, 0, 10, 20))).ToArray());

        var result = builder.Build([line], new SentenceSegment([0]));

        Assert.Equal(["とめた", "やめた"], Assert.Single(result.LocalSpans).CandidateReadings);
    }

    [Fact]
    public void Inflected_multi_token_idiom_with_multiple_dictionary_readings_gets_derived_candidates()
    {
        var tokens = new[]
        {
            new Token("頭", "頭", "頭", "こうべ", "こうべ", "コーベ",
                new PartsOfSpeech("名詞", "普通名詞", "一般", ""), "", "", "", 0),
            new Token("を", "を", "を", "を", "を", "オ",
                new PartsOfSpeech("助詞", "格助詞", "", ""), "", "", "", 1),
            new Token("垂れ", "垂れる", "垂れる", "たれ", "たれる", "タレ",
                new PartsOfSpeech("動詞", "一般", "", ""), "下一段-ラ行", "連用形-一般", "", 2),
            new Token("た", "た", "た", "た", "た", "タ",
                new PartsOfSpeech("助動詞", "", "", ""), "助動詞-タ", "終止形-一般", "", 4),
        };
        var entries = new[]
        {
            new DictionaryEntry("頭を垂れる", "こうべをたれる", [], ["こうべをたれる", "あたまをたれる"]),
        };
        var span = new LookupSpan(tokens, "頭を垂れる", entries);
        var builder = new SentenceTokenBuilder(new StaticTokenTokenizer(tokens), new StaticSpanResolver([span]));
        var line = new OcrLine("頭を垂れた".Select((ch, idx) => new OcrWord(ch.ToString(), new ScreenRect(idx * 10, 0, 10, 20))).ToArray());

        var result = builder.Build([line], new SentenceSegment([0]));

        Assert.Equal(["こうべをたれた", "あたまをたれた"], Assert.Single(result.LocalSpans).CandidateReadings);
    }

    [Fact]
    public void Stem_mutating_irregular_verb_does_not_emit_invalid_derived_candidates()
    {
        var tokens = new[]
        {
            new Token("来", "来る", "来る", "き", "くる", "キ",
                new PartsOfSpeech("動詞", "非自立可能", "", ""), "カ行変格", "連用形-一般", "", 0),
            new Token("た", "た", "た", "た", "た", "タ",
                new PartsOfSpeech("助動詞", "", "", ""), "助動詞-タ", "終止形-一般", "", 1),
        };
        var entries = new[]
        {
            new DictionaryEntry("来る", "くる", [], ["くる", "きたる"]),
        };
        var span = new LookupSpan(tokens, "来る", entries);
        var builder = new SentenceTokenBuilder(new StaticTokenTokenizer(tokens), new StaticSpanResolver([span]));
        var line = new OcrLine("来た".Select((ch, idx) => new OcrWord(ch.ToString(), new ScreenRect(idx * 10, 0, 10, 20))).ToArray());

        var result = builder.Build([line], new SentenceSegment([0]));

        Assert.Empty(Assert.Single(result.LocalSpans).CandidateReadings);
    }

    private sealed class StaticTokenTokenizer(IReadOnlyList<Token> tokens) : ITokenizer
    {
        public IReadOnlyList<Token> Tokenize(string? text) => tokens;
    }

    private sealed class StaticSpanResolver(IReadOnlyList<LookupSpan> spans) : ITokenSpanResolver
    {
        public IReadOnlyList<LookupSpan> Resolve(IReadOnlyList<Token> tokens) => spans;
    }

    private static LocalSpanSummary Span(string surface, int spanIndex, bool skipped = false, string localPos = "")
        => new(surface, surface, surface, [SentenceTokenId.Parse($"l0:t{spanIndex}")])
        {
            SpanIndex = spanIndex,
            SkipLlmWordMeaning = skipped,
            LocalPos = localPos,
        };

    private sealed class ScriptedTokenizer(IReadOnlyList<(string Surface, string Pos1)> entries) : ITokenizer
    {
        public IReadOnlyList<Token> Tokenize(string? text)
        {
            var tokens = new List<Token>(entries.Count);
            var offset = 0;
            foreach (var (surface, pos1) in entries)
            {
                tokens.Add(new Token(surface, surface, surface, surface, surface, surface,
                    new PartsOfSpeech(pos1, "", "", ""), "", "", "", offset));
                offset += surface.Length;
            }
            return tokens;
        }
    }

    private sealed class PerTokenSpanResolver : ITokenSpanResolver
    {
        public IReadOnlyList<LookupSpan> Resolve(IReadOnlyList<Token> tokens)
            => tokens.Select(token => new LookupSpan([token], token.Surface, [])).ToArray();
    }
}
