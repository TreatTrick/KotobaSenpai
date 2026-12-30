using KotobaSenpai.Core.Dictionary;
using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.Japanese;
using KotobaSenpai.Core.Tokenization;
using KotobaSenpai.Core.WordGrouping;

namespace KotobaSenpai.Core.Tests.WordGrouping;

public sealed class WordPitchResolverTests
{
    [Fact]
    public void ResolveWithReadingOverrides_does_not_mutate_input_and_recomputes_adjacent_particle_only()
    {
        var host = new GroupedWord(
            new Token("額", "額", "額", "ガク", "ガク", "ガク", new("名詞", "普通名詞", "", ""), "*", "*", "0", 0, "C1", "*"),
            new ScreenRect(0, 0, 20, 20)).WithSegment("s0-0", 0);
        var particle = new GroupedWord(
            new Token("に", "に", "に", "ニ", "ニ", "ニ", new("助詞", "格助詞", "", ""), "*", "*", "*", 1, "名詞%F1", "*"),
            new ScreenRect(20, 0, 20, 20)).WithSegment("s0-0", 1);
        var dictionary = new StubPitchDictionary(new()
        {
            [("額", "がく")] = [0, 2],
            [("額", "ひたい")] = [0],
        });
        var resolver = new WordPitchResolver(dictionary, new EmptyWordPitchLookup());

        var initial = resolver.Resolve([host, particle]);
        Assert.Equal([false, true], initial[0].PhrasePitch!.HighMorae);
        Assert.Equal([true], initial[1].PhrasePitch!.HighMorae);
        Assert.True(initial[1].PhrasePitch!.EndsHeibanPhrase);

        var snapshot = initial.ToArray();
        var updated = resolver.ResolveWithReadingOverrides(
            initial,
            new Dictionary<(string SegmentId, int SpanIndex), (string Headword, string Reading)>
            {
                [("s0-0", 0)] = ("額", "ひたい"),
            });

        // Original input list remains untouched.
        Assert.Equal("ガク", initial[0].Reading);
        Assert.Equal(snapshot[0].PhrasePitch!.HighMorae, initial[0].PhrasePitch!.HighMorae);
        Assert.Equal(snapshot[1].PhrasePitch!.HighMorae, initial[1].PhrasePitch!.HighMorae);

        // Updated list recomputes the accentual phrase across the whole sentence.
        Assert.Equal("ひたい", updated[0].Reading);
        Assert.Equal([false, true, true], updated[0].PhrasePitch!.HighMorae);
        Assert.False(updated[0].PhrasePitch!.EndsHeibanPhrase);
        Assert.Equal([true], updated[1].PhrasePitch!.HighMorae);
        Assert.True(updated[1].PhrasePitch!.EndsHeibanPhrase);
    }

