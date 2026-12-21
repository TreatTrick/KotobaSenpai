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
