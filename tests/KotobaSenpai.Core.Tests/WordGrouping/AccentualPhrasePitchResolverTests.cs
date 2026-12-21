using KotobaSenpai.Core.Dictionary;
using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.Japanese;
using KotobaSenpai.Core.Tokenization;
using KotobaSenpai.Core.WordGrouping;

namespace KotobaSenpai.Core.Tests.WordGrouping;

public sealed class AccentualPhrasePitchResolverTests
{
    [Fact]
    public void Distinguishes_odaka_and_heiban_hosts_before_case_particle()
    {
        var words = new[]
        {
            Noun("花", "ハナ", "2", 0, "s0-0"),
            Particle("が", "ガ", "名詞%F1,動詞%F1", 1, "s0-0"),
            Noun("鼻", "ハナ", "0", 3, "s1-0"),
            Particle("が", "ガ", "名詞%F1,動詞%F1", 4, "s1-0"),
        };

        AccentualPhrasePitchResolver.ApplyTo(words);

        // Odaka 花[2] + が -> [2] (L H ↓ L)
        Assert.NotNull(words[0].PhrasePitch);
        Assert.Equal([false, true], words[0].PhrasePitch!.HighMorae);
        Assert.False(words[0].PhrasePitch!.EndsHeibanPhrase);
        Assert.NotNull(words[1].PhrasePitch);
        Assert.Equal([false], words[1].PhrasePitch!.HighMorae);
        Assert.False(words[1].PhrasePitch!.EndsHeibanPhrase);

        // Heiban 鼻[0] + が -> [0] (L H H, heiban bar only on が)
        Assert.NotNull(words[2].PhrasePitch);
        Assert.Equal([false, true], words[2].PhrasePitch!.HighMorae);
        Assert.False(words[2].PhrasePitch!.EndsHeibanPhrase);
        Assert.NotNull(words[3].PhrasePitch);
        Assert.Equal([true], words[3].PhrasePitch!.HighMorae);
        Assert.True(words[3].PhrasePitch!.EndsHeibanPhrase);
    }

    [Fact]
    public void Applies_particle_sandhi_and_chains_multiple_contiguous_function_words()
    {
        var tokyoPhrase = new[]
        {
            Noun("東京", "トウキョウ", "0", 0, "s0-0"),
            Particle("まで", "マデ", "名詞%F2@1,動詞%F2@1", 2, "s0-0"),
            Particle("に", "ニ", "名詞%F1,動詞%F1", 4, "s0-0"),
        };
        AccentualPhrasePitchResolver.ApplyTo(tokyoPhrase);

        // 東京(とうきょう, 4 morae)[0] + まで(F2@1 -> 5) + に(F1 -> 5)
        Assert.Equal([false, true, true, true], tokyoPhrase[0].PhrasePitch!.HighMorae);
        Assert.Equal([true, false], tokyoPhrase[1].PhrasePitch!.HighMorae);
        Assert.Equal([false], tokyoPhrase[2].PhrasePitch!.HighMorae);
        Assert.All(tokyoPhrase, w => Assert.Equal(5, w.PhrasePitch!.PhraseAccentPosition));
        Assert.All(tokyoPhrase, w => Assert.Equal(7, w.PhrasePitch!.PhraseMoraCount));

        var kyotoPhrase = new[]
        {
            Noun("京都", "キョウト", "1", 0, "s0-0"),
            Particle("まで", "マデ", "名詞%F2@1,動詞%F2@1", 2, "s0-0"),
        };
        AccentualPhrasePitchResolver.ApplyTo(kyotoPhrase);

        Assert.Equal([true, false, false], kyotoPhrase[0].PhrasePitch!.HighMorae);
        Assert.Equal([false, false], kyotoPhrase[1].PhrasePitch!.HighMorae);
        Assert.Equal(1, kyotoPhrase[0].PhrasePitch!.PhraseAccentPosition);
    }

    [Fact]
    public void Attaches_particles_and_auxiliaries_like_dake_kurai_and_desu()
    {
        var words = new[]
        {
            Noun("私", "ワタシ", "0", 0, "s0-0"),
            Particle("だけ", "ダケ", "名詞%F2@1", 1, "s0-0"),
            Noun("これ", "コレ", "0", 4, "s1-0"),
            Particle("くらい", "クライ", "名詞%F2@1", 6, "s1-0"),
            Noun("学生", "ガクセイ", "0", 10, "s2-0"),
            Aux("です", "デス", "助動詞-デス", "名詞%F2@1", 12, "s2-0"),
        };

        AccentualPhrasePitchResolver.ApplyTo(words);

        // 私(3 morae)[0] + だけ(F2@1 -> 4)
        Assert.Equal([false, true, true], words[0].PhrasePitch!.HighMorae);
        Assert.Equal([true, false], words[1].PhrasePitch!.HighMorae);
        // これ(2 morae)[0] + くらい(F2@1 -> 3)
        Assert.Equal([false, true], words[2].PhrasePitch!.HighMorae);
        Assert.Equal([true, false, false], words[3].PhrasePitch!.HighMorae);
        // 学生(4 morae)[0] + です(F2@1 -> 5)
        Assert.Equal([false, true, true, true], words[4].PhrasePitch!.HighMorae);
        Assert.Equal([true, false], words[5].PhrasePitch!.HighMorae);
    }