    [Fact]
    public void ResolveWithReadingOverrides_does_not_attach_non_adjacent_overridden_words()
    {
        var firstHost = new GroupedWord(
            new Token("額", "額", "額", "ガク", "ガク", "ガク", new("名詞", "普通名詞", "", ""), "*", "*", "0", 0, "C1", "*"),
            new ScreenRect(0, 0, 20, 20)).WithSegment("s0-0", 0);
        var particle = new GroupedWord(
            new Token("に", "に", "に", "ニ", "ニ", "ニ", new("助詞", "格助詞", "", ""), "*", "*", "*", 1, "名詞%F1", "*"),
            new ScreenRect(20, 0, 20, 20)).WithSegment("s0-0", 1);
        var middleNoun = new GroupedWord(
            new Token("汗", "汗", "汗", "アセ", "アセ", "アセ", new("名詞", "普通名詞", "", ""), "*", "*", "1", 2, "C1", "*"),
            new ScreenRect(40, 0, 20, 20)).WithSegment("s0-0", 2);
        var trailingParticle = new GroupedWord(
            new Token("を", "を", "を", "ヲ", "ヲ", "オ", new("助詞", "格助詞", "", ""), "*", "*", "*", 3, "名詞%F1", "*"),
            new ScreenRect(60, 0, 20, 20)).WithSegment("s0-0", 3);
        var dictionary = new StubPitchDictionary(new()
        {
            [("額", "がく")] = [2],
            [("額", "ひたい")] = [0],
            [("汗", "あせ")] = [1],
        });
        var resolver = new WordPitchResolver(dictionary, new EmptyWordPitchLookup());

        var initial = resolver.Resolve([firstHost, particle, middleNoun, trailingParticle]);
        var updated = resolver.ResolveWithReadingOverrides(
            initial,
            new Dictionary<(string SegmentId, int SpanIndex), (string Headword, string Reading)>
            {
                [("s0-0", 0)] = ("額", "ひたい"),
                [("s0-0", 3)] = ("を", "お"),
            });

        // First host and its adjacent particle link into one 4-mora phrase (ひたい + に), never across the intervening noun.
        Assert.Equal(4, updated[0].PhrasePitch!.PhraseMoraCount);
        Assert.Equal([false, true, true], updated[0].PhrasePitch!.HighMorae);
        Assert.Equal([true], updated[1].PhrasePitch!.HighMorae);
        Assert.True(updated[1].PhrasePitch!.EndsHeibanPhrase);
        // Overridden trailing particle does not carry an unrelated phrase contour from index 0.
        Assert.Null(updated[3].PhrasePitch);
    }

    [Fact]
    public void Phrase_group_hint_prefers_dictionary_over_neural_fallback_even_without_overrides()
    {
        var first = new GroupedWord(
            new Token("赤", "赤", "赤", "アカ", "アカ", "アカ", new("名詞", "普通名詞", "一般", ""), "*", "*", "1", 0, "C1", "*"),
            new ScreenRect(0, 0, 20, 20)).WithSegment("s0-0", 0);
        var second = new GroupedWord(
            new Token("子", "子", "子", "コ", "コ", "コ", new("名詞", "普通名詞", "一般", ""), "*", "*", "0", 1, "C4", "*"),
            new ScreenRect(20, 0, 20, 20)).WithSegment("s0-0", 1);
        var dictionary = new StubPitchDictionary(new()
        {
            [("赤子", "あかご")] = [0],
            [("赤子", "あかこ")] = [2],
        });
        var neural = new StubNeuralPredictor(accentPosition: 1, confidence: 0.99f);
        var resolver = new WordPitchResolver(dictionary, new EmptyWordPitchLookup(), neural);

        var initial = resolver.Resolve([first, second]);
        var updated = resolver.ResolveWithReadingOverrides(
            initial,
            new Dictionary<(string SegmentId, int SpanIndex), (string Headword, string Reading)>(),
            [new ProsodyPhraseGroupHint("s0-0", 0, 1)]);

        Assert.Equal(0, neural.CompoundCalls);
        Assert.Equal(2, updated[0].PhrasePitch!.PhraseAccentPosition);
        Assert.Equal(2, updated[1].PhrasePitch!.PhraseAccentPosition);
    }

    [Fact]
    public void Phrase_group_hint_uses_morphological_rules_before_neural_fallback()
    {
        var first = new GroupedWord(
            new Token("食べ", "食べる", "食べる", "タベ", "タベル", "タベ", new("動詞", "一般", "", ""), "下一段-バ行", "連用形-一般", "2", 0, "C1", "*"),
            new ScreenRect(0, 0, 40, 20)).WithSegment("s0-0", 0);
        var second = new GroupedWord(
            new Token("過ぎる", "過ぎる", "過ぎる", "スギル", "スギル", "スギル", new("動詞", "非自立可能", "", ""), "上一段-ガ行", "終止形-一般", "2", 2, "C1", "*"),
            new ScreenRect(40, 0, 60, 20)).WithSegment("s0-0", 1);
        var neural = new StubNeuralPredictor(accentPosition: 1, confidence: 0.99f);
        var resolver = new WordPitchResolver(new StubPitchDictionary([]), new EmptyWordPitchLookup(), neural);

        var initial = resolver.Resolve([first, second]);
        Assert.Null(initial[0].PhrasePitch);
        Assert.Null(initial[1].PhrasePitch);

        var updated = resolver.ResolveWithReadingOverrides(
            initial,
            new Dictionary<(string SegmentId, int SpanIndex), (string Headword, string Reading)>(),
            [new ProsodyPhraseGroupHint("s0-0", 0, 1)]);

        Assert.Equal(0, neural.CompoundCalls);
        Assert.Equal(4, updated[0].PhrasePitch!.PhraseAccentPosition);
        Assert.Equal(5, updated[0].PhrasePitch!.PhraseMoraCount);
        Assert.Equal(4, updated[1].PhrasePitch!.PhraseAccentPosition);
    }

