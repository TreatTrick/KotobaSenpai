using KotobaSenpai.Core.Dictionary;
using KotobaSenpai.Core.Tokenization;
using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.Japanese;
namespace KotobaSenpai.Core.WordGrouping;

/// <summary>Geometry for one contiguous source-token range on one OCR line.</summary>
public sealed record SourceTokenLineGeometry(
    int LineIndex,
    int SurfaceOffset,
    int SurfaceLength,
    ScreenRect Bounds);

/// <summary>A grouped word produced by mapping OCR characters onto a token (or merged span). A word spanning multiple lines carries one rect per line.</summary>
public sealed record GroupedWord
{
    public GroupedWord(Token token, IReadOnlyList<ScreenRect> rects)
    {
        Token = token ?? throw new ArgumentNullException(nameof(token));
        Rects = rects.ToArray();
        if (Rects.Count == 0)
            throw new ArgumentException("A grouped word must have at least one rect.", nameof(rects));
        Bounds = Union(Rects);
        SourceTokens = [Token];
        LookupKey = Token.Lemma;
        Entries = Array.Empty<DictionaryEntry>();
        HasResolvedLookup = false;
        SourceTokenLines = CreateFallbackSourceTokenLines([Token], Rects, Bounds);
        _hasFallbackSourceTokenLines = true;
    }

    public GroupedWord(Token token, ScreenRect bounds)
        : this(token, new[] { bounds })
    {
    }

    public GroupedWord(LookupSpan span, IReadOnlyList<ScreenRect> rects)
        : this(span, rects, null)
    {
    }

    public GroupedWord(
        LookupSpan span,
        IReadOnlyList<ScreenRect> rects,
        IReadOnlyList<IReadOnlyList<SourceTokenLineGeometry>>? sourceTokenLines)
        : this((span ?? throw new ArgumentNullException(nameof(span))).Token, rects)
    {
        SourceTokens = span.Tokens;
        LookupKey = span.LookupKey;
        Entries = span.Entries;
        HasResolvedLookup = true;
        HasOverriddenReading = span.HasOverriddenReading;
        SourceTokenLines = sourceTokenLines is null
            ? CreateFallbackSourceTokenLines(SourceTokens, Rects, Bounds)
            : ValidateSourceTokenLines(sourceTokenLines, SourceTokens.Count);
        _hasFallbackSourceTokenLines = sourceTokenLines is null;
    }

    public GroupedWord(LookupSpan span, ScreenRect bounds)
        : this(span, new[] { bounds })
    {
    }

    /// <summary>The original UniDic tokens that make up the merged word group; defaults to the current token when constructed by legacy callers.</summary>
    public IReadOnlyList<Token> SourceTokens { get; }

    public Token Token { get; private init; }

    /// <summary>One rect per line the word spans; a single-line word has exactly one.</summary>
    public IReadOnlyList<ScreenRect> Rects { get; private init; }

    /// <summary>Per-source-token line ranges retained for rendering annotations on wrapped words.</summary>
    public IReadOnlyList<IReadOnlyList<SourceTokenLineGeometry>> SourceTokenLines { get; private init; }

    /// <summary>The sentence segment that produced this word, when available.</summary>
    public string? SegmentId { get; private init; }

    /// <summary>The zero-based order within the sentence segment, when produced by word grouping.</summary>
    public int? SegmentSpanIndex { get; private init; }

    /// <summary>The union of <see cref="Rects"/> for coarse bounds; precise hit testing must use the per-line rects.</summary>
    public ScreenRect Bounds { get; private init; }

    /// <summary>Writing direction of the OCR line that produced this word; defaults to <see cref="TextOrientation.Horizontal"/>.</summary>
    public TextOrientation Orientation { get; private init; } = TextOrientation.Horizontal;

    private bool _hasFallbackSourceTokenLines;

    public string Surface => Token.Surface;

    public string Reading => Token.Reading;

    /// <summary>Whether the display reading was overridden and source pitch data must be suppressed.</summary>
    public bool HasOverriddenReading { get; private init; }

    public SpanPitch? SpanPitch { get; init; }

    /// <summary>This word's slice of its enclosing Accentual Phrase pitch contour for overlay rendering.</summary>
    public AccentualPhrasePitch? PhrasePitch { get; init; }