    [Fact]
    public void Breaks_on_offset_gaps_segment_boundaries_and_keeps_valid_prefix_when_later_particle_fails()
    {
        var gapWords = new[]
        {
            Noun("花", "ハナ", "2", 0, "s0-0"),
            Particle("が", "ガ", "名詞%F1", 2, "s0-0"), // gap at offset 1 (space/punctuation)
        };
        AccentualPhrasePitchResolver.ApplyTo(gapWords);
        Assert.All(gapWords, w => Assert.Null(w.PhrasePitch));

        var segmentWords = new[]
        {
            Noun("花", "ハナ", "2", 0, "s0-0"),
            Particle("が", "ガ", "名詞%F1", 1, "s1-0"),
        };
        AccentualPhrasePitchResolver.ApplyTo(segmentWords);
        Assert.All(segmentWords, w => Assert.Null(w.PhrasePitch));

        var prefixWords = new[]
        {
            Noun("東京", "トウキョウ", "0", 0, "s0-0"),
            Particle("まで", "マデ", "名詞%F2@1", 2, "s0-0"),
            Particle("ね", "ネ", "*", 4, "s0-0"),
        };
        AccentualPhrasePitchResolver.ApplyTo(prefixWords);
        Assert.NotNull(prefixWords[0].PhrasePitch);
        Assert.NotNull(prefixWords[1].PhrasePitch);
        Assert.Null(prefixWords[2].PhrasePitch);

        var firstUnsupported = new[]
        {
            Noun("花", "ハナ", "2", 0, "s0-0"),
            Particle("ね", "ネ", "*", 1, "s0-0"),
        };
        AccentualPhrasePitchResolver.ApplyTo(firstUnsupported);
        Assert.All(firstUnsupported, w => Assert.Null(w.PhrasePitch));
    }

    [Fact]
    public void Skips_unresolved_hosts_and_clears_stale_phrase_pitch()
    {
        var idiomTokens = new[]
        {
            new Token("頭", "頭", "頭", "アタマ", "アタマ", "アタマ", new("名詞", "普通名詞", "", ""), "", "", "2", 0),
            new Token("を", "を", "を", "ヲ", "ヲ", "オ", new("助詞", "格助詞", "", ""), "", "", "*", 1),
            new Token("垂れる", "垂れる", "垂れる", "タレル", "タレル", "タレル", new("動詞", "一般", "", ""), "", "", "2", 2),
        };
        var unresolvedIdiom = new GroupedWord(
            new LookupSpan(idiomTokens, "頭を垂れる", [], overriddenReading: "こうべをたれる"),
            new ScreenRect(0, 0, 60, 20)).WithSegmentId("s0-0");
        var particle = Particle("が", "ガ", "名詞%F1,動詞%F1", 4, "s0-0");
        var words = new[] { unresolvedIdiom, particle };
        AccentualPhrasePitchResolver.ApplyTo(words);
        Assert.All(words, w => Assert.Null(w.PhrasePitch));

        var resolvedPair = new[]
        {
            Noun("花", "ハナ", "2", 0, "s0-0"),
            Particle("が", "ガ", "名詞%F1", 1, "s0-0"),
        };
        AccentualPhrasePitchResolver.ApplyTo(resolvedPair);
        Assert.NotNull(resolvedPair[0].PhrasePitch);
        Assert.NotNull(resolvedPair[1].PhrasePitch);

        resolvedPair[0] = resolvedPair[0].WithOverriddenReading("はな");
        AccentualPhrasePitchResolver.ApplyTo(resolvedPair);
        Assert.All(resolvedPair, w => Assert.Null(w.PhrasePitch));
    }