    [Fact]
    public void All_nominal_oov_phrase_group_skips_c4_uses_neural_fallback_clears_stale_ap_and_attaches_particle()
    {
        var ao = new GroupedWord(
            new Token("青", "青", "青", "アオ", "アオ", "アオ", new("名詞", "普通名詞", "一般", ""), "*", "*", "1", 0, "C1", "*"),
            new ScreenRect(0, 0, 20, 20)).WithSegment("s0-0", 0);
        var ko = new GroupedWord(
            new Token("子", "子", "子", "コ", "コ", "コ", new("名詞", "普通名詞", "一般", ""), "*", "*", "0", 1, "C4", "*"),
            new ScreenRect(20, 0, 20, 20)).WithSegment("s0-0", 1);
        var wa = new GroupedWord(
            new Token("は", "は", "は", "ワ", "ハ", "ワ", new("助詞", "係助詞", "", ""), "*", "*", "*", 2, "動詞%F2@0,名詞%F1,形容詞%F2@-1", "*"),
            new ScreenRect(40, 0, 20, 20)).WithSegment("s0-0", 2);
        var neural = new StubNeuralPredictor(accentPosition: 1, confidence: 0.517f);
        var resolver = new WordPitchResolver(new StubPitchDictionary([]), new EmptyWordPitchLookup(), neural);

        // Local phase leaves 青 standalone and links 子 + は into a stale heiban AP.
        var initial = resolver.Resolve([ao, ko, wa]);
        Assert.Null(initial[0].PhrasePitch);
        Assert.Equal(0, initial[1].PhrasePitch!.PhraseAccentPosition);
        Assert.Equal(0, initial[2].PhrasePitch!.PhraseAccentPosition);

        var updated = resolver.ResolveWithReadingOverrides(
            initial,
            new Dictionary<(string SegmentId, int SpanIndex), (string Headword, string Reading)>(),
            [new ProsodyPhraseGroupHint("s0-0", 0, 1)]);

        Assert.Equal(1, neural.CompoundCalls);
        Assert.All(updated, word =>
        {
            Assert.NotNull(word.PhrasePitch);
            Assert.Equal(1, word.PhrasePitch!.PhraseAccentPosition);
            Assert.Equal(4, word.PhrasePitch.PhraseMoraCount);
            Assert.False(word.PhrasePitch.EndsHeibanPhrase);
        });
        Assert.Equal([true, false], updated[0].PhrasePitch!.HighMorae);
        Assert.Equal([false], updated[1].PhrasePitch!.HighMorae);
        Assert.Equal([false], updated[2].PhrasePitch!.HighMorae);
    }

