using KotobaSenpai.Core.Dictionary;
using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.Japanese;
using KotobaSenpai.Core.Tokenization;
using KotobaSenpai.Core.WordGrouping;

namespace KotobaSenpai.Core.Tests.WordGrouping;

public sealed class NeuralPitchFallbackTests
{
    [Fact]
    public void Deterministic_layers_and_phrases_are_never_overridden_by_neural_predictions()
    {
        var manualWord = Word(
            [new Token("猫", "猫", "猫", "ネコ", "ネコ", "ネコ", new("名詞", "普通名詞", "", ""), "*", "*", "1", 0, "C3", "*")],
            0);
        var dictWord = Word(
            [new Token("花", "花", "花", "ハナ", "ハナ", "ハナ", new("名詞", "普通名詞", "", ""), "*", "*", "2", 1, "C3", "*")],
            1);
        var particle = Word(
            [new Token("が", "が", "が", "ガ", "ガ", "ガ", new("助詞", "格助詞", "", ""), "*", "*", "*", 2, "名詞%F1", "*")],
            2);

        var spanResolver = new SpanPitchResolver(
            new StubPitchDictionary(new() { [("花", "はな")] = [2] }),
            new Dictionary<(string Surface, string Reading), IReadOnlyList<int>> { [("猫", "ねこ")] = [1] });
        var predictor = new StubNeuralPredictor(
            isAvailable: true,
            phraseThreshold: 0.90f,
            compoundThreshold: 0.80f,
            sentenceHandler: tokens => new NeuralSentencePrediction(
                Enumerable.Range(0, tokens.Count).SelectMany(i => Enumerable.Repeat(i, 1)).ToArray(),
                [new NeuralAccentPhrase(0, 1, 0, 1.0f)]),
            compoundHandler: _ => new NeuralCompoundPrediction(0, 1.0f));
        var resolver = new WordPitchResolver(spanResolver, new EmptyWordPitchLookup(), predictor);

        var resolved = resolver.Resolve([manualWord, dictWord, particle]);

        Assert.Equal(SpanPitchSource.ManualOverride, resolved[0].SpanPitch!.Source);
        Assert.Equal([1], resolved[0].SpanPitch!.Positions);
        Assert.Equal(SpanPitchSource.Dictionary, resolved[1].SpanPitch!.Source);
        Assert.Equal([2], resolved[1].SpanPitch!.Positions);
        Assert.Equal([false, true], resolved[1].PhrasePitch!.HighMorae);
        Assert.Equal([false], resolved[2].PhrasePitch!.HighMorae);
        // Zero-overhead fast path: every word is already covered by Layers 1-4.
        Assert.Equal(0, predictor.SentenceCallCount);
    }

    [Fact]
    public void Accepted_compound_fallback_sets_neural_source_and_feeds_particle_attachment()
    {
        var part1 = new Token("ビニール", "ビニール", "ビニール", "ビニール", "ビニール", "ビニール",
            new("名詞", "普通名詞", "", ""), "*", "*", "*", 0, "C1", "*");
        var part2 = new Token("テープ", "テープ", "テープ", "テープ", "テープ", "テープ",
            new("名詞", "普通名詞", "", ""), "*", "*", "1", 4, "C1", "*");
        var ni = new Token("に", "に", "に", "ニ", "ニ", "ニ",
            new("助詞", "格助詞", "", ""), "*", "*", "*", 7, "名詞%F1", "*");

        var compound = Word([part1, part2], 0);
        var particle = Word([ni], 1);
        var predictor = new StubNeuralPredictor(
            isAvailable: true,
            phraseThreshold: 0.96f,
            compoundThreshold: 0.85f,
            compoundHandler: _ => new NeuralCompoundPrediction(5, 0.92f));
        var resolver = new WordPitchResolver(new StubPitchDictionary([]), new EmptyWordPitchLookup(), predictor);

        var resolved = resolver.Resolve([compound, particle]);

        Assert.Equal(1, predictor.CompoundCallCount);
        Assert.NotNull(resolved[0].SpanPitch);
        Assert.Equal(SpanPitchSource.NeuralFallback, resolved[0].SpanPitch!.Source);
        Assert.Equal("びにーるてーぷ", resolved[0].SpanPitch!.Reading);
        Assert.Equal([5], resolved[0].SpanPitch!.Positions);
        Assert.Equal([5], resolved[0].GetLexicalPitch().Entries[0].Positions);
        // Deterministic AccentualPhrasePitchResolver attaches に onto the Layer 5a compound host.
        Assert.NotNull(resolved[1].PhrasePitch);
        Assert.Equal(5, resolved[1].PhrasePitch!.PhraseAccentPosition);
        Assert.Equal([false], resolved[1].PhrasePitch!.HighMorae);
        // Because particle is now resolved deterministically, sentence neural fallback is skipped.
        Assert.Equal(0, predictor.SentenceCallCount);
    }