    [Fact]
    public void Resolves_intra_span_phrase_segments_for_overridden_idioms_without_mutating_corrected_accents()
    {
        var bowed = new WordPitchResolver(new EmptyAccentDictionary(), new StubCandidateLookup([
                new WordPitchCandidate([0, 3], "0,3", "C2", "*", "*", "*"),
            ])).Resolve([new GroupedWord(
            new LookupSpan(
                [
                    new Token("頭", "頭", "頭", "アタマ", "アタマ", "アタマ", new("名詞", "普通名詞", "", ""), "*", "*", "2,3", 0, "C1", "*"),
                    new Token("を", "を", "を", "ヲ", "ヲ", "オ", new("助詞", "格助詞", "", ""), "*", "*", "*", 1, "動詞%F2@0,名詞%F1,形容詞%F2@-1", "*"),
                    new Token("垂れ", "垂れる", "垂れる", "タレ", "タレル", "タレ", new("動詞", "一般", "", ""), "下一段-ラ行", "連用形-一般", "2", 2, "C1", "M4@1"),
                    new Token("た", "た", "た", "タ", "タ", "タ", new("助動詞", "*", "", ""), "助動詞-タ", "終止形-一般", "*", 4, "動詞%F2@1,形容詞%F4@-2", "*"),
                ],
                "頭を垂れた",
                [],
                overriddenReading: "こうべをたれた"),
            new ScreenRect(0, 0, 100, 20))])[0];

        var shook = new WordPitchResolver(new EmptyAccentDictionary(), new StubCandidateLookup([
                new WordPitchCandidate([3, 1, 0], "3,1,0", "C2", "*", "*", "*"),
            ])).Resolve([new GroupedWord(
            new LookupSpan(
                [
                    new Token("頭", "頭", "頭", "アタマ", "アタマ", "アタマ", new("名詞", "普通名詞", "", ""), "*", "*", "2,3", 0, "C1", "*"),
                    new Token("を", "を", "を", "ヲ", "ヲ", "オ", new("助詞", "格助詞", "", ""), "*", "*", "*", 1, "動詞%F2@0,名詞%F1,形容詞%F2@-1", "*"),
                    new Token("振っ", "振る", "振る", "フッ", "フル", "フッ", new("動詞", "一般", "", ""), "五段-ラ行", "連用形-促音便", "0", 2, "C4", "*"),
                    new Token("た", "た", "た", "タ", "タ", "タ", new("助動詞", "*", "", ""), "助動詞-タ", "終止形-一般", "*", 4, "動詞%F2@1,形容詞%F4@-2", "*"),
                ],
                "頭を振った",
                [],
                overriddenReading: "かぶりをふった"),
            new ScreenRect(120, 0, 100, 20))])[0];

        var words = new[] { bowed, shook };
        AccentualPhrasePitchResolver.ApplyTo(words);

        // Lexical CorrectedPitchAccents stay untouched for hover popups.
        Assert.Equal([("頭", (int?)0), ("を", null), ("垂れた", 1)],
            words[0].CorrectedPitchAccents.Select(segment => (segment.Surface, segment.AccentPosition)));
        Assert.Collection(words[0].PhraseSegments,
            head =>
            {
                Assert.Equal("頭", head.Surface);
                Assert.Equal(0, head.SurfaceOffset);
                Assert.Equal([false, true, true], head.Pitch!.HighMorae);
                Assert.False(head.Pitch.EndsHeibanPhrase);
            },
            wo =>
            {
                Assert.Equal("を", wo.Surface);
                Assert.Equal(1, wo.SurfaceOffset);
                Assert.Equal([true], wo.Pitch!.HighMorae);
                Assert.True(wo.Pitch.EndsHeibanPhrase);
            },
            verb =>
            {
                Assert.Equal("垂れた", verb.Surface);
                Assert.Equal(2, verb.SurfaceOffset);
                Assert.Equal([true, false, false], verb.Pitch!.HighMorae);
                Assert.False(verb.Pitch.EndsHeibanPhrase);
            });

        Assert.Collection(words[1].PhraseSegments,
            head =>
            {
                Assert.Equal("頭", head.Surface);
                Assert.Equal([false, true, true], head.Pitch!.HighMorae);
                Assert.False(head.Pitch.EndsHeibanPhrase);
            },
            wo =>
            {
                Assert.Equal("を", wo.Surface);
                Assert.Equal([false], wo.Pitch!.HighMorae);
                Assert.False(wo.Pitch.EndsHeibanPhrase);
            },
            verb =>
            {
                Assert.Equal("振った", verb.Surface);
                Assert.Equal([false, true, true], verb.Pitch!.HighMorae);
                Assert.True(verb.Pitch.EndsHeibanPhrase);
            });
    }