    [Fact]
    public void Already_unified_local_phrase_and_case_particle_idiom_are_not_overwritten_by_group_hint()
    {
        var konmake = new GroupedWord(
            new Token("根負け", "根負け", "根負け", "コンマケ", "コンマケ", "コンマケ", new("名詞", "普通名詞", "サ変可能", ""), "*", "*", "0", 0, "C2", "*"),
            new ScreenRect(0, 0, 60, 20)).WithSegment("s0-0", 0);
        var shite = new GroupedWord(
            new LookupSpan(
                [
                    new Token("し", "為る", "為る", "シ", "スル", "シ", new("動詞", "非自立可能", "", ""), "サ行変格", "連用形-一般", "0", 3, "C5", "*"),
                    new Token("て", "て", "て", "テ", "テ", "テ", new("助詞", "接続助詞", "", ""), "*", "*", "*", 4, "動詞%F1,形容詞%F2@-1", "*"),
                ],
                "為る",
                []),
            new ScreenRect(60, 0, 40, 20))
        {
            SpanPitch = new("して", [0], SpanPitchSource.MorphologicalRule),
        }.WithSegment("s0-0", 1);
        var iru = new GroupedWord(
            new Token("いる", "居る", "居る", "イル", "イル", "イル", new("動詞", "非自立可能", "", ""), "上一段-ア行", "終止形-一般", "0", 5, "C4", "*"),
            new ScreenRect(100, 0, 40, 20)).WithSegment("s0-0", 2);
        var neural = new StubNeuralPredictor(accentPosition: 3, confidence: 0.99f);
        var resolver = new WordPitchResolver(new StubPitchDictionary([]), new EmptyWordPitchLookup(), neural);

        var local = resolver.Resolve([konmake, shite, iru]);
        var afterHint = resolver.ResolveWithReadingOverrides(
            local,
            new Dictionary<(string SegmentId, int SpanIndex), (string Headword, string Reading)>(),
            [new ProsodyPhraseGroupHint("s0-0", 0, 2)]);

        Assert.Equal(0, neural.CompoundCalls);
        Assert.All(afterHint, w => Assert.Equal(0, w.PhrasePitch!.PhraseAccentPosition));

        // Case-particle idiom 頭 + を + 垂れる must be rejected by the boundary guard.
        var atama = new GroupedWord(
            new Token("頭", "頭", "頭", "アタマ", "アタマ", "アタマ", new("名詞", "普通名詞", "一般", ""), "*", "*", "3", 0, "C1", "*"),
            new ScreenRect(0, 0, 20, 20)).WithSegment("s1-0", 0);
        var wo = new GroupedWord(
            new Token("を", "を", "を", "ヲ", "ヲ", "オ", new("助詞", "格助詞", "", ""), "*", "*", "*", 1, "名詞%F1", "*"),
            new ScreenRect(20, 0, 20, 20)).WithSegment("s1-0", 1);
        var tareru = new GroupedWord(
            new Token("垂れる", "垂れる", "垂れる", "タレル", "タレル", "タレル", new("動詞", "一般", "", ""), "下一段-ラ行", "終止形-一般", "2", 2, "C1", "*"),
            new ScreenRect(40, 0, 60, 20)).WithSegment("s1-0", 2);

        var idiomLocal = resolver.Resolve([atama, wo, tareru]);
        var idiomAfter = resolver.ResolveWithReadingOverrides(
            idiomLocal,
            new Dictionary<(string SegmentId, int SpanIndex), (string Headword, string Reading)>(),
            [new ProsodyPhraseGroupHint("s1-0", 0, 2)]);

        Assert.Equal(0, neural.CompoundCalls);
        Assert.Equal(4, idiomAfter[0].PhrasePitch!.PhraseMoraCount);
        Assert.Equal(4, idiomAfter[1].PhrasePitch!.PhraseMoraCount);
        Assert.Null(idiomAfter[2].PhrasePitch);
    }

