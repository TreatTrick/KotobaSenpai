using KotobaSenpai.Core.Dictionary;
using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.Japanese;
using KotobaSenpai.Core.Tokenization;
using KotobaSenpai.Core.WordGrouping;

namespace KotobaSenpai.Core.Tests.WordGrouping;

public sealed class CorrectedWordPitchTests
{
    [Theory]
    [InlineData("頭", "アタマ", "垂れる", "タレル", "こうべをたれる", "こうべ")]
    [InlineData("踵", "カカト", "返す", "カエス", "きびすをかえす", "きびす")]
    [InlineData("頭", "アタマ", "振る", "フル", "かぶりをふる", "かぶり")]
    public void Keeps_dictionary_word_pitch_separate_from_the_phrase_pitch(string noun, string nounReading,
        string verb, string verbReading, string correctedReading, string correctedNounReading)
    {
        var word = CreateWord([CreateToken(noun, nounReading, 0), CreateToken("を", "ヲ", 1),
            CreateToken(verb, verbReading, 2)], correctedReading);
        var lookup = new RecordingLookup([0]);

        var pitch = Assert.IsType<WordPitchReference>(CorrectedWordPitch.Find(word, lookup));

        Assert.True(word.HasOverriddenReading);
        Assert.Empty(word.PitchAccents);
        Assert.Equal(correctedReading, word.Reading);
        Assert.Equal((noun, correctedNounReading), Assert.Single(lookup.Calls));
        Assert.Equal(noun, pitch.Surface);
        Assert.Equal(correctedNounReading, pitch.Reading);
        Assert.Equal([0], pitch.Positions);
    }

    [Fact]
    public void Does_not_look_up_pitch_for_an_ambiguous_alignment()
    {
        var word = CreateWord([CreateToken("阿", "ア", 0), CreateToken("亜", "ア", 1)], "あああ");
        var lookup = new RecordingLookup([0]);

        Assert.Null(CorrectedWordPitch.Find(word, lookup));
        Assert.Empty(lookup.Calls);
    }

    [Fact]
    public void Leaves_pitch_unknown_when_the_corrected_reading_has_no_dictionary_pitch()
    {
        var word = CreateWord([CreateToken("頭", "アタマ", 0)], "こうべ");
        var lookup = new RecordingLookup([]);

        var resolved = ResolveCorrected(word, lookup);
        Assert.Null(resolved.WordPitch);
        Assert.Empty(resolved.CorrectedPitchAccents);
        Assert.Equal(("頭", "こうべ"), Assert.Single(lookup.Calls));
    }

    [Fact]
    public void Builds_per_clause_corrected_pitch_segments_including_unchanged_morphological_inflections()
    {
        var word = CreateWord(
        [
            new Token("頭", "頭", "頭", "アタマ", "アタマ", "アタマ", new("名詞", "普通名詞", "", ""), "", "", "2", 0),
            new Token("を", "を", "を", "ヲ", "ヲ", "オ", new("助詞", "格助詞", "", ""), "", "", "*", 1),
            new Token("垂れ", "垂れる", "垂れる", "タレ", "タレル", "タレ", new("動詞", "一般", "", ""), "下一段-ラ行", "連用形-一般", "2", 2, "C1", "M4@1"),
            new Token("た", "た", "た", "タ", "タ", "タ", new("助動詞", "", "", ""), "助動詞-タ", "終止形-一般", "*", 4, "動詞%F1", "*"),
        ], "こうべをたれた");

        var resolved = ResolveCorrected(word, new RecordingLookup([0, 3]));

        Assert.NotNull(resolved.WordPitch);
        Assert.Empty(resolved.PitchAccents);
        Assert.Collection(resolved.CorrectedPitchAccents,
            noun =>
            {
                Assert.Equal("頭", noun.Surface);
                Assert.Equal("こうべ", noun.Reading);
                Assert.Equal(0, noun.SurfaceOffset);
                Assert.Equal(0, noun.AccentPosition);
            },
            particle =>
            {
                Assert.Equal("を", particle.Surface);
                Assert.Equal(1, particle.SurfaceOffset);
                Assert.Null(particle.AccentPosition);
            },
            verb =>
            {
                Assert.Equal("垂れた", verb.Surface);
                Assert.Equal("たれた", verb.Reading);
                Assert.Equal(2, verb.SurfaceOffset);
                Assert.Equal(1, verb.AccentPosition);
            });
    }