    [Fact]
    public void Resolves_unoverridden_intra_span_phrase_segments_and_preserves_verb_amod_type()
    {
        var unoverriddenShook = new GroupedWord(
            new LookupSpan(
                [
                    new Token("頭", "頭", "頭", "アタマ", "アタマ", "アタマ", new("名詞", "普通名詞", "", ""), "*", "*", "2,3", 0, "C1", "*"),
                    new Token("を", "を", "を", "ヲ", "ヲ", "オ", new("助詞", "格助詞", "", ""), "*", "*", "*", 1, "動詞%F2@0,名詞%F1,形容詞%F2@-1", "*"),
                    new Token("振っ", "振る", "振る", "フッ", "フル", "フッ", new("動詞", "一般", "", ""), "五段-ラ行", "連用形-促音便", "0", 2, "C4", "*"),
                    new Token("た", "た", "た", "タ", "タ", "タ", new("助動詞", "*", "", ""), "助動詞-タ", "終止形-一般", "*", 4, "動詞%F2@1,形容詞%F4@-2", "*"),
                ],
                "頭を振った",
                []),
            new ScreenRect(0, 0, 100, 20));

        var unoverriddenBowed = new GroupedWord(
            new LookupSpan(
                [
                    new Token("頭", "頭", "頭", "アタマ", "アタマ", "アタマ", new("名詞", "普通名詞", "", ""), "*", "*", "2,3", 0, "C1", "*"),
                    new Token("を", "を", "を", "ヲ", "ヲ", "オ", new("助詞", "格助詞", "", ""), "*", "*", "*", 1, "動詞%F2@0,名詞%F1,形容詞%F2@-1", "*"),
                    new Token("垂れ", "垂れる", "垂れる", "タレ", "タレル", "タレ", new("動詞", "一般", "", ""), "下一段-ラ行", "連用形-一般", "2", 2, "C1", "M4@1"),
                    new Token("た", "た", "た", "タ", "タ", "タ", new("助動詞", "*", "", ""), "助動詞-タ", "終止形-一般", "*", 4, "動詞%F2@1,形容詞%F4@-2", "*"),
                ],
                "頭を垂れた",
                []),
            new ScreenRect(120, 0, 100, 20));

        var words = new[] { unoverriddenShook, unoverriddenBowed };
        AccentualPhrasePitchResolver.ApplyTo(words);

        Assert.Collection(words[0].PhraseSegments,
            head => Assert.Equal([false, true, false], head.Pitch!.HighMorae),
            wo => Assert.Equal([false], wo.Pitch!.HighMorae),
            stem =>
            {
                Assert.Equal([false, true], stem.Pitch!.HighMorae);
                Assert.False(stem.Pitch.EndsHeibanPhrase);
            },
            ta =>
            {
                Assert.Equal([true], ta.Pitch!.HighMorae);
                Assert.True(ta.Pitch.EndsHeibanPhrase);
            });

        // 垂れ(2, M4@1) + た must resolve to [1] (H↓LL) via ResolvePosition.
        Assert.Equal([true, false], words[1].PhraseSegments[2].Pitch!.HighMorae);
        Assert.Equal([false], words[1].PhraseSegments[3].Pitch!.HighMorae);
    }

    [Fact]
    public void Keeps_phrase_segments_empty_when_unverified_or_unattached_and_clears_stale_segments()
    {
        var unverifiedOverride = new GroupedWord(
            new LookupSpan(
                [
                    new Token("頭", "頭", "頭", "アタマ", "アタマ", "アタマ", new("名詞", "普通名詞", "", ""), "*", "*", "2", 0, "C1", "*"),
                    new Token("を", "を", "を", "ヲ", "ヲ", "オ", new("助詞", "格助詞", "", ""), "*", "*", "*", 1, "名詞%F1", "*"),
                ],
                "頭を",
                [],
                overriddenReading: "こうべを"),
            new ScreenRect(0, 0, 40, 20));

        var noAttachment = new GroupedWord(
            new LookupSpan(
                [
                    new Token("いい", "良い", "いい", "イイ", "イイ", "イー", new("形容詞", "非自立可能", "", ""), "形容詞", "連体形-一般", "1", 0, "C3", "*"),
                    new Token("天気", "天気", "天気", "テンキ", "テンキ", "テンキ", new("名詞", "普通名詞", "", ""), "*", "*", "1", 2, "C1", "*"),
                ],
                "いい天気",
                []),
            new ScreenRect(60, 0, 60, 20));

        var unsupportedLaterParticle = new GroupedWord(
            new LookupSpan(
                [
                    new Token("頭", "頭", "頭", "アタマ", "アタマ", "アタマ", new("名詞", "普通名詞", "", ""), "*", "*", "2", 0, "C1", "*"),
                    new Token("を", "を", "を", "ヲ", "ヲ", "オ", new("助詞", "格助詞", "", ""), "*", "*", "*", 1, "名詞%F1", "*"),
                    new Token("ね", "ね", "ね", "ネ", "ネ", "ネ", new("助詞", "終助詞", "", ""), "*", "*", "*", 2, "*", "*"),
                ],
                "頭をね",
                []),
            new ScreenRect(140, 0, 60, 20));

        var words = new[] { unverifiedOverride, noAttachment, unsupportedLaterParticle };
        AccentualPhrasePitchResolver.ApplyTo(words);

        Assert.Empty(words[0].PhraseSegments);
        Assert.Empty(words[1].PhraseSegments);
        Assert.Collection(words[2].PhraseSegments,
            head => Assert.Equal([false, true, false], head.Pitch!.HighMorae),
            wo => Assert.Equal([false], wo.Pitch!.HighMorae),
            ne => Assert.Null(ne.Pitch));

        words[2] = words[2].WithOverriddenReading("こうべをね");
        Assert.Empty(words[2].PhraseSegments);
        AccentualPhrasePitchResolver.ApplyTo(words);
        Assert.Empty(words[2].PhraseSegments);
    }