    [Fact]
    public void Llm_group_hints_protect_cross_span_phrase_segments_and_non_te_conjunctive_particles()
    {
        // [可決, されつつある] is already bridged locally via PhraseSegments and must not call PredictCompound.
        var kaketsu = new GroupedWord(
            new Token("可決", "可決", "可決", "カケツ", "カケツ", "カケツ",
                new("名詞", "普通名詞", "サ変可能", ""), "*", "*", "0", 0, "C2", "*"),
            new ScreenRect(0, 0, 40, 20)).WithSegment("s0-0", 0);
        var saretsutsuaru = new GroupedWord(
            new LookupSpan(
                [
                    new Token("さ", "為る", "する", "サ", "スル", "サ",
                        new("動詞", "非自立可能", "", ""), "サ行変格", "未然形-サ", "0", 2, "C5", "*"),
                    new Token("れ", "れる", "れる", "レ", "レル", "レ",
                        new("助動詞", "*", "", ""), "助動詞-レル", "連用形-一般", "*", 3, "動詞%F3@1", "M4@1"),
                    new Token("つつ", "つつ", "つつ", "ツツ", "ツツ", "ツツ",
                        new("助詞", "接続助詞", "", ""), "*", "*", "*", 4, "動詞%F4@1", "*"),
                    new Token("ある", "有る", "ある", "アル", "アル", "アル",
                        new("動詞", "非自立可能", "", ""), "五段-ラ行", "連体形-一般", "1", 6, "C3", "*"),
                ],
                "されつつある",
                []),
            new ScreenRect(40, 0, 120, 20)).WithSegment("s0-0", 1);

        var neural = new StubNeuralPredictor(accentPosition: 6, confidence: 0.99f);
        var resolver = new WordPitchResolver(new StubPitchDictionary([]), new EmptyWordPitchLookup(), neural);

        var local = resolver.Resolve([kaketsu, saretsutsuaru]);
        var afterHint = resolver.ResolveWithReadingOverrides(
            local,
            new Dictionary<(string SegmentId, int SpanIndex), (string Headword, string Reading)>(),
            [new ProsodyPhraseGroupHint("s0-0", 0, 1)]);

        Assert.Equal(0, neural.CompoundCalls);
        Assert.Equal(6, afterHint[0].PhrasePitch!.PhraseAccentPosition);
        Assert.Equal(7, afterHint[0].PhrasePitch!.PhraseMoraCount);
        Assert.Collection(afterHint[1].PhraseSegments,
            sa => Assert.Equal([true], sa.Pitch!.HighMorae),
            re => Assert.Equal([true], re.Pitch!.HighMorae),
            tsutsu => Assert.Equal([true, false], tsutsu.Pitch!.HighMorae),
            aru =>
            {
                Assert.Equal(1, aru.Pitch!.PhraseAccentPosition);
                Assert.Equal([true, false], aru.Pitch.HighMorae);
            });

        // Split-span [可決, され, つつ, あった] must be rejected because つつ is a non-て/で 接続助詞.
        var splitKaketsu = new GroupedWord(
            new Token("可決", "可決", "可決", "カケツ", "カケツ", "カケツ",
                new("名詞", "普通名詞", "サ変可能", ""), "*", "*", "0", 0, "C2", "*"),
            new ScreenRect(0, 0, 40, 20)).WithSegment("s1-0", 0);
        var splitSare = new GroupedWord(
            new LookupSpan(
                [
                    new Token("さ", "為る", "する", "サ", "スル", "サ",
                        new("動詞", "非自立可能", "", ""), "サ行変格", "未然形-サ", "0", 2, "C5", "*"),
                    new Token("れ", "れる", "れる", "レ", "レル", "レ",
                        new("助動詞", "*", "", ""), "助動詞-レル", "連用形-一般", "*", 3, "動詞%F3@1", "M4@1"),
                ],
                "され",
                []),
            new ScreenRect(40, 0, 40, 20)).WithSegment("s1-0", 1);
        var splitTsutsu = new GroupedWord(
            new Token("つつ", "つつ", "つつ", "ツツ", "ツツ", "ツツ",
                new("助詞", "接続助詞", "", ""), "*", "*", "*", 4, "動詞%F4@1", "*"),
            new ScreenRect(80, 0, 40, 20)).WithSegment("s1-0", 2);
        var splitAtta = new GroupedWord(
            new LookupSpan(
                [
                    new Token("あっ", "有る", "ある", "アッ", "アル", "アッ",
                        new("動詞", "非自立可能", "", ""), "五段-ラ行", "連用形-促音便", "1", 6, "C3", "*"),
                    new Token("た", "た", "た", "タ", "タ", "タ",
                        new("助動詞", "*", "", ""), "助動詞-タ", "終止形-一般", "*", 8, "動詞%F2@1,形容詞%F4@-2", "*"),
                ],
                "あった",
                []),
            new ScreenRect(120, 0, 60, 20)).WithSegment("s1-0", 3);

        var splitLocal = resolver.Resolve([splitKaketsu, splitSare, splitTsutsu, splitAtta]);
        var splitAfter = resolver.ResolveWithReadingOverrides(
            splitLocal,
            new Dictionary<(string SegmentId, int SpanIndex), (string Headword, string Reading)>(),
            [new ProsodyPhraseGroupHint("s1-0", 0, 3)]);

        Assert.Equal(0, neural.CompoundCalls);
        Assert.Equal(6, splitAfter[0].PhrasePitch!.PhraseAccentPosition);
        Assert.Equal(7, splitAfter[0].PhrasePitch!.PhraseMoraCount);
        Assert.Equal(6, splitAfter[1].PhrasePitch!.PhraseAccentPosition);
        Assert.Equal(6, splitAfter[2].PhrasePitch!.PhraseAccentPosition);
        Assert.Null(splitAfter[3].PhrasePitch);
        Assert.NotNull(splitAfter[3].SpanPitch);
        Assert.Equal(1, splitAfter[3].SpanPitch!.Positions[0]);
    }

