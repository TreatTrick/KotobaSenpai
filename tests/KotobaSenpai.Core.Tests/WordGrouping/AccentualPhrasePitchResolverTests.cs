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
        var bowed = new GroupedWord(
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
            new ScreenRect(0, 0, 100, 20))
            .WithDictionaryWordPitch(new StubCandidateLookup([
                new WordPitchCandidate([0, 3], "0,3", "C2", "*", "*", "*"),
            ]));

        var shook = new GroupedWord(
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
            new ScreenRect(120, 0, 100, 20))
            .WithDictionaryWordPitch(new StubCandidateLookup([
                new WordPitchCandidate([3, 1, 0], "3,1,0", "C2", "*", "*", "*"),
            ]));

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