    [Fact]
    public void Connects_cross_span_prefixes_suffixes_and_merged_suffix_particle_spans()
    {
        var goKazokuTo = new[]
        {
            Prefix("ご", "ゴ", "P1", "*", 0, "s0-0"),
            Noun("家族", "カゾク", "1", 1, "s0-0"),
            Particle("と", "ト", "名詞%F1,動詞%F1,形容詞%F2@-1", 3, "s0-0"),
        };
        AccentualPhrasePitchResolver.ApplyTo(goKazokuTo);
        Assert.Equal([false], goKazokuTo[0].PhrasePitch!.HighMorae);
        Assert.Equal([true, false, false], goKazokuTo[1].PhrasePitch!.HighMorae);
        Assert.Equal([false], goKazokuTo[2].PhrasePitch!.HighMorae);
        Assert.All(goKazokuTo, w => Assert.Equal(2, w.PhrasePitch!.PhraseAccentPosition));

        var oSushi = new[]
        {
            Prefix("お", "オ", "P2", "*", 0, "s0-0"),
            Noun("寿司", "スシ", "2", 1, "s0-0"),
        };
        AccentualPhrasePitchResolver.ApplyTo(oSushi);
        Assert.Equal([false], oSushi[0].PhrasePitch!.HighMorae);
        Assert.Equal([true, true], oSushi[1].PhrasePitch!.HighMorae);
        Assert.All(oSushi, w => Assert.Equal(3, w.PhrasePitch!.PhraseAccentPosition));

        var misakiChanMo = new[]
        {
            Noun("美咲", "ミサキ", "0", 0, "s0-0"),
            Suffix("ちゃん", "チャン", "名詞的", "C3", 2, "s0-0"),
            Particle("も", "モ", "動詞%F2@-1,形容詞%F4@-2,名詞%F1", 5, "s0-0"),
        };
        AccentualPhrasePitchResolver.ApplyTo(misakiChanMo);
        Assert.Equal([false, true, true], misakiChanMo[0].PhrasePitch!.HighMorae);
        Assert.Equal([false, false], misakiChanMo[1].PhrasePitch!.HighMorae);
        Assert.Equal([false], misakiChanMo[2].PhrasePitch!.HighMorae);
        Assert.All(misakiChanMo, w => Assert.Equal(3, w.PhrasePitch!.PhraseAccentPosition));

        var tarouKunDa = new[]
        {
            Noun("太郎", "タロウ", "1", 0, "s0-0"),
            Suffix("君", "クン", "名詞的", "C4", 2, "s0-0"),
            Aux("だ", "ダ", "助動詞-ダ", "名詞%F1", 3, "s0-0"),
        };
        AccentualPhrasePitchResolver.ApplyTo(tarouKunDa);
        Assert.Equal([false, true, true], tarouKunDa[0].PhrasePitch!.HighMorae);
        Assert.False(tarouKunDa[0].PhrasePitch!.EndsHeibanPhrase);
        Assert.Equal([true, true], tarouKunDa[1].PhrasePitch!.HighMorae);
        Assert.False(tarouKunDa[1].PhrasePitch!.EndsHeibanPhrase);
        Assert.Equal([true], tarouKunDa[2].PhrasePitch!.HighMorae);
        Assert.True(tarouKunDa[2].PhrasePitch!.EndsHeibanPhrase);

        var eigaTekiNi = new[]
        {
            Noun("映画", "エイガ", "1", 0, "s0-0"),
            Suffix("的", "テキ", "形状詞的", "C4", 2, "s0-0"),
            Aux("に", "ニ", "助動詞-ダ", "名詞%F1", 3, "s0-0"),
        };
        AccentualPhrasePitchResolver.ApplyTo(eigaTekiNi);
        Assert.Equal([false, true, true], eigaTekiNi[0].PhrasePitch!.HighMorae);
        Assert.False(eigaTekiNi[0].PhrasePitch!.EndsHeibanPhrase);
        Assert.Equal([true, true], eigaTekiNi[1].PhrasePitch!.HighMorae);
        Assert.False(eigaTekiNi[1].PhrasePitch!.EndsHeibanPhrase);
        Assert.Equal([true], eigaTekiNi[2].PhrasePitch!.HighMorae);
        Assert.True(eigaTekiNi[2].PhrasePitch!.EndsHeibanPhrase);

        var tanakaSanGa = new[]
        {
            Noun("田中", "タナカ", "0", 0, "s0-0"),
            new GroupedWord(
                new LookupSpan(
                    [
                        new Token("さん", "さん", "さん", "サン", "サン", "サン",
                            new("接尾辞", "名詞的", "", ""), "*", "*", "*", 2, "C4", "*"),
                        new Token("が", "が", "が", "ガ", "ガ", "ガ",
                            new("助詞", "格助詞", "", ""), "*", "*", "*", 4, "動詞%F2@0,名詞%F1", "*"),
                    ],
                    "さんが",
                    []),
                new ScreenRect(40, 0, 60, 20)).WithSegmentId("s0-0"),
        };
        AccentualPhrasePitchResolver.ApplyTo(tanakaSanGa);
        Assert.Equal([false, true, true], tanakaSanGa[0].PhrasePitch!.HighMorae);
        Assert.False(tanakaSanGa[0].PhrasePitch!.EndsHeibanPhrase);
        Assert.Equal([true, true, true], tanakaSanGa[1].PhrasePitch!.HighMorae);
        Assert.True(tanakaSanGa[1].PhrasePitch!.EndsHeibanPhrase);
    }

