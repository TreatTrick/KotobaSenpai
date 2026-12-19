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