    [Fact]
    public void Compound_fallback_rejects_low_confidence_excluded_collocations_overridden_and_out_of_range()
    {
        var adjNoun = Word(
        [
            new Token("いい", "いい", "いい", "イイ", "イイ", "イイ", new("形容詞", "非自立可能", "", ""), "*", "*", "1", 0),
            new Token("天気", "天気", "天気", "テンキ", "テンキ", "テンキ", new("名詞", "普通名詞", "", ""), "*", "*", "1", 2),
        ], 0);
        var boundOnly = Word(
        [
            new Token("て", "て", "て", "テ", "テ", "テ", new("助詞", "接続助詞", "", ""), "*", "*", "*", 0),
            new Token("は", "は", "は", "ハ", "ハ", "ワ", new("助詞", "係助詞", "", ""), "*", "*", "*", 1),
        ], 1);
        var lowConfCompound = Word(
        [
            new Token("テスト", "テスト", "テスト", "テスト", "テスト", "テスト", new("名詞", "普通名詞", "", ""), "*", "*", "1", 0),
            new Token("語", "語", "語", "ゴ", "ゴ", "ゴ", new("名詞", "普通名詞", "", ""), "*", "*", "*", 3),
        ], 2);
        var overriddenCompound = Word(
        [
            new Token("秘密", "秘密", "秘密", "ヒミツ", "ヒミツ", "ヒミツ", new("名詞", "普通名詞", "", ""), "*", "*", "0", 0),
            new Token("室", "室", "室", "シツ", "シツ", "シツ", new("名詞", "普通名詞", "", ""), "*", "*", "*", 2),
        ], 3).WithOverriddenReading("ひみつしつ");
        var outOfRangeCompound = Word(
        [
            new Token("短", "短", "短", "タン", "タン", "タン", new("名詞", "普通名詞", "", ""), "*", "*", "*", 0),
            new Token("語", "語", "語", "ゴ", "ゴ", "ゴ", new("名詞", "普通名詞", "", ""), "*", "*", "*", 1),
        ], 4);

        var predictor = new StubNeuralPredictor(
            isAvailable: true,
            phraseThreshold: 0.96f,
            compoundThreshold: 0.85f,
            compoundHandler: tokens => tokens[0].Surface switch
            {
                "テスト" => new NeuralCompoundPrediction(2, 0.84f),
                "短" => new NeuralCompoundPrediction(99, 0.99f),
                _ => new NeuralCompoundPrediction(1, 0.99f),
            });
        var resolver = new WordPitchResolver(new StubPitchDictionary([]), new EmptyWordPitchLookup(), predictor);

        var resolved = resolver.Resolve([adjNoun, boundOnly, lowConfCompound, overriddenCompound, outOfRangeCompound]);

        Assert.All(resolved, w => Assert.Null(w.SpanPitch));
        // Only lowConfCompound and outOfRangeCompound should even have queried PredictCompound.
        Assert.Equal(2, predictor.CompoundCallCount);
    }

    [Fact]
    public void Sentence_fallback_resolves_unknown_kana_word_and_particle_without_polluting_lexical_pitch()
    {
        var unknownName = Word(
            [new Token("セツミ", "セツミ", "セツミ", "", "", "", new("名詞", "固有名詞", "", ""), "*", "*", "*", 0, isUnknown: true)],
            0);
        var particle = Word(
            [new Token("に", "に", "に", "ニ", "ニ", "ニ", new("助詞", "格助詞", "", ""), "*", "*", "*", 3, "", "")],
            1);

        var predictor = new StubNeuralPredictor(
            isAvailable: true,
            phraseThreshold: 0.96f,
            compoundThreshold: 0.85f,
            sentenceHandler: _ => new NeuralSentencePrediction(
                [0, 0, 0, 1],
                [new NeuralAccentPhrase(0, 4, 1, 0.97f)]));
        var resolver = new WordPitchResolver(new StubPitchDictionary([]), new EmptyWordPitchLookup(), predictor);

        var resolved = resolver.Resolve([unknownName, particle]);

        Assert.Equal(1, predictor.SentenceCallCount);
        Assert.NotNull(resolved[0].PhrasePitch);
        Assert.Equal("せつみ", resolved[0].PhrasePitch!.Reading);
        Assert.Equal([true, false, false], resolved[0].PhrasePitch!.HighMorae);
        Assert.Equal([false], resolved[1].PhrasePitch!.HighMorae);
        // Sentence-level fallback must NOT populate lexical SpanPitch.
        Assert.Null(resolved[0].SpanPitch);
        Assert.True(resolved[0].GetLexicalPitch().IsEmpty);
    }

    [Fact]
    public void Sentence_fallback_rejects_host_contradicting_drop_and_below_threshold_phrases()
    {
        // Deterministic accented host (あめ[1] = H L) + unresolved particle lacking aConType.
        var host = Word(
            [new Token("雨", "雨", "雨", "アメ", "アメ", "アメ", new("名詞", "普通名詞", "", ""), "*", "*", "1", 0, "C3", "*")],
            0);
        var particle = Word(
            [new Token("の", "の", "の", "ノ", "ノ", "ノ", new("助詞", "格助詞", "", ""), "*", "*", "*", 1, "", "")],
            1);

        var contradictPredictor = new StubNeuralPredictor(
            isAvailable: true,
            phraseThreshold: 0.96f,
            compoundThreshold: 0.85f,
            sentenceHandler: _ => new NeuralSentencePrediction(
                [0, 0, 1],
                [new NeuralAccentPhrase(0, 3, 2, 0.99f)])); // contradicts host accent [1]
        var resolver = new WordPitchResolver(
            new StubPitchDictionary(new() { [("雨", "あめ")] = [1] }),
            new EmptyWordPitchLookup(),
            contradictPredictor);
        var rejected = resolver.Resolve([host, particle]);
        Assert.Null(rejected[0].PhrasePitch);
        Assert.Null(rejected[1].PhrasePitch);

        // Deterministic heiban host (はな[0] = L H) rejects drop strictly inside host (pos 1 < hostMoraCount 2).
        var heibanHost = Word(
            [new Token("鼻", "鼻", "鼻", "ハナ", "ハナ", "ハナ", new("名詞", "普通名詞", "", ""), "*", "*", "0", 0, "C3", "*")],
            0);
        var heibanParticle = Word(
            [new Token("に", "に", "に", "ニ", "ニ", "ニ", new("助詞", "格助詞", "", ""), "*", "*", "*", 1, "", "")],
            1);
        var heibanContradict = new StubNeuralPredictor(
            isAvailable: true,
            phraseThreshold: 0.96f,
            compoundThreshold: 0.85f,
            sentenceHandler: _ => new NeuralSentencePrediction(
                [0, 0, 1],
                [new NeuralAccentPhrase(0, 3, 1, 0.99f)]));
        var heibanResolver = new WordPitchResolver(
            new StubPitchDictionary(new() { [("鼻", "はな")] = [0] }),
            new EmptyWordPitchLookup(),
            heibanContradict);
        var heibanRejected = heibanResolver.Resolve([heibanHost, heibanParticle]);
        Assert.Null(heibanRejected[0].PhrasePitch);
        Assert.Null(heibanRejected[1].PhrasePitch);

        // Low-confidence phrase (< 0.96) is rejected even when consistent.
        var lowConfPredictor = new StubNeuralPredictor(
            isAvailable: true,
            phraseThreshold: 0.96f,
            compoundThreshold: 0.85f,
            sentenceHandler: _ => new NeuralSentencePrediction(
                [0, 0, 1],
                [new NeuralAccentPhrase(0, 3, 1, 0.95f)]));
        var lowConfResolver = new WordPitchResolver(
            new StubPitchDictionary(new() { [("雨", "あめ")] = [1] }),
            new EmptyWordPitchLookup(),
            lowConfPredictor);
        var lowConfResult = lowConfResolver.Resolve([host, particle]);
        Assert.Null(lowConfResult[0].PhrasePitch);
        Assert.Null(lowConfResult[1].PhrasePitch);
    }