    [Fact]
    public void Enforces_monotonic_order_and_fail_closed_boundaries_for_cross_span_affixes()
    {
        // Suffix after a particle must not attach.
        var suffixAfterParticle = new[]
        {
            Noun("太郎", "タロウ", "1", 0, "s0-0"),
            Particle("は", "ハ", "名詞%F1", 2, "s0-0"),
            Suffix("君", "クン", "名詞的", "C4", 3, "s0-0"),
        };
        AccentualPhrasePitchResolver.ApplyTo(suffixAfterParticle);
        Assert.NotNull(suffixAfterParticle[0].PhrasePitch);
        Assert.NotNull(suffixAfterParticle[1].PhrasePitch);
        Assert.Null(suffixAfterParticle[2].PhrasePitch);

        // Overridden suffix span (e.g. お姉 + 様だ(ようだ)) must not attach.
        var overriddenSuffixSpan = new[]
        {
            Noun("お姉", "オネエ", "2", 0, "s0-0"),
            new GroupedWord(
                new LookupSpan(
                    [
                        new Token("様", "様", "様", "サマ", "サマ", "サマ",
                            new("接尾辞", "名詞的", "", ""), "*", "*", "*", 2, "C3", "*"),
                        new Token("だ", "だ", "だ", "ダ", "ダ", "ダ",
                            new("助動詞", "*", "", ""), "助動詞-ダ", "終止形-一般", "*", 3, "名詞%F1", "*"),
                    ],
                    "様だ",
                    [],
                    overriddenReading: "ようだ"),
                new ScreenRect(40, 0, 40, 20)).WithSegmentId("s0-0"),
        };
        AccentualPhrasePitchResolver.ApplyTo(overriddenSuffixSpan);
        Assert.All(overriddenSuffixSpan, w => Assert.Null(w.PhrasePitch));

        // Standalone suffix/prefix without a valid host must not start a phrase.
        var standaloneSuffix = new[]
        {
            Suffix("的", "テキ", "形状詞的", "C4", 0, "s0-0"),
            Aux("に", "ニ", "助動詞-ダ", "名詞%F1", 1, "s0-0"),
        };
        AccentualPhrasePitchResolver.ApplyTo(standaloneSuffix);
        Assert.All(standaloneSuffix, w => Assert.Null(w.PhrasePitch));

        // Offset gap / segment boundary breaks prefix & suffix attachment.
        var gapped = new[]
        {
            Prefix("お", "オ", "P2", "*", 0, "s0-0"),
            Noun("寿司", "スシ", "2", 2, "s0-0"),
            Suffix("風", "フウ", "形状詞的", "C4", 5, "s0-0"),
        };
        AccentualPhrasePitchResolver.ApplyTo(gapped);
        Assert.All(gapped, w => Assert.Null(w.PhrasePitch));

        // Unsupported prefix (P13 with missing aType) fails closed while host + particle still resolves.
        var unsupportedPrefix = new[]
        {
            Prefix("反", "ハン", "P13", "*", 0, "s0-0"),
            Noun("社会", "シャカイ", "1", 1, "s0-0"),
            Particle("は", "ハ", "名詞%F1", 3, "s0-0"),
        };
        AccentualPhrasePitchResolver.ApplyTo(unsupportedPrefix);
        Assert.Null(unsupportedPrefix[0].PhrasePitch);
        Assert.NotNull(unsupportedPrefix[1].PhrasePitch);
        Assert.NotNull(unsupportedPrefix[2].PhrasePitch);
    }