    /// <summary>Per-slice intra-span Accentual Phrase pitch contours for multi-token spans without a whole-span pitch.</summary>
    public IReadOnlyList<AccentualPhraseSegment> PhraseSegments { get; init; } = [];

    public WordPitchReference? WordPitch { get; private init; }

    /// <summary>Per-clause pitch segments for an overridden word whose reading change aligns uniquely to one token.</summary>
    public IReadOnlyList<PitchAccentSummary> CorrectedPitchAccents { get; private init; } = [];

    /// <summary>Applies resolved corrected word pitch metadata for an overridden reading.</summary>
    internal GroupedWord WithCorrectedWordPitch(WordPitchReference? wordPitch, IReadOnlyList<PitchAccentSummary> segments)
        => this with { WordPitch = wordPitch, CorrectedPitchAccents = segments, PhraseSegments = [] };

    /// <summary>Projects the winning prosody stage into a canonical list of overlay rendering segments.</summary>
    public IReadOnlyList<OverlayPitchSegment> GetOverlayPitchSegments()
    {
        if (PhrasePitch is { HighMorae.Count: > 0 } phrasePitch)
        {
            var phraseMorae = PitchAccent.SplitMorae(phrasePitch.Reading);
            if (phraseMorae.Count == phrasePitch.HighMorae.Count)
            {
                var slicePattern = new PitchAccentPattern(
                    phrasePitch.PhraseAccentPosition,
                    phraseMorae,
                    phrasePitch.HighMorae,
                    string.Empty);
                return [new OverlayPitchSegment(Surface, phrasePitch.Reading, 0, null, slicePattern, phrasePitch.EndsHeibanPhrase)];
            }
        }

        if (SpanPitch is { Positions.Count: > 0 } spanPitch
            && PitchAccent.CreatePattern(spanPitch.Reading, spanPitch.Positions[0]) is { } spanPattern)
        {
            return [new OverlayPitchSegment(
                Surface,
                spanPitch.Reading,
                0,
                null,
                spanPattern,
                spanPattern.AccentPosition == 0 && spanPattern.Morae.Count > 1)];
        }

        if (PhraseSegments.Count > 0)
        {
            var segments = new OverlayPitchSegment[PhraseSegments.Count];
            for (var i = 0; i < PhraseSegments.Count; i++)
            {
                var segment = PhraseSegments[i];
                if (segment.Pitch is { HighMorae.Count: > 0 } segmentPitch)
                {
                    var segmentMorae = PitchAccent.SplitMorae(segmentPitch.Reading);
                    if (segmentMorae.Count == segmentPitch.HighMorae.Count)
                    {
                        var slicePattern = new PitchAccentPattern(
                            segmentPitch.PhraseAccentPosition,
                            segmentMorae,
                            segmentPitch.HighMorae,
                            string.Empty);
                        segments[i] = new OverlayPitchSegment(
                            segment.Surface,
                            segmentPitch.Reading,
                            segment.SurfaceOffset,
                            null,
                            slicePattern,
                            segmentPitch.EndsHeibanPhrase);
                        continue;
                    }
                }

                segments[i] = new OverlayPitchSegment(segment.Surface, segment.Reading, segment.SurfaceOffset, null, null, false);
            }
            return segments;
        }

        if (HasOverriddenReading)
        {
            if (CorrectedPitchAccents.Count > 0)
            {
                var corrected = new OverlayPitchSegment[CorrectedPitchAccents.Count];
                for (var i = 0; i < CorrectedPitchAccents.Count; i++)
                {
                    var segment = CorrectedPitchAccents[i];
                    var reading = Kana.ToHiragana(segment.Reading);
                    var pattern = PitchAccent.CreatePattern(reading, segment.AccentPosition);
                    corrected[i] = new OverlayPitchSegment(
                        segment.Surface,
                        reading,
                        segment.SurfaceOffset,
                        null,
                        pattern,
                        pattern is not null && pattern.AccentPosition == 0 && pattern.Morae.Count > 1);
                }
                return corrected;
            }

            return [new OverlayPitchSegment(Surface, Reading, 0, null, null, false)];
        }

        var tokenAccents = PitchAccents;
        var result = new OverlayPitchSegment[tokenAccents.Count];
        for (var i = 0; i < tokenAccents.Count; i++)
        {
            var segment = tokenAccents[i];
            var pattern = PitchAccent.CreatePattern(Kana.ToHiragana(segment.Reading), segment.AccentPosition);
            result[i] = new OverlayPitchSegment(
                segment.Surface,
                segment.Reading,
                0,
                i,
                pattern,
                pattern is not null && pattern.AccentPosition == 0 && pattern.Morae.Count > 1);
        }
        return result;
    }