    [Fact]
    public void Disabled_predictor_and_reading_override_refresh_behave_cleanly()
    {
        var unknown = Word(
            [new Token("セツミ", "セツミ", "セツミ", "", "", "", new("名詞", "固有名詞", "", ""), "*", "*", "*", 0, isUnknown: true)],
            0);
        var disabled = new StubNeuralPredictor(isAvailable: false, 0.96f, 0.85f);
        var disabledResolver = new WordPitchResolver(new StubPitchDictionary([]), new EmptyWordPitchLookup(), disabled);
        Assert.Null(disabledResolver.Resolve([unknown])[0].PhrasePitch);

        var active = new StubNeuralPredictor(
            isAvailable: true,
            phraseThreshold: 0.96f,
            compoundThreshold: 0.85f,
            sentenceHandler: _ => new NeuralSentencePrediction(
                [0, 0, 0],
                [new NeuralAccentPhrase(0, 3, 1, 0.98f)]));
        var activeResolver = new WordPitchResolver(new StubPitchDictionary([]), new EmptyWordPitchLookup(), active);
        var initial = activeResolver.Resolve([unknown]);
        Assert.NotNull(initial[0].PhrasePitch);

        // Overriding reading suppresses UniDic-based neural phrase fallback without mutating initial list.
        var overridden = activeResolver.ResolveWithReadingOverrides(
            initial,
            new Dictionary<(string SegmentId, int SpanIndex), (string Headword, string Reading)>
            {
                [("s0-0", 0)] = ("セツミ", "せつみん"),
            });
        Assert.NotNull(initial[0].PhrasePitch);
        Assert.Null(overridden[0].PhrasePitch);
        Assert.Equal("せつみん", overridden[0].Reading);
    }

    [Fact]
    public void Sentence_fallback_never_merges_unresolved_word_into_following_deterministic_content_word()
    {
        var unknownName = Word(
            [new Token("セツミ", "セツミ", "セツミ", "", "", "", new("名詞", "固有名詞", "", ""), "*", "*", "*", 0, isUnknown: true)],
            0);
        var deterministicNoun = Word(
            [new Token("風邪", "風邪", "風邪", "カゼ", "カゼ", "カゼ", new("名詞", "普通名詞", "", ""), "*", "*", "0", 3, "C3", "*")],
            1);
        var predictor = new StubNeuralPredictor(
            isAvailable: true,
            phraseThreshold: 0.96f,
            compoundThreshold: 0.85f,
            sentenceHandler: _ => new NeuralSentencePrediction(
                [0, 0, 0, 1, 1],
                [new NeuralAccentPhrase(0, 5, 2, 0.99f)]));
        var resolver = new WordPitchResolver(
            new StubPitchDictionary(new() { [("風邪", "かぜ")] = [0] }),
            new EmptyWordPitchLookup(),
            predictor);

        var resolved = resolver.Resolve([unknownName, deterministicNoun]);

        Assert.Equal(1, predictor.SentenceCallCount);
        Assert.Null(resolved[0].PhrasePitch);
        Assert.Null(resolved[1].PhrasePitch);
        Assert.NotNull(resolved[1].SpanPitch);
        Assert.Equal(SpanPitchSource.Dictionary, resolved[1].SpanPitch!.Source);
        Assert.Equal([0], resolved[1].SpanPitch!.Positions);
    }