    [Fact]
    public void Restores_source_pitch_accents_when_overridden_reading_reverts_to_source_reading()
    {
        var tokens = new[]
        {
            new Token("いい", "良い", "いい", "イイ", "イイ", "イー", new("形容詞", "非自立可能", "", ""), "", "", "1", 0),
            new Token("天気", "天気", "天気", "テンキ", "テンキ", "テンキ", new("名詞", "普通名詞", "", ""), "", "", "1", 2),
        };
        var word = new GroupedWord(new LookupSpan(tokens, "いい天気", [], overriddenReading: "よいてんき"),
            new ScreenRect(0, 0, 80, 20));
        Assert.True(word.HasOverriddenReading);
        Assert.Empty(word.PitchAccents);

        var reverted = word.WithContextualReading("いいてんき");

        Assert.False(reverted.HasOverriddenReading);
        Assert.Equal([("いい", (int?)1), ("天気", 1)],
            reverted.PitchAccents.Select(pitch => (pitch.Surface, pitch.AccentPosition)));

        var session = KotobaSenpai.Core.Overlay.WordOverlaySession.Start(
            new KotobaSenpai.Core.TargetWindow.WindowTarget(new KotobaSenpai.Core.TargetWindow.WindowHandle((nint)1), "App", new ScreenRect(0, 0, 200, 100)),
            [reverted.WithSegment("s0-0", 0)],
            wordMeanings:
            [
                new KotobaSenpai.Core.PhraseAnalysis.WordMeaningView("いい天気", "いいてんき", "名詞", "good weather", "noun", [])
                {
                    SegmentId = "s0-0",
                    SpanIndex = 0,
                    HasOverriddenReading = true,
                },
            ]);

        var meaning = session.TryGetMeaning(reverted.WithSegment("s0-0", 0));
        Assert.NotNull(meaning);
        Assert.False(meaning.HasOverriddenReading);
        Assert.NotNull(meaning.PitchAccents);
        Assert.Equal([("いい", (int?)1), ("天気", 1)],
            meaning.PitchAccents.Select(pitch => (pitch.Surface, pitch.AccentPosition)));
    }

    [Fact]
    public void Restores_atama_wo_furu_pitch_accents_when_contextual_reading_reverts_kaburi_wo_furu()
    {
        var tokens = new[]
        {
            new Token("頭", "頭", "頭", "アタマ", "アタマ", "アタマ", new("名詞", "普通名詞", "", ""), "", "", "3", 0),
            new Token("を", "を", "を", "ヲ", "ヲ", "オ", new("助詞", "格助詞", "", ""), "", "", "*", 1),
            new Token("振る", "振る", "振る", "フル", "フル", "フル", new("動詞", "一般", "", ""), "五段-ラ行", "終止形-一般", "0", 2),
        };
        var word = new GroupedWord(new LookupSpan(tokens, "頭を振る", [], overriddenReading: "かぶりをふる"),
            new ScreenRect(0, 0, 80, 20));
        Assert.True(word.HasOverriddenReading);

        var reverted = word.WithContextualReading("あたまをふる");

        Assert.False(reverted.HasOverriddenReading);
        Assert.Equal([("頭", (int?)3), ("を", null), ("振る", 0)],
            reverted.PitchAccents.Select(pitch => (pitch.Surface, pitch.AccentPosition)));
    }

    [Fact]
    public void Recalculates_whole_span_morphological_pitch_for_inflected_reading_override()
    {
        var word = CreateWord(
        [
            new Token("行っ", "行く", "行く", "イッ", "イク", "イッ", new("動詞", "非自立可能", "", ""), "五段-カ行", "連用形-促音便", "0", 0, "C2", "*"),
            new Token("た", "た", "た", "タ", "タ", "タ", new("助動詞", "", "", ""), "助動詞-タ", "終止形-一般", "*", 2, "動詞%F2@1", "*"),
        ], "おこなった");
        var lookup = new CandidateLookup([
            new WordPitchCandidate([0], "0", "C2", "*", "五段-ワア行", "連用形-促音便"),
        ]);

        var resolved = ResolveCorrected(word, lookup);

        Assert.NotNull(resolved.SpanPitch);
        Assert.Equal(SpanPitchSource.MorphologicalRule, resolved.SpanPitch.Source);
        Assert.Equal("おこなった", resolved.SpanPitch.Reading);
        Assert.Equal([0], resolved.SpanPitch.Positions);
        Assert.Null(resolved.WordPitch);
        Assert.Empty(resolved.CorrectedPitchAccents);
    }