    /// <summary>Projects the winning lexical pitch into a canonical popup/notation representation.</summary>
    public LexicalPitch GetLexicalPitch()
        => LexicalPitchProjection.Build(Surface, SpanPitch, HasOverriddenReading, WordPitch, CorrectedPitchAccents, PitchAccents);

    internal GroupedWord WithSpanPitch(SpanPitch pitch)
        => this with { SpanPitch = pitch, WordPitch = null, CorrectedPitchAccents = [], PhraseSegments = [] };

    internal GroupedWord WithPhrasePitch(AccentualPhrasePitch? phrasePitch)
        => this with { PhrasePitch = phrasePitch };

    internal GroupedWord WithPhraseSegments(IReadOnlyList<AccentualPhraseSegment> phraseSegments)
        => this with { PhraseSegments = phraseSegments };

    public string LookupKey { get; }

    public IReadOnlyList<DictionaryEntry> Entries { get; }

    /// <summary>Distinguishes "pre-resolved but not matched" from legacy callers that haven't performed pre-resolution.</summary>
    public bool HasResolvedLookup { get; }

    /// <summary>Pitch data in source-token order, or empty when the display reading was overridden.</summary>
    public IReadOnlyList<PitchAccentSummary> PitchAccents
        => HasOverriddenReading ? [] : BuildPitchAccents(SourceTokens);

    /// <summary>Returns the screen bounds for one source token, split by OCR line.</summary>
    public IReadOnlyList<ScreenRect> GetSourceTokenBounds(int sourceTokenIndex)
    {
        if (sourceTokenIndex < 0 || sourceTokenIndex >= SourceTokenLines.Count)
            throw new ArgumentOutOfRangeException(nameof(sourceTokenIndex));
        return SourceTokenLines[sourceTokenIndex].Select(line => line.Bounds).ToArray();
    }

    /// <summary>Replaces rects and, when supplied, their source-token line geometry; otherwise rebuilds a safe fallback.</summary>
    public GroupedWord WithRects(
        IReadOnlyList<ScreenRect> rects,
        IReadOnlyList<IReadOnlyList<SourceTokenLineGeometry>>? sourceTokenLines = null)
    {
        var copiedRects = rects.ToArray();
        if (copiedRects.Length == 0)
            throw new ArgumentException("A grouped word must have at least one rect.", nameof(rects));
        var bounds = Union(copiedRects);
        return this with
        {
            Rects = copiedRects,
            Bounds = bounds,
            SourceTokenLines = sourceTokenLines is null
                ? CreateFallbackSourceTokenLines(SourceTokens, copiedRects, bounds, Orientation)
                : ValidateSourceTokenLines(sourceTokenLines, SourceTokens.Count),
            _hasFallbackSourceTokenLines = sourceTokenLines is null,
        };
    }

    /// <summary>Sets the writing orientation for this word, rebuilding auto-generated fallback token geometry when needed.</summary>
    public GroupedWord WithOrientation(TextOrientation orientation)
        => _hasFallbackSourceTokenLines && orientation != Orientation
            ? this with
            {
                Orientation = orientation,
                SourceTokenLines = CreateFallbackSourceTokenLines(SourceTokens, Rects, Bounds, orientation),
            }
            : this with { Orientation = orientation };

    /// <summary>Associates the word with its sentence segment for staged overlay publication.</summary>
    public GroupedWord WithSegmentId(string? segmentId)
        => this with { SegmentId = segmentId };

    internal GroupedWord WithSegment(string segmentId, int spanIndex)
        => this with { SegmentId = segmentId, SegmentSpanIndex = spanIndex };

    /// <summary>Uses an effective reading without carrying the original token's pitch into the display token.</summary>
    public GroupedWord WithOverriddenReading(string reading)
        => WithEffectiveReading(reading, string.Empty, hasOverriddenReading: true);