    [Fact]
    public void Llm_phrase_group_resolver_uses_predictor_group_compound_confidence_threshold()
    {
        var part1 = new Token("テスト", "テスト", "テスト", "テスト", "テスト", "テスト",
            new("名詞", "固有名詞", "", ""), "*", "*", "*", 0, "C1", "*");
        var part2 = new Token("子", "子", "子", "コ", "コ", "コ",
            new("名詞", "固有名詞", "", ""), "*", "*", "*", 3, "C4", "*");
        var words = new[] { Word([part1], 0), Word([part2], 1) };
        var hint = new ProsodyPhraseGroupHint("s0-0", 0, 1);

        var belowThreshold = new StubNeuralPredictor(
            isAvailable: true,
            phraseThreshold: 0.94f,
            compoundThreshold: 0.90f,
            groupCompoundThreshold: 0.70f,
            compoundHandler: _ => new NeuralCompoundPrediction(1, 0.50f));
        var rejectedResolver = new WordPitchResolver(new StubPitchDictionary([]), new EmptyWordPitchLookup(), belowThreshold);
        var rejected = rejectedResolver.ResolveWithReadingOverrides(
            words,
            new Dictionary<(string SegmentId, int SpanIndex), (string Headword, string Reading)>(),
            [hint]);
        Assert.Null(rejected[0].PhrasePitch);
        Assert.Null(rejected[1].PhrasePitch);

        var aboveThreshold = new StubNeuralPredictor(
            isAvailable: true,
            phraseThreshold: 0.94f,
            compoundThreshold: 0.90f,
            groupCompoundThreshold: 0.70f,
            compoundHandler: _ => new NeuralCompoundPrediction(1, 0.72f));
        var acceptedResolver = new WordPitchResolver(new StubPitchDictionary([]), new EmptyWordPitchLookup(), aboveThreshold);
        var accepted = acceptedResolver.ResolveWithReadingOverrides(
            words,
            new Dictionary<(string SegmentId, int SpanIndex), (string Headword, string Reading)>(),
            [hint]);
        Assert.NotNull(accepted[0].PhrasePitch);
        Assert.Equal(1, accepted[0].PhrasePitch!.PhraseAccentPosition);
        Assert.Equal(1, accepted[1].PhrasePitch!.PhraseAccentPosition);
    }

    [Fact]
    public void Sentence_fast_path_skips_inference_for_non_c1_c2_nominal_neighbors()
    {
        var noun = Word(
            [new Token("昨日", "昨日", "昨日", "キノウ", "キノウ", "キノー", new("名詞", "普通名詞", "副詞可能", ""), "*", "*", "2", 0, "C1", "*")],
            0);
        var verb = Word(
            [new Token("走る", "走る", "走る", "ハシル", "ハシル", "ハシル", new("動詞", "一般", "", ""), "五段-ラ行", "終止形-一般", "2", 2, "C1", "*")],
            1);
        var proper = Word(
            [new Token("東京", "東京", "東京", "トウキョウ", "トウキョウ", "トーキョー", new("名詞", "固有名詞", "地名", ""), "*", "*", "0", 4, "*", "*")],
            2);
        var c3Noun = Word(
            [new Token("駅", "駅", "駅", "エキ", "エキ", "エキ", new("名詞", "普通名詞", "一般", ""), "*", "*", "1", 6, "C3", "*")],
            3);
        var c4Noun = Word(
            [new Token("側", "側", "側", "ガワ", "ガワ", "ガワ", new("名詞", "普通名詞", "一般", ""), "*", "*", "0", 7, "C4", "*")],
            4);

        var predictor = new StubNeuralPredictor(
            isAvailable: true,
            phraseThreshold: 0.94f,
            compoundThreshold: 0.90f,
            sentenceHandler: _ => throw new InvalidOperationException("PredictSentence must not be called on fast path."));
        var resolver = new WordPitchResolver(
            new StubPitchDictionary(new()
            {
                [("昨日", "きのう")] = [2],
                [("走る", "はしる")] = [2],
                [("東京", "とうきょう")] = [0],
                [("駅", "えき")] = [1],
                [("側", "がわ")] = [0],
            }),
            new EmptyWordPitchLookup(),
            predictor);

        _ = resolver.Resolve([noun, verb, proper, c3Noun, c4Noun]);
        Assert.Equal(0, predictor.SentenceCallCount);
    }