    [Fact]
    public void Llm_group_hint_clears_stale_phrase_segments_and_reattaches_leading_particle_prefix()
    {
        var ao = new GroupedWord(
            new Token("青", "青", "青", "アオ", "アオ", "アオ",
                new("名詞", "普通名詞", "一般", ""), "*", "*", "1", 0, "C1", "*"),
            new ScreenRect(0, 0, 20, 20)).WithSegment("s0-0", 0);
        var ko = new GroupedWord(
            new Token("子", "子", "子", "コ", "コ", "コ",
                new("名詞", "普通名詞", "一般", ""), "*", "*", "0", 1, "C4", "*"),
            new ScreenRect(20, 0, 20, 20)).WithSegment("s0-0", 1);
        var shikanai = new GroupedWord(
            new LookupSpan(
                [
                    new Token("しか", "しか", "しか", "シカ", "シカ", "シカ",
                        new("助詞", "副助詞", "", ""), "*", "*", "*", 2, "動詞%F2@0,名詞%F2@1", "*"),
                    new Token("ない", "無い", "ない", "ナイ", "ナイ", "ナイ",
                        new("形容詞", "非自立可能", "", ""), "形容詞", "終止形-一般", "1", 4, "C3", "*"),
                ],
                "しかない",
                []),
            new ScreenRect(40, 0, 80, 20)).WithSegment("s0-0", 2);

        var neural = new StubNeuralPredictor(accentPosition: 1, confidence: 0.70f);
        var resolver = new WordPitchResolver(new StubPitchDictionary([]), new EmptyWordPitchLookup(), neural);

        // Local phase attaches 子[0] + しか (F2@1 -> 2) across the left edge of しかない.
        var local = resolver.Resolve([ao, ko, shikanai]);
        Assert.Null(local[0].PhrasePitch);
        Assert.Equal(2, local[1].PhrasePitch!.PhraseAccentPosition);
        Assert.Equal(3, local[1].PhrasePitch!.PhraseMoraCount);
        Assert.Collection(local[2].PhraseSegments,
            shika => Assert.Equal([true, false], shika.Pitch!.HighMorae),
            nai => Assert.Equal([true, false], nai.Pitch!.HighMorae));

        // Applying LLM group [青, 子] clears stale 子↔しか, unifies 青子[1], and re-attaches しか -> [1] across 5 morae.
        var updated = resolver.ResolveWithReadingOverrides(
            local,
            new Dictionary<(string SegmentId, int SpanIndex), (string Headword, string Reading)>(),
            [new ProsodyPhraseGroupHint("s0-0", 0, 1)]);

        Assert.Equal(1, neural.CompoundCalls);
        Assert.Equal(1, updated[0].PhrasePitch!.PhraseAccentPosition);
        Assert.Equal(5, updated[0].PhrasePitch!.PhraseMoraCount);
        Assert.Equal([true, false], updated[0].PhrasePitch!.HighMorae);
        Assert.Equal(1, updated[1].PhrasePitch!.PhraseAccentPosition);
        Assert.Equal(5, updated[1].PhrasePitch!.PhraseMoraCount);
        Assert.Equal([false], updated[1].PhrasePitch!.HighMorae);
        Assert.Null(updated[2].PhrasePitch);
        Assert.Collection(updated[2].PhraseSegments,
            shika =>
            {
                Assert.Equal(1, shika.Pitch!.PhraseAccentPosition);
                Assert.Equal(3, shika.Pitch.PhraseMoraOffset);
                Assert.Equal(5, shika.Pitch.PhraseMoraCount);
                Assert.Equal([false, false], shika.Pitch.HighMorae);
            },
            nai =>
            {
                Assert.Equal(1, nai.Pitch!.PhraseAccentPosition);
                Assert.Equal(0, nai.Pitch.PhraseMoraOffset);
                Assert.Equal(2, nai.Pitch.PhraseMoraCount);
                Assert.Equal([true, false], nai.Pitch.HighMorae);
            });
    }