    [Fact]
    public void Derives_and_deduplicates_all_valid_positions_from_multi_position_candidate()
    {
        var word = CreateWord(
        [
            new Token("避け", "避ける", "避ける", "サケ", "サケル", "サケ", new("動詞", "一般", "", ""), "下一段-カ行", "連用形-一般", "2", 0, "C1", "M4@1"),
            new Token("て", "て", "て", "テ", "テ", "テ", new("助詞", "接続助詞", "", ""), "*", "*", "*", 2, "動詞%F1", "*"),
        ], "よけて");
        var lookup = new CandidateLookup([
            new WordPitchCandidate([2, 0, 2], "2,0", "C1", "M4@1", "下一段-カ行", "連用形-一般"),
        ]);

        var resolved = ResolveCorrected(word, lookup);

        Assert.NotNull(resolved.SpanPitch);
        Assert.Equal(SpanPitchSource.MorphologicalRule, resolved.SpanPitch.Source);
        Assert.Equal([1, 0], resolved.SpanPitch.Positions);
        Assert.Null(resolved.WordPitch);
        Assert.Empty(resolved.CorrectedPitchAccents);
    }

    [Fact]
    public void Recalculates_single_token_with_amod_type_and_keeps_plain_noun_on_word_pitch_fallback()
    {
        var volitional = CreateWord(
        [
            new Token("避けよう", "避ける", "避ける", "サケヨウ", "サケル", "サケヨー", new("動詞", "一般", "", ""), "下一段-カ行", "意志推量形", "0", 0, "C1", "*"),
        ], "よけよう");
        var volitionalLookup = new CandidateLookup([
            new WordPitchCandidate([2], "2", "C1", "M1@1", "下一段-カ行", "意志推量形"),
        ]);

        var resolvedVerb = ResolveCorrected(volitional, volitionalLookup);
        Assert.NotNull(resolvedVerb.SpanPitch);
        Assert.Equal(SpanPitchSource.MorphologicalRule, resolvedVerb.SpanPitch.Source);
        Assert.Equal([3], resolvedVerb.SpanPitch.Positions);
        Assert.Null(resolvedVerb.WordPitch);
        Assert.Empty(resolvedVerb.CorrectedPitchAccents);

        var noun = CreateWord(
        [
            new Token("頭", "頭", "頭", "アタマ", "アタマ", "アタマ", new("名詞", "普通名詞", "", ""), "*", "*", "2", 0, "C1", "*"),
        ], "こうべ");
        var nounLookup = new CandidateLookup([
            new WordPitchCandidate([0, 3], "0,3", "C1", "*", "*", "*"),
        ]);

        var resolvedNoun = ResolveCorrected(noun, nounLookup);
        Assert.Null(resolvedNoun.SpanPitch);
        Assert.NotNull(resolvedNoun.WordPitch);
        Assert.Equal([0, 3], resolvedNoun.WordPitch.Positions);
        Assert.Single(resolvedNoun.CorrectedPitchAccents);
    }

    [Fact]
    public void Merges_substituted_verb_inflection_run_inside_multi_clause_phrase()
    {
        var word = CreateWord(
        [
            new Token("心", "心", "心", "ココロ", "ココロ", "ココロ", new("名詞", "普通名詞", "", ""), "*", "*", "2", 0),
            new Token("を", "を", "を", "ヲ", "ヲ", "オ", new("助詞", "格助詞", "", ""), "*", "*", "*", 1),
            new Token("開い", "開く", "開く", "ヒライ", "ヒラク", "ヒライ", new("動詞", "一般", "", ""), "五段-カ行", "連用形-イ音便", "2", 2, "C1", "*"),
            new Token("た", "た", "た", "タ", "タ", "タ", new("助動詞", "", "", ""), "助動詞-タ", "終止形-一般", "*", 4, "動詞%F2@1", "*"),
        ], "こころをあいた");
        var lookup = new CandidateLookup([
            new WordPitchCandidate([0], "0", "C2", "*", "五段-カ行", "連用形-イ音便"),
        ]);

        var resolved = ResolveCorrected(word, lookup);

        Assert.Null(resolved.SpanPitch);
        Assert.NotNull(resolved.WordPitch);
        Assert.Collection(resolved.CorrectedPitchAccents,
            noun =>
            {
                Assert.Equal("心", noun.Surface);
                Assert.Equal(2, noun.AccentPosition);
            },
            particle =>
            {
                Assert.Equal("を", particle.Surface);
                Assert.Null(particle.AccentPosition);
            },
            verb =>
            {
                Assert.Equal("開いた", verb.Surface);
                Assert.Equal("あいた", verb.Reading);
                Assert.Equal(2, verb.SurfaceOffset);
                Assert.Equal(0, verb.AccentPosition);
            });
    }