    [Fact]
    public void Single_pass_inference_merges_c1_nominal_compound_and_resolves_unknown_word_together()
    {
        // Segment contains both 五時+以後(C1)+は and an unknown word セツミ; PredictSentence must run exactly once.
        var goji = new GroupedWord(
            new LookupSpan(
                [
                    new Token("五", "五", "五", "ゴ", "ゴ", "ゴ", new("名詞", "数詞", "", ""), "*", "*", "1", 0, "C3", "*"),
                    new Token("時", "時", "時", "ジ", "ジ", "ジ", new("名詞", "普通名詞", "助数詞可能", ""), "*", "*", "1", 1, "C3", "*"),
                ],
                "五時",
                []),
            new ScreenRect(0, 0, 40, 20)).WithSegment("s0-0", 0);
        var igo = Word(
            [new Token("以後", "以後", "以後", "イゴ", "イゴ", "イゴ", new("名詞", "普通名詞", "副詞可能", ""), "*", "*", "1", 2, "C1", "*")],
            1);
        var wa = Word(
            [new Token("は", "は", "は", "ワ", "ハ", "ワ", new("助詞", "係助詞", "", ""), "*", "*", "*", 4, "動詞%F2@0,名詞%F1,形容詞%F2@-1", "*")],
            2);
        var unknown = Word(
            [new Token("セツミ", "セツミ", "セツミ", "", "", "", new("名詞", "固有名詞", "", ""), "*", "*", "*", 5, isUnknown: true)],
            3);

        // Mora indices: ご(0), じ(1), い(2), ご(3), は(4), せ(5), つ(6), み(7)
        var predictor = new StubNeuralPredictor(
            isAvailable: true,
            phraseThreshold: 0.94f,
            compoundThreshold: 0.90f,
            sentenceHandler: _ => new NeuralSentencePrediction(
                [0, 1, 2, 2, 3, 4, 4, 4],
                [
                    new NeuralAccentPhrase(0, 5, 0, 0.40f),
                    new NeuralAccentPhrase(5, 3, 1, 0.97f),
                ],
                [1.0f, 0.01f, 0.03f, 0.01f, 0.01f, 0.99f, 0.01f, 0.01f]));

        var resolver = new WordPitchResolver(
            new StubPitchDictionary(new()
            {
                [("以後", "いご")] = [1],
            }),
            new EmptyWordPitchLookup(),
            predictor);

        var resolved = resolver.Resolve([goji, igo, wa, unknown]);

        Assert.Equal(1, predictor.SentenceCallCount);
        // Lexical SpanPitch on 五時 and 以後 stays untouched.
        Assert.Equal(SpanPitchSource.CounterRule, resolved[0].SpanPitch!.Source);
        Assert.Equal([1], resolved[0].SpanPitch!.Positions);
        Assert.Equal(SpanPitchSource.Dictionary, resolved[1].SpanPitch!.Source);
        Assert.Equal([1], resolved[1].SpanPitch!.Positions);

        // Merged phrase pitch is ごじい↓ごは ([3], LHHLL).
        Assert.Equal([false, true], resolved[0].PhrasePitch!.HighMorae);
        Assert.Equal(3, resolved[0].PhrasePitch!.PhraseAccentPosition);
        Assert.Equal(5, resolved[0].PhrasePitch!.PhraseMoraCount);
        Assert.Equal([true, false], resolved[1].PhrasePitch!.HighMorae);
        Assert.Equal(3, resolved[1].PhrasePitch!.PhraseAccentPosition);
        Assert.Equal([false], resolved[2].PhrasePitch!.HighMorae);
        Assert.Equal(3, resolved[2].PhrasePitch!.PhraseAccentPosition);

        // Unknown word is resolved from the same single PredictSentence call.
        Assert.NotNull(resolved[3].PhrasePitch);
        Assert.Equal("せつみ", resolved[3].PhrasePitch!.Reading);
        Assert.Equal([true, false, false], resolved[3].PhrasePitch!.HighMorae);
    }

    [Fact]
    public void Nominal_merge_respects_boundary_threshold_and_handles_skipped_digit_counter_reading()
    {
        var igo = Word(
            [new Token("以後", "以後", "以後", "イゴ", "イゴ", "イゴ", new("名詞", "普通名詞", "副詞可能", ""), "*", "*", "1", 2, "C1", "*")],
            1);
        var wa = Word(
            [new Token("は", "は", "は", "ワ", "ハ", "ワ", new("助詞", "係助詞", "", ""), "*", "*", "*", 4, "動詞%F2@0,名詞%F1,形容詞%F2@-1", "*")],
            2);
        var dict = new StubPitchDictionary(new() { [("以後", "いご")] = [1] });

        // Below threshold (p_boundary = 0.20 => p_merge = 0.80 < 0.85): remains split (五時 standalone [1], 以後+は [1] HLL).
        var gojiKanji = new GroupedWord(
            new LookupSpan(
                [
                    new Token("五", "五", "五", "ゴ", "ゴ", "ゴ", new("名詞", "数詞", "", ""), "*", "*", "1", 0, "C3", "*"),
                    new Token("時", "時", "時", "ジ", "ジ", "ジ", new("名詞", "普通名詞", "助数詞可能", ""), "*", "*", "1", 1, "C3", "*"),
                ],
                "五時",
                []),
            new ScreenRect(0, 0, 40, 20)).WithSegment("s0-0", 0);
        var belowThreshold = new StubNeuralPredictor(
            isAvailable: true,
            phraseThreshold: 0.94f,
            compoundThreshold: 0.90f,
            sentenceHandler: _ => new NeuralSentencePrediction(
                [0, 1, 2, 2, 3],
                [new NeuralAccentPhrase(0, 5, 3, 0.50f)],
                [1.0f, 0.01f, 0.20f, 0.01f, 0.01f]));

        var split = new WordPitchResolver(dict, new EmptyWordPitchLookup(), belowThreshold).Resolve([gojiKanji, igo, wa]);
        Assert.Equal(1, belowThreshold.SentenceCallCount);
        Assert.Null(split[0].PhrasePitch);
        Assert.Equal(1, split[1].PhrasePitch!.PhraseAccentPosition);
        Assert.Equal(3, split[1].PhrasePitch!.PhraseMoraCount);
        Assert.Equal([true, false, false], [.. split[1].PhrasePitch!.HighMorae, .. split[2].PhrasePitch!.HighMorae]);

        // Skipped digit token in 5時 (empty reading on '5') with counter-derived word.Reading = "ごじ":
        // MoraTokenIndices omit token 0, so n1 MUST come from word.Reading (2 morae) -> [3] LHHLL.
        var gojiDigit = new GroupedWord(
            new LookupSpan(
                [
                    new Token("5", "5", "5", "", "", "", new("名詞", "数詞", "", ""), "*", "*", "*", 0, "", "*", isUnknown: true),
                    new Token("時", "時", "時", "ジ", "ジ", "ジ", new("名詞", "普通名詞", "助数詞可能", ""), "*", "*", "1", 1, "C3", "*"),
                ],
                "5時",
                [],
                overriddenReading: "ごじ"),
            new ScreenRect(0, 0, 40, 20)).WithSegment("s0-0", 0);
        var aboveThreshold = new StubNeuralPredictor(
            isAvailable: true,
            phraseThreshold: 0.94f,
            compoundThreshold: 0.90f,
            sentenceHandler: _ => new NeuralSentencePrediction(
                [1, 2, 2, 3],
                [new NeuralAccentPhrase(0, 4, 2, 0.50f)],
                [1.0f, 0.02f, 0.01f, 0.01f]));

        var merged = new WordPitchResolver(dict, new EmptyWordPitchLookup(), aboveThreshold).Resolve([gojiDigit, igo, wa]);
        Assert.Equal(1, aboveThreshold.SentenceCallCount);
        Assert.Equal("ごじ", merged[0].PhrasePitch!.Reading);
        Assert.Equal(3, merged[0].PhrasePitch!.PhraseAccentPosition);
        Assert.Equal(5, merged[0].PhrasePitch!.PhraseMoraCount);
        Assert.Equal([false, true], merged[0].PhrasePitch!.HighMorae);
        Assert.Equal([true, false], merged[1].PhrasePitch!.HighMorae);
        Assert.Equal([false], merged[2].PhrasePitch!.HighMorae);
    }