    [Fact]
    public void Connects_te_de_final_particles_odaka_no_and_trailing_clauses()
    {
        // て/で-ending verb/adjective + particle.
        var tabeteKara = new[]
        {
            new GroupedWord(
                new LookupSpan(
                    [
                        new Token("食べ", "食べる", "食べる", "タベ", "タベル", "タベ",
                            new("動詞", "一般", "", ""), "下一段-バ行", "連用形-一般", "2", 0, "C1", "M4@1"),
                        new Token("て", "て", "て", "テ", "テ", "テ",
                            new("助詞", "接続助詞", "", ""), "*", "*", "*", 2, "動詞%F1,形容詞%F2@-1", "*"),
                    ],
                    "食べる",
                    []),
                new ScreenRect(0, 0, 60, 20))
            {
                SpanPitch = new("たべて", [1], SpanPitchSource.MorphologicalRule),
            }.WithSegmentId("s0-0"),
            new GroupedWord(
                new Token("から", "から", "から", "カラ", "カラ", "カラ",
                    new("助詞", "格助詞", "", ""), "*", "*", "*", 3, "動詞%F2@0,形容詞%F2@-1,名詞%F1", "*"),
                new ScreenRect(60, 0, 40, 20)).WithSegmentId("s0-0"),
        };
        AccentualPhrasePitchResolver.ApplyTo(tabeteKara);
        Assert.Equal([true, false, false], tabeteKara[0].PhrasePitch!.HighMorae);
        Assert.Equal([false, false], tabeteKara[1].PhrasePitch!.HighMorae);

        // Odaka 花[2] + の flattens to [0] with heiban bar on の.
        var hanaNo = new[]
        {
            Noun("花", "ハナ", "2", 0, "s0-0"),
            Particle("の", "ノ", "名詞%F1", 1, "s0-0"),
        };
        AccentualPhrasePitchResolver.ApplyTo(hanaNo);
        Assert.Equal([false, true], hanaNo[0].PhrasePitch!.HighMorae);
        Assert.False(hanaNo[0].PhrasePitch!.EndsHeibanPhrase);
        Assert.Equal([true], hanaNo[1].PhrasePitch!.HighMorae);
        Assert.True(hanaNo[1].PhrasePitch!.EndsHeibanPhrase);

        // 学生 + だった + よ chains via だっ -> 動詞 category transition.
        var gakuseiDattaYo = new[]
        {
            Noun("学生", "ガクセイ", "0", 0, "s0-0"),
            new GroupedWord(
                new LookupSpan(
                    [
                        new Token("だっ", "だ", "だ", "ダッ", "ダ", "ダッ",
                            new("助動詞", "*", "", ""), "助動詞-ダ", "連用形-促音便", "*", 2, "名詞%F1", "M2@1"),
                        new Token("た", "た", "た", "タ", "タ", "タ",
                            new("助動詞", "*", "", ""), "助動詞-タ", "終止形-一般", "*", 4, "動詞%F2@1,形容詞%F4@-2", "*"),
                    ],
                    "だった",
                    []),
                new ScreenRect(40, 0, 60, 20)).WithSegmentId("s0-0"),
            new GroupedWord(
                new Token("よ", "よ", "よ", "ヨ", "ヨ", "ヨ",
                    new("助詞", "終助詞", "", ""), "*", "*", "*", 5, "名詞%F1,動詞%F2@0,形容詞%F2@-1", "*"),
                new ScreenRect(100, 0, 20, 20)).WithSegmentId("s0-0"),
        };
        AccentualPhrasePitchResolver.ApplyTo(gakuseiDattaYo);
        Assert.All(gakuseiDattaYo, w => Assert.Equal(5, w.PhrasePitch!.PhraseAccentPosition));
        Assert.Equal([false], gakuseiDattaYo[2].PhrasePitch!.HighMorae);

        // Trailing-clause attachment: あの頃 + の.
        var anoKoroNo = new[]
        {
            new GroupedWord(
                new LookupSpan(
                    [
                        new Token("あの", "あの", "あの", "アノ", "アノ", "アノ",
                            new("連体詞", "*", "", ""), "*", "*", "0", 0, "*", "*"),
                        new Token("頃", "頃", "頃", "コロ", "コロ", "コロ",
                            new("名詞", "普通名詞", "", ""), "*", "*", "1", 2, "C3", "*"),
                    ],
                    "あの頃",
                    []),
                new ScreenRect(0, 0, 60, 20)).WithSegmentId("s0-0"),
            Particle("の", "ノ", "名詞%F1", 3, "s0-0"),
        };
        AccentualPhrasePitchResolver.ApplyTo(anoKoroNo);
        Assert.Collection(anoKoroNo[0].PhraseSegments,
            ano => Assert.Equal([false, true], ano.Pitch!.HighMorae),
            koro =>
            {
                Assert.Equal([true, false], koro.Pitch!.HighMorae);
                Assert.False(koro.Pitch.EndsHeibanPhrase);
            });
        Assert.Equal([false], anoKoroNo[1].PhrasePitch!.HighMorae);
        Assert.False(anoKoroNo[1].PhrasePitch!.EndsHeibanPhrase);

        // Trailing-clause attachment: 目の当たりにする + と.
        var manoatariTo = new[]
        {
            new GroupedWord(
                new LookupSpan(
                    [
                        new Token("目の当たり", "目の当たり", "目の当たり", "マノアタリ", "マノアタリ", "マノアタリ",
                            new("名詞", "普通名詞", "", ""), "*", "*", "0,3", 0, "C2", "*"),
                        new Token("に", "に", "に", "ニ", "ニ", "ニ",
                            new("助詞", "格助詞", "", ""), "*", "*", "*", 5, "名詞%F1", "*"),
                        new Token("する", "する", "する", "スル", "スル", "スル",
                            new("動詞", "非自立可能", "", ""), "サ行変格", "終止形-一般", "0", 6, "C5", "*"),
                    ],
                    "目の当たりにする",
                    []),
                new ScreenRect(0, 0, 160, 20)).WithSegmentId("s0-0"),
            Particle("と", "ト", "名詞%F1,動詞%F1,形容詞%F2@-1", 8, "s0-0"),
        };
        AccentualPhrasePitchResolver.ApplyTo(manoatariTo);
        var suruSeg = manoatariTo[0].PhraseSegments[^1];
        Assert.Equal("する", suruSeg.Surface);
        Assert.Equal([false, true], suruSeg.Pitch!.HighMorae);
        Assert.False(suruSeg.Pitch.EndsHeibanPhrase);
        Assert.Equal([true], manoatariTo[1].PhrasePitch!.HighMorae);
        Assert.True(manoatariTo[1].PhrasePitch!.EndsHeibanPhrase);
    }