    [Fact]
    public void Fails_closed_for_legacy_lookup_missing_rule_and_empty_position_candidate()
    {
        var tokens = new[]
        {
            new Token("避け", "避ける", "避ける", "サケ", "サケル", "サケ", new("動詞", "一般", "", ""), "下一段-カ行", "連用形-一般", "2", 0, "C1", "M4@1"),
            new Token("て", "て", "て", "テ", "テ", "テ", new("助詞", "接続助詞", "", ""), "*", "*", "*", 2, "動詞%F1", "*"),
        };
        var word = CreateWord(tokens, "よけて");

        var legacyResolved = ResolveCorrected(word, new RecordingLookup([2]));
        Assert.Null(legacyResolved.SpanPitch);
        Assert.NotNull(legacyResolved.WordPitch);
        Assert.Equal(2, legacyResolved.CorrectedPitchAccents.Count);

        var missingAuxRuleWord = CreateWord(
        [
            tokens[0],
            new Token("て", "て", "て", "テ", "テ", "テ", new("助詞", "接続助詞", "", ""), "*", "*", "*", 2, "*", "*"),
        ], "よけて");
        var missingRuleResolved = ResolveCorrected(missingAuxRuleWord, new CandidateLookup([
            new WordPitchCandidate([2], "2", "C1", "M4@1", "下一段-カ行", "連用形-一般"),
        ]));
        Assert.Null(missingRuleResolved.SpanPitch);
        Assert.NotNull(missingRuleResolved.WordPitch);
        Assert.Equal(2, missingRuleResolved.CorrectedPitchAccents.Count);

        var emptyPositionsResolved = ResolveCorrected(missingAuxRuleWord, new CandidateLookup([
            new WordPitchCandidate([], "*", "C1", "M4@1", "下一段-カ行", "連用形-一般"),
        ]));
        Assert.Null(emptyPositionsResolved.SpanPitch);
        Assert.Null(emptyPositionsResolved.WordPitch);
        Assert.Empty(emptyPositionsResolved.CorrectedPitchAccents);
    }

    private static GroupedWord ResolveCorrected(GroupedWord word, IWordPitchLookup lookup)
    {
        var resolved = CorrectedWordPitch.Resolve(word, lookup);
        if (resolved is null)
            return word.WithCorrectedWordPitch(null, []);
        if (resolved.SpanPitch is { } spanPitch)
            return word.WithSpanPitch(spanPitch);
        return word.WithCorrectedWordPitch(resolved.WordPitch, resolved.Segments);
    }

    private static GroupedWord CreateWord(Token[] tokens, string correctedReading)
        => new(new LookupSpan(tokens, string.Concat(tokens.Select(token => token.Surface)), [],
            overriddenReading: correctedReading), new ScreenRect(0, 0, 100, 20));

    private static Token CreateToken(string surface, string reading, int offset)
        => new(surface, surface, surface, reading, reading, reading, new("Noun", "", "", ""), "", "", "2", offset);

    private sealed class RecordingLookup(IReadOnlyList<int> positions) : IWordPitchLookup
    {
        public List<(string Surface, string Reading)> Calls { get; } = [];

        public IReadOnlyList<int> FindWordPitch(Token source, string reading)
        {
            Calls.Add((source.Surface, reading));
            return positions;
        }
    }

    private sealed class CandidateLookup(IReadOnlyList<WordPitchCandidate> candidates) : IWordPitchLookup
    {
        public IReadOnlyList<int> FindWordPitch(Token source, string reading)
            => candidates.SelectMany(candidate => candidate.Positions).Distinct().ToArray();

        public IReadOnlyList<WordPitchCandidate> FindWordPitchCandidates(Token source, string reading)
            => candidates;
    }
}