    [Fact]
    public void Nominal_merge_supports_c2_heiban_c1_chaining_and_leftward_prefix_extension()
    {
        // C2: ネロ(2) + 担当(C2) + の -> [3] (2 + 1) across 7 morae.
        var nero = Word(
            [new Token("ネロ", "ネロ", "ネロ", "ネロ", "ネロ", "ネロ", new("名詞", "固有名詞", "人名", ""), "*", "*", "1", 0, "*", "*")],
            0);
        var tantou = Word(
            [new Token("担当", "担当", "担当", "タントウ", "タントウ", "タントー", new("名詞", "普通名詞", "サ変可能", ""), "*", "*", "0", 2, "C2", "*")],
            1);
        var no = Word(
            [new Token("の", "の", "の", "ノ", "ノ", "ノ", new("助詞", "格助詞", "", ""), "*", "*", "*", 4, "名詞%F1", "*")],
            2);
        var c2Predictor = new StubNeuralPredictor(
            isAvailable: true,
            phraseThreshold: 0.94f,
            compoundThreshold: 0.90f,
            sentenceHandler: _ => new NeuralSentencePrediction(
                [0, 0, 1, 1, 1, 1, 2],
                [],
                [1.0f, 0.01f, 0.01f, 0.01f, 0.01f, 0.01f, 0.01f]));
        var c2Resolved = new WordPitchResolver(new StubPitchDictionary([]), new EmptyWordPitchLookup(), c2Predictor)
            .Resolve([nero, tantou, no]);
        Assert.Equal(3, c2Resolved[0].PhrasePitch!.PhraseAccentPosition);
        Assert.Equal(7, c2Resolved[0].PhrasePitch!.PhraseMoraCount);
        Assert.Equal(3, c2Resolved[1].PhrasePitch!.PhraseAccentPosition);
        Assert.Equal(3, c2Resolved[2].PhrasePitch!.PhraseAccentPosition);

        // C1 with heiban tail (m2 == 0) keeps phrase heiban [0] and EndsHeibanPhrase on trailing は.
        var prefix = Word(
            [new Token("テスト", "テスト", "テスト", "テスト", "テスト", "テスト", new("名詞", "普通名詞", "一般", ""), "*", "*", "1", 0, "C1", "*")],
            0);
        var heibanTail = Word(
            [new Token("画面", "画面", "画面", "ガメン", "ガメン", "ガメン", new("名詞", "普通名詞", "一般", ""), "*", "*", "0", 3, "C1", "*")],
            1);
        var wa = Word(
            [new Token("は", "は", "は", "ワ", "ハ", "ワ", new("助詞", "係助詞", "", ""), "*", "*", "*", 5, "動詞%F2@0,名詞%F1,形容詞%F2@-1", "*")],
            2);
        var heibanPredictor = new StubNeuralPredictor(
            isAvailable: true,
            phraseThreshold: 0.94f,
            compoundThreshold: 0.90f,
            sentenceHandler: _ => new NeuralSentencePrediction(
                [0, 0, 0, 1, 1, 1, 2],
                [],
                [1.0f, 0.01f, 0.01f, 0.02f, 0.01f, 0.01f, 0.01f]));
        var heibanResolved = new WordPitchResolver(new StubPitchDictionary([]), new EmptyWordPitchLookup(), heibanPredictor)
            .Resolve([prefix, heibanTail, wa]);
        Assert.Equal(0, heibanResolved[0].PhrasePitch!.PhraseAccentPosition);
        Assert.Equal(0, heibanResolved[1].PhrasePitch!.PhraseAccentPosition);
        Assert.True(heibanResolved[2].PhrasePitch!.EndsHeibanPhrase);

        // 3-word nominal chain: 甲(1, C1) + 乙(2, C2 -> 1+1=2) + 丙(2, C1[1] -> 3+1=4) + は.
        var a = Word(
            [new Token("甲", "甲", "甲", "ア", "ア", "ア", new("名詞", "普通名詞", "一般", ""), "*", "*", "1", 0, "C1", "*")],
            0);
        var b = Word(
            [new Token("乙", "乙", "乙", "イイ", "イイ", "イイ", new("名詞", "普通名詞", "一般", ""), "*", "*", "0", 1, "C2", "*")],
            1);
        var c = Word(
            [new Token("丙", "丙", "丙", "ウウ", "ウウ", "ウウ", new("名詞", "普通名詞", "一般", ""), "*", "*", "1", 2, "C1", "*")],
            2);
        var waChain = Word(
            [new Token("は", "は", "は", "ワ", "ハ", "ワ", new("助詞", "係助詞", "", ""), "*", "*", "*", 3, "動詞%F2@0,名詞%F1,形容詞%F2@-1", "*")],
            3);
        var chainPredictor = new StubNeuralPredictor(
            isAvailable: true,
            phraseThreshold: 0.94f,
            compoundThreshold: 0.90f,
            sentenceHandler: _ => new NeuralSentencePrediction(
                [0, 1, 1, 2, 2, 3],
                [],
                [1.0f, 0.02f, 0.01f, 0.02f, 0.01f, 0.01f]));
        var chainResolved = new WordPitchResolver(new StubPitchDictionary([]), new EmptyWordPitchLookup(), chainPredictor)
            .Resolve([a, b, c, waChain]);
        Assert.All(chainResolved, w =>
        {
            Assert.NotNull(w.PhrasePitch);
            Assert.Equal(4, w.PhrasePitch!.PhraseAccentPosition);
            Assert.Equal(6, w.PhrasePitch.PhraseMoraCount);
        });

        // Leftward prefix extension: ご(P2, 1) + 案内(あんない, [3] -> [4]) + 以後(いご, C1[1] -> 5+1=6) + は.
        var go = Word(
            [new Token("ご", "御", "御", "ゴ", "ゴ", "ゴ", new("接頭辞", "", "", ""), "*", "*", "*", 0, "P2", "*")],
            0);
        var annai = Word(
            [new Token("案内", "案内", "案内", "アンナイ", "アンナイ", "アンナイ", new("名詞", "普通名詞", "サ変可能", ""), "*", "*", "3", 1, "C2", "*")],
            1);
        var igoExt = Word(
            [new Token("以後", "以後", "以後", "イゴ", "イゴ", "イゴ", new("名詞", "普通名詞", "副詞可能", ""), "*", "*", "1", 3, "C1", "*")],
            2);
        var waExt = Word(
            [new Token("は", "は", "は", "ワ", "ハ", "ワ", new("助詞", "係助詞", "", ""), "*", "*", "*", 5, "動詞%F2@0,名詞%F1,形容詞%F2@-1", "*")],
            3);
        var extPredictor = new StubNeuralPredictor(
            isAvailable: true,
            phraseThreshold: 0.94f,
            compoundThreshold: 0.90f,
            sentenceHandler: _ => new NeuralSentencePrediction(
                [0, 1, 1, 1, 1, 2, 2, 3],
                [],
                [1.0f, 0.01f, 0.01f, 0.01f, 0.01f, 0.02f, 0.01f, 0.01f]));
        var extResolved = new WordPitchResolver(new StubPitchDictionary([]), new EmptyWordPitchLookup(), extPredictor)
            .Resolve([go, annai, igoExt, waExt]);
        Assert.All(extResolved, w =>
        {
            Assert.NotNull(w.PhrasePitch);
            Assert.Equal(6, w.PhrasePitch!.PhraseAccentPosition);
            Assert.Equal(8, w.PhrasePitch.PhraseMoraCount);
        });
    }

