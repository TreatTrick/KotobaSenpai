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

    private static LocalSpanSummary Span(string surface, int spanIndex, bool skipped = false)
        => new(surface, surface, surface, [SentenceTokenId.Parse($"l0:t{spanIndex}")])
        {
            SpanIndex = spanIndex,
            SkipLlmWordMeaning = skipped,
        };
}