    [Fact]
    public void Llm_group_hint_uses_layer3_c1_for_nominal_compound_without_calling_neural_compound_fallback()
    {
        var goji = new GroupedWord(
            new LookupSpan(
                [
                    new Token("五", "五", "五", "ゴ", "ゴ", "ゴ", new("名詞", "数詞", "", ""), "*", "*", "1", 0, "C3", "*"),
                    new Token("時", "時", "時", "ジ", "ジ", "ジ", new("名詞", "普通名詞", "助数詞可能", ""), "*", "*", "1", 1, "C3", "*"),
                ],
                "五時",
                []),
            new ScreenRect(0, 0, 40, 20)).WithSegment("s0-0", 0);
        var igo = new GroupedWord(
            new Token("以後", "以後", "以後", "イゴ", "イゴ", "イゴ", new("名詞", "普通名詞", "副詞可能", ""), "*", "*", "1", 2, "C1", "*"),
            new ScreenRect(40, 0, 40, 20)).WithSegment("s0-0", 1);
        var wa = new GroupedWord(
            new Token("は", "は", "は", "ワ", "ハ", "ワ", new("助詞", "係助詞", "", ""), "*", "*", "*", 4, "動詞%F2@0,名詞%F1,形容詞%F2@-1", "*"),
            new ScreenRect(80, 0, 20, 20)).WithSegment("s0-0", 2);

        var neural = new StubNeuralPredictor(accentPosition: 0, confidence: 0.99f);
        var resolver = new WordPitchResolver(new StubPitchDictionary([]), new EmptyWordPitchLookup(), neural);

        var initial = resolver.Resolve([goji, igo, wa]);
        var updated = resolver.ResolveWithReadingOverrides(
            initial,
            new Dictionary<(string SegmentId, int SpanIndex), (string Headword, string Reading)>(),
            [new ProsodyPhraseGroupHint("s0-0", 0, 1)]);

        Assert.Equal(0, neural.CompoundCalls);
        Assert.Equal(3, updated[0].PhrasePitch!.PhraseAccentPosition);
        Assert.Equal(5, updated[0].PhrasePitch!.PhraseMoraCount);
        Assert.Equal([false, true], updated[0].PhrasePitch!.HighMorae);
        Assert.Equal([true, false], updated[1].PhrasePitch!.HighMorae);
        Assert.Equal([false], updated[2].PhrasePitch!.HighMorae);
    }

