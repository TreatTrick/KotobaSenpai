using KotobaSenpai.Core.Dictionary;
using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.Ocr;
using KotobaSenpai.Core.PhraseAnalysis;
using KotobaSenpai.Core.Tokenization;

namespace KotobaSenpai.Core.Tests.PhraseAnalysis;

public sealed class SentenceBlockModulesTests
{
    [Fact]
    public void OcrTextNormalizer_removes_margin_separators_and_normalizes_quotes()
    {
        var lines = new OcrLine[]
        {
            new([new OcrWord("昨日。", new ScreenRect(0, 0, 30, 20))]),
            new([new OcrWord("、", new ScreenRect(0, 30, 10, 20)), new OcrWord("今日。", new ScreenRect(10, 30, 30, 20))]),
        };

        var cleaned = OcrTextNormalizer.RemoveStrayLineSeparators(lines);
        Assert.Equal(["昨日。", "今日。"], cleaned.Select(line => line.Text));
        Assert.Equal("今日。", OcrTextNormalizer.NormalizeSegmentText("「今日。」"));
        Assert.True(OcrTextNormalizer.HasCompletedBoundary("「今日。」"));
        Assert.True(OcrTextNormalizer.IsSmallOcrVariant("今日は暑いね。", "今日は暑いね！"));
    }

    [Fact]
    public void CharacterAlignment_aligns_single_edit_and_marks_ambiguous_positions()
    {
        Assert.True(CharacterAlignment.TryAlign("今日は晴れています。", "今日は曇れています。", out var aligned, out var edits));
        Assert.Equal(1, edits);
        Assert.Equal(0, aligned[0]);
        Assert.Equal(-1, aligned[3]);
        Assert.Equal(9, aligned[9]);

        Assert.True(CharacterAlignment.IsSameTextOrSmallCharacterVariant("今日は晴れています。", "今日は曇れています。"));
        Assert.False(CharacterAlignment.TryAlign("abcdefghi", "xyzdefghi", out _));
    }

    [Fact]
    public void TokenRebinder_rebinds_content_tokens_across_quote_changes_and_small_ocr_edits()
    {
        var original = CreateTokenReferences(["「", "今日", "は", "晴れ", "た", "」"]);
        var rebounded = CreateTokenReferences(["今日", "は", "晴れ", "た"]);

        Assert.True(TokenRebinder.HaveMatchingContentTokens(original, rebounded));
        Assert.True(TokenRebinder.TryBuildTokenMap(original, rebounded, out var map));
        Assert.Equal(rebounded[0].Id, map[original[1].Id]);
        Assert.Equal(rebounded[3].Id, map[original[4].Id]);
    }

    [Fact]
    public void SentenceBoundaryMatcher_retains_completed_sentence_when_new_line_appends_text()
    {
        var tokenizer = new CharTokenizer();
        var builder = new SentenceTokenBuilder(tokenizer, new IdentitySpanResolver());
        var previousLines = new[] { CreateOcrLine("「完了した文。」", 0) };
        var previousSegment = new SentenceSegment([0]);
        var previousBuilt = builder.Build(previousLines, previousSegment);
        var boundary = new PhraseAnalysisRequest(
            Guid.NewGuid(),
            previousSegment.SegmentId,
            "「完了した文。」",
            previousBuilt.References,
            previousBuilt.LocalSpans,
            "English",
            false);

        var currentLines = new[]
        {
            CreateOcrLine("「完了した文。」", 0),
            CreateOcrLine("続き", 30),
        };

        var retained = SentenceBoundaryMatcher.FindRetainedRanges(currentLines, [boundary], builder);
        var range = Assert.Single(retained);
        Assert.Equal((0, "「完了した文。」".Length), range);
    }

    private static OcrLine CreateOcrLine(string text, int top)
        => new(text.Select((ch, i) => new OcrWord(ch.ToString(), new ScreenRect(i * 10, top, 10, 20))).ToArray());

    private static IReadOnlyList<SentenceTokenReference> CreateTokenReferences(params string[] surfaces)
    {
        var references = new List<SentenceTokenReference>(surfaces.Length);
        var offset = 0;
        for (var i = 0; i < surfaces.Length; i++)
        {
            var surface = surfaces[i];
            var token = new Token(surface, surface, surface, surface, surface, surface,
                new PartsOfSpeech("名詞", "", "", ""), "", "", "", offset);
            references.Add(new SentenceTokenReference(i, 0, i, offset, token, [new ScreenRect(i * 10, 0, 10, 20)]));
            offset += surface.Length;
        }
        return references;
    }

    private sealed class CharTokenizer : ITokenizer
    {
        public IReadOnlyList<Token> Tokenize(string? text)
        {
            if (string.IsNullOrEmpty(text)) return [];
            var tokens = new List<Token>(text.Length);
            for (var i = 0; i < text.Length; i++)
            {
                var surface = text[i].ToString();
                tokens.Add(new Token(surface, surface, surface, surface, surface, surface,
                    new PartsOfSpeech("名詞", "", "", ""), "", "", "", i));
            }
            return tokens;
        }
    }

    private sealed class IdentitySpanResolver : ITokenSpanResolver
    {
        public IReadOnlyList<LookupSpan> Resolve(IReadOnlyList<Token> tokens)
            => tokens.Select(token => new LookupSpan([token], token.Surface, [])).ToArray();
    }
}