    [Fact]
    public void Nominal_merge_fails_closed_for_gaps_overrides_digits_multitoken_amod_and_bad_boundary_probs()
    {
        var baseGoji = Word(
            [new Token("五時", "五時", "五時", "ゴジ", "ゴジ", "ゴジ", new("名詞", "普通名詞", "一般", ""), "*", "*", "1", 0, "C3", "*")],
            0);
        var baseIgo = Word(
            [new Token("以後", "以後", "以後", "イゴ", "イゴ", "イゴ", new("名詞", "普通名詞", "副詞可能", ""), "*", "*", "1", 2, "C1", "*")],
            1);
        var alwaysMerge = new StubNeuralPredictor(
            isAvailable: true,
            phraseThreshold: 0.94f,
            compoundThreshold: 0.90f,
            sentenceHandler: tokens =>
            {
                var moraCount = tokens.Sum(t => string.IsNullOrEmpty(t.Reading) ? 0 : PitchAccent.SplitMorae(Kana.ToHiragana(t.Reading)).Count);
                var indices = new List<int>();
                for (var i = 0; i < tokens.Count; i++)
                {
                    var len = string.IsNullOrEmpty(tokens[i].Reading) ? 0 : PitchAccent.SplitMorae(Kana.ToHiragana(tokens[i].Reading)).Count;
                    for (var m = 0; m < len; m++)
                        indices.Add(i);
                }
                return new NeuralSentencePrediction(indices, [], Enumerable.Repeat(0.01f, moraCount).ToArray());
            });
        var emptyDict = new StubPitchDictionary([]);
        var emptyLookup = new EmptyWordPitchLookup();

        // Non-contiguous offset gap (simulates punctuation between 五時 and 以後).
        var gappedIgo = Word(
            [new Token("以後", "以後", "以後", "イゴ", "イゴ", "イゴ", new("名詞", "普通名詞", "副詞可能", ""), "*", "*", "1", 3, "C1", "*")],
            1);
        Assert.Null(new WordPitchResolver(emptyDict, emptyLookup, alwaysMerge).Resolve([baseGoji, gappedIgo])[0].PhrasePitch);

        // Hard prev_gap clamped to 1.0f prevents merge.
        var hardGapPredictor = new StubNeuralPredictor(
            isAvailable: true,
            phraseThreshold: 0.94f,
            compoundThreshold: 0.90f,
            sentenceHandler: _ => new NeuralSentencePrediction([0, 0, 1, 1], [], [1.0f, 0.01f, 1.0f, 0.01f]));
        Assert.Null(new WordPitchResolver(emptyDict, emptyLookup, hardGapPredictor).Resolve([baseGoji, baseIgo])[0].PhrasePitch);

        // Overridden reading on either side is skipped (including dictionary-backed overrides on non-empty source tokens).
        var dictForGoji = new StubPitchDictionary(new() { [("五時", "ごじ")] = [1] });
        Assert.Null(new WordPitchResolver(emptyDict, emptyLookup, alwaysMerge)
            .Resolve([baseGoji.WithOverriddenReading("ごじ"), baseIgo])[0].PhrasePitch);
        Assert.Null(new WordPitchResolver(dictForGoji, emptyLookup, alwaysMerge)
            .Resolve([baseGoji.WithOverriddenReading("ごじ"), baseIgo])[0].PhrasePitch);
        Assert.Null(new WordPitchResolver(emptyDict, emptyLookup, alwaysMerge)
            .Resolve([baseGoji, baseIgo.WithOverriddenReading("いご")])[0].PhrasePitch);

        // Bare unknown digit (empty reading) + unit noun is skipped.
        var bareDigit = Word(
            [new Token("１０", "１０", "１０", "", "", "", new("名詞", "数詞", "", ""), "*", "*", "*", 0, "", "*", isUnknown: true)],
            0);
        var cm = Word(
            [new Token("ｃｍ", "ｃｍ", "ｃｍ", "センチメートル", "センチメートル", "センチメートル", new("名詞", "普通名詞", "助数詞可能", ""), "*", "*", "4", 2, "C1", "*")],
            1);
        Assert.Null(new WordPitchResolver(emptyDict, emptyLookup, alwaysMerge).Resolve([bareDigit, cm])[1].PhrasePitch);

        // Multi-token next span is skipped.
        var multiNext = new GroupedWord(
            new LookupSpan(
                [
                    new Token("以", "以", "以", "イ", "イ", "イ", new("名詞", "普通名詞", "一般", ""), "*", "*", "1", 2, "C1", "*"),
                    new Token("後", "後", "後", "ゴ", "ゴ", "ゴ", new("名詞", "普通名詞", "一般", ""), "*", "*", "1", 3, "C1", "*"),
                ],
                "以後",
                []),
            new ScreenRect(40, 0, 40, 20)).WithSegment("s0-0", 1);
        Assert.Null(new WordPitchResolver(emptyDict, emptyLookup, alwaysMerge).Resolve([baseGoji, multiNext])[0].PhrasePitch);

        // Non-empty AModType on next token is skipped.
        var modifiedNext = Word(
            [new Token("以後", "以後", "以後", "イゴ", "イゴ", "イゴ", new("名詞", "普通名詞", "副詞可能", ""), "*", "*", "1", 2, "C1", "M1@1")],
            1);
        Assert.Null(new WordPitchResolver(emptyDict, emptyLookup, alwaysMerge).Resolve([baseGoji, modifiedNext])[0].PhrasePitch);

        // Null / mismatched-length / NaN boundary probabilities all fail closed.
        foreach (var badProbs in new IReadOnlyList<float>?[] { null, [1.0f, 0.01f], [1.0f, 0.01f, float.NaN, 0.01f] })
        {
            var badPredictor = new StubNeuralPredictor(
                isAvailable: true,
                phraseThreshold: 0.94f,
                compoundThreshold: 0.90f,
                sentenceHandler: _ => new NeuralSentencePrediction([0, 0, 1, 1], [], badProbs));
            var result = new WordPitchResolver(emptyDict, emptyLookup, badPredictor).Resolve([baseGoji, baseIgo]);
            Assert.Null(result[0].PhrasePitch);
            Assert.Null(result[1].PhrasePitch);
        }
    }