    private static GroupedWord Prefix(string surface, string reading, string aConType, string aType, int offset, string segmentId)
        => new GroupedWord(
            new Token(surface, surface, surface, reading, reading, reading,
                new("接頭辞", "*", "", ""), "*", "*", aType, offset, aConType, "*"),
            new ScreenRect(offset * 20, 0, surface.Length * 20, 20))
            .WithSegmentId(segmentId);

    private static GroupedWord Suffix(string surface, string reading, string pos2, string aConType, int offset, string segmentId)
        => new GroupedWord(
            new Token(surface, surface, surface, reading, reading, reading,
                new("接尾辞", pos2, "", ""), "*", "*", "*", offset, aConType, "*"),
            new ScreenRect(offset * 20, 0, surface.Length * 20, 20))
            .WithSegmentId(segmentId);

    private sealed class EmptyAccentDictionary : IPitchAccentDictionary
    {
        public IReadOnlyDictionary<(string Surface, string Reading), IReadOnlyList<int>> FindByKeys(
            IReadOnlyCollection<(string Surface, string Reading)> keys)
            => new Dictionary<(string Surface, string Reading), IReadOnlyList<int>>();
    }

    private sealed class StubCandidateLookup(IReadOnlyList<WordPitchCandidate> candidates) : IWordPitchLookup
    {
        public IReadOnlyList<int> FindWordPitch(Token source, string reading)
            => candidates.SelectMany(candidate => candidate.Positions).Distinct().ToArray();

        public IReadOnlyList<WordPitchCandidate> FindWordPitchCandidates(Token source, string reading)
            => candidates;
    }

    private static GroupedWord Noun(string surface, string reading, string aType, int offset, string segmentId)
        => new GroupedWord(
            new Token(surface, surface, surface, reading, reading, reading,
                new("名詞", "普通名詞", "", ""), "*", "*", aType, offset, "C1", "*"),
            new ScreenRect(offset * 20, 0, surface.Length * 20, 20))
            .WithSegmentId(segmentId);

    private static GroupedWord Particle(string surface, string reading, string aConType, int offset, string segmentId)
        => new GroupedWord(
            new Token(surface, surface, surface, reading, reading, reading,
                new("助詞", "格助詞", "", ""), "*", "*", "*", offset, aConType, "*"),
            new ScreenRect(offset * 20, 0, surface.Length * 20, 20))
            .WithSegmentId(segmentId);

    private static GroupedWord Aux(string surface, string reading, string cType, string aConType, int offset, string segmentId)
        => new GroupedWord(
            new Token(surface, surface, surface, reading, reading, reading,
                new("助動詞", "*", "", ""), cType, "終止形-一般", "*", offset, aConType, "*"),
            new ScreenRect(offset * 20, 0, surface.Length * 20, 20))
            .WithSegmentId(segmentId);
}