    [Fact]
    public void Sentence_nominal_merge_does_not_overwrite_already_unified_llm_phrase_group()
    {
        var first = new GroupedWord(
            new Token("テスト", "テスト", "テスト", "テスト", "テスト", "テスト", new("名詞", "普通名詞", "一般", ""), "*", "*", "1", 0, "C1", "*"),
            new ScreenRect(0, 0, 60, 20)).WithSegment("s0-0", 0);
        var second = new GroupedWord(
            new Token("画面", "画面", "画面", "ガメン", "ガメン", "ガメン", new("名詞", "普通名詞", "一般", ""), "*", "*", "1", 3, "C1", "*"),
            new ScreenRect(60, 0, 40, 20)).WithSegment("s0-0", 1);

        var neural = new CountingSentenceNeuralPredictor(
            phraseGroupAccent: 4,
            sentencePrediction: new NeuralSentencePrediction(
                [0, 0, 0, 1, 1, 1],
                [],
                [1.0f, 0.01f, 0.01f, 0.01f, 0.01f, 0.01f]));

        // Pre-unified via LLM group hint ([2]) using dictionary entry.
        var dict = new StubPitchDictionary(new() { [("テスト画面", "てすとがめん")] = [2] });
        var withDictResolver = new WordPitchResolver(dict, new EmptyWordPitchLookup(), neural);
        var updated = withDictResolver.ResolveWithReadingOverrides(
            [first, second],
            new Dictionary<(string SegmentId, int SpanIndex), (string Headword, string Reading)>(),
            [new ProsodyPhraseGroupHint("s0-0", 0, 1)]);

        // Once the pair is already contiguous, Step A must fast-path out and keep [2] instead of C1 ([4]).
        Assert.Equal(0, neural.SentenceCalls);
        Assert.Equal(2, updated[0].PhrasePitch!.PhraseAccentPosition);
        Assert.Equal(2, updated[1].PhrasePitch!.PhraseAccentPosition);

        // Re-running with the same dictionary-backed resolver keeps [2] intact and still skips Step A.
        var untouched = withDictResolver.ResolveWithReadingOverrides(
            updated,
            new Dictionary<(string SegmentId, int SpanIndex), (string Headword, string Reading)>(),
            [new ProsodyPhraseGroupHint("s0-0", 0, 1)]);
        Assert.Equal(0, neural.SentenceCalls);
        Assert.Equal(2, untouched[0].PhrasePitch!.PhraseAccentPosition);
        Assert.Equal(2, untouched[1].PhrasePitch!.PhraseAccentPosition);
    }

    private sealed class CountingSentenceNeuralPredictor(
        int phraseGroupAccent,
        NeuralSentencePrediction sentencePrediction) : INeuralPitchPredictor
    {
        public int SentenceCalls { get; private set; }
        public bool IsAvailable => true;
        public float PhraseConfidenceThreshold => 0.94f;
        public float CompoundConfidenceThreshold => 0.90f;
        public float GroupCompoundConfidenceThreshold => 0.50f;
        public NeuralSentencePrediction? PredictSentence(IReadOnlyList<Token> tokens)
        {
            SentenceCalls++;
            return sentencePrediction;
        }
        public NeuralCompoundPrediction? PredictCompound(IReadOnlyList<Token> tokens)
            => new(phraseGroupAccent, 0.99f);
    }

    private sealed class StubNeuralPredictor(int accentPosition, float confidence) : INeuralPitchPredictor
    {
        public int CompoundCalls { get; private set; }
        public bool IsAvailable => true;
        public float PhraseConfidenceThreshold => 0.96f;
        public float CompoundConfidenceThreshold => 0.85f;
        public float GroupCompoundConfidenceThreshold => 0.50f;
        public NeuralSentencePrediction? PredictSentence(IReadOnlyList<Token> tokens) => null;
        public NeuralCompoundPrediction? PredictCompound(IReadOnlyList<Token> tokens)
        {
            CompoundCalls++;
            return new NeuralCompoundPrediction(accentPosition, confidence);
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