    private static GroupedWord Word(IReadOnlyList<Token> tokens, int spanIndex, string segmentId = "s0-0")
        => new GroupedWord(
            new LookupSpan(tokens, string.Concat(tokens.Select(t => t.Surface)), []),
            new ScreenRect(spanIndex * 40, 0, 40, 20)).WithSegment(segmentId, spanIndex);

    private sealed class StubNeuralPredictor(
        bool isAvailable,
        float phraseThreshold,
        float compoundThreshold,
        Func<IReadOnlyList<Token>, NeuralSentencePrediction?>? sentenceHandler = null,
        Func<IReadOnlyList<Token>, NeuralCompoundPrediction?>? compoundHandler = null,
        float? groupCompoundThreshold = null) : INeuralPitchPredictor
    {
        public bool IsAvailable => isAvailable;
        public float PhraseConfidenceThreshold => phraseThreshold;
        public float CompoundConfidenceThreshold => compoundThreshold;
        public float GroupCompoundConfidenceThreshold => groupCompoundThreshold ?? compoundThreshold;
        public int SentenceCallCount { get; private set; }
        public int CompoundCallCount { get; private set; }

        public NeuralSentencePrediction? PredictSentence(IReadOnlyList<Token> tokens)
        {
            SentenceCallCount++;
            return sentenceHandler?.Invoke(tokens);
        }

        public NeuralCompoundPrediction? PredictCompound(IReadOnlyList<Token> tokens)
        {
            CompoundCallCount++;
            return compoundHandler?.Invoke(tokens);
        }
    }

    private sealed class StubPitchDictionary(Dictionary<(string Surface, string Reading), int[]> entries) : IPitchAccentDictionary
    {
        public IReadOnlyDictionary<(string Surface, string Reading), IReadOnlyList<int>> FindByKeys(
            IReadOnlyCollection<(string Surface, string Reading)> keys)
            => keys
                .Where(entries.ContainsKey)
                .ToDictionary(key => key, key => (IReadOnlyList<int>)entries[key]);
    }

    private sealed class EmptyWordPitchLookup : IWordPitchLookup
    {
        public IReadOnlyList<int> FindWordPitch(Token source, string reading) => [];
    }
}