    /// <summary>Applies an LLM contextual reading, restoring source-token pitch metadata when it reverts an earlier override back to the source reading.</summary>
    internal GroupedWord WithContextualReading(string reading)
    {
        ArgumentException.ThrowIfNullOrEmpty(reading);
        if (HasOverriddenReading)
        {
            var sourceReading = string.Concat(SourceTokens.Select(token => token.Reading));
            if (!string.IsNullOrEmpty(sourceReading)
                && string.Equals(Kana.ToHiragana(reading), Kana.ToHiragana(sourceReading), StringComparison.Ordinal))
            {
                var aType = SourceTokens.Count > 0 ? SourceTokens[0].AType : string.Empty;
                return WithEffectiveReading(reading, aType, hasOverriddenReading: false);
            }
        }
        return WithOverriddenReading(reading);
    }

    private GroupedWord WithEffectiveReading(string reading, string aType, bool hasOverriddenReading)
    {
        ArgumentException.ThrowIfNullOrEmpty(reading);
        var displayToken = new Token(Token.Surface, Token.Lemma, Token.OrthBase, reading,
            Token.BaseReading, Token.Pronunciation, Token.PartsOfSpeech, Token.ConjugationType,
            Token.ConjugationForm, aType, Token.StartOffset);
        return this with
        {
            Token = displayToken,
            HasOverriddenReading = hasOverriddenReading,
            WordPitch = null,
            SpanPitch = null,
            PhrasePitch = null,
            PhraseSegments = [],
            CorrectedPitchAccents = [],
        };
    }

    /// <summary>The added pre-resolution metadata does not change the token+union-bounds value-equality semantics.</summary>
    public bool Equals(GroupedWord? other)
        => ReferenceEquals(this, other)
            || (other is not null && Token == other.Token && Bounds == other.Bounds);

    public override int GetHashCode() => HashCode.Combine(Token, Bounds);

    private static IReadOnlyList<PitchAccentSummary> BuildPitchAccents(IReadOnlyList<Token> tokens)
    {
        var offset = 0;
        var result = new List<PitchAccentSummary>(tokens.Count);
        foreach (var token in tokens)
        {
            result.Add(PitchAccentSummary.FromToken(token, offset));
            offset += token.Surface.Length;
        }
        return result;
    }

    private static ScreenRect Union(IReadOnlyList<ScreenRect> rects)
    {
        int x1 = int.MaxValue, y1 = int.MaxValue, x2 = int.MinValue, y2 = int.MinValue;
        foreach (var r in rects)
        {
            x1 = Math.Min(x1, r.X);
            y1 = Math.Min(y1, r.Y);
            x2 = Math.Max(x2, r.Right);
            y2 = Math.Max(y2, r.Bottom);
        }
        return new ScreenRect(x1, y1, x2 - x1, y2 - y1);
    }

    private static IReadOnlyList<IReadOnlyList<SourceTokenLineGeometry>> ValidateSourceTokenLines(
        IReadOnlyList<IReadOnlyList<SourceTokenLineGeometry>> sourceTokenLines,
        int tokenCount)
    {
        ArgumentNullException.ThrowIfNull(sourceTokenLines);
        if (sourceTokenLines.Count != tokenCount)
            throw new ArgumentException("Source-token line geometry must align with source tokens.", nameof(sourceTokenLines));
        return sourceTokenLines.Select(lines => (IReadOnlyList<SourceTokenLineGeometry>)lines.ToArray()).ToArray();
    }

    private static IReadOnlyList<IReadOnlyList<SourceTokenLineGeometry>> CreateFallbackSourceTokenLines(
        IReadOnlyList<Token> tokens,
        IReadOnlyList<ScreenRect> rects,
        ScreenRect bounds,
        TextOrientation orientation = TextOrientation.Horizontal)
    {
        var result = new List<IReadOnlyList<SourceTokenLineGeometry>>(tokens.Count);
        if (tokens.Count == rects.Count)
        {
            for (var i = 0; i < tokens.Count; i++)
            {
                result.Add([
                    new SourceTokenLineGeometry(i, 0, tokens[i].Surface.Length, rects[i])]);
            }
            return result;
        }

        var totalLength = Math.Max(1, tokens.Sum(token => token.Surface.Length));
        var offset = 0;
        for (var i = 0; i < tokens.Count; i++)
        {
            var length = tokens[i].Surface.Length;
            result.Add([
                new SourceTokenLineGeometry(
                    0,
                    0,
                    length,
                    TextFlowGeometry.SliceBounds(bounds, offset, length, totalLength, orientation))]);
            offset += length;
        }
        return result;
    }
}
