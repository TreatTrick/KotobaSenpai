using System.Windows;
using System.Windows.Controls;
using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.Japanese;
using KotobaSenpai.Core.Overlay;
using KotobaSenpai.Core.Settings;
using KotobaSenpai.Core.WordGrouping;

namespace KotobaSenpai.Presentation.Wpf.Overlay;

/// <summary>Retains and lays out annotations independently of native window and popup lifetimes.</summary>
internal sealed class OverlayAnnotationLayer
{
    private OverlayAnnotationStyle _annotationStyle = new(OverlayAppearanceSettings.Default);

    private readonly Canvas _canvas = new();
    private readonly List<OverlayAnnotation> _lineElements = new();
    private readonly List<int> _lineOwner = new(); // parallel to _lineElements: the word index each line belongs to
    private readonly List<RenderedWord> _renderedWords = new();
    private sealed record RenderedWord(GroupedWord Word, bool Underlined, double Scale, double FontScale,
        IReadOnlyList<OverlayAnnotation> Elements, IReadOnlyList<OverlayAnnotation> Underlines);

    private WordOverlaySession? _session;
    public Canvas Canvas => _canvas;
    public int UnderlineCount => _lineElements.Count;
    public IReadOnlyList<int> LineOwners => _lineOwner;

    public void Render(WordOverlaySession session, double scale, double fontScale)
    {
        _session = session;
        var previousWords = _renderedWords.ToList();
        _renderedWords.Clear();
        _lineElements.Clear();
        _lineOwner.Clear();

        // Retain unchanged annotations so adding a sentence does not remove and recreate earlier text.
        for (int wordIndex = 0; wordIndex < session.Words.Count; wordIndex++)
        {
            var word = session.Words[wordIndex];
            var underlined = session.ShouldUnderline(word);
            var previousIndex = previousWords.FindIndex(previous => Matches(previous, word, underlined, scale, fontScale));
            if (previousIndex >= 0)
            {
                var previous = previousWords[previousIndex];
                previousWords.RemoveAt(previousIndex);
                _renderedWords.Add(previous);
                _lineElements.AddRange(previous.Underlines);
                _lineOwner.AddRange(previous.Underlines.Select(_ => wordIndex));
                continue;
            }
            var firstElement = _canvas.Children.Count;
            var firstUnderline = _lineElements.Count;
            if (session.ShouldUnderline(word))
            {
                foreach (var rect in word.Rects)
                {
                    var element = OverlayAnnotation.CreatePill(rect.Width / scale, 2.0 / scale,
                        OverlayColorRole.Underline, _annotationStyle);
                    Canvas.SetLeft(element, (rect.X - session.Target.Bounds.X) / scale);
                    Canvas.SetTop(element, (Math.Max(rect.Y, rect.Bottom - 2) - session.Target.Bounds.Y) / scale);
                    _canvas.Children.Add(element);
                    _lineElements.Add(element);
                    _lineOwner.Add(wordIndex);
                }
            }

            if (!string.IsNullOrEmpty(word.Reading))
                AddPitchAnnotations(word, scale, fontScale);
            _renderedWords.Add(new RenderedWord(word, underlined, scale, fontScale,
                _canvas.Children.Cast<OverlayAnnotation>().Skip(firstElement).ToArray(),
                _lineElements.Skip(firstUnderline).ToArray()));
        }
        foreach (var obsolete in previousWords)
            foreach (var element in obsolete.Elements) _canvas.Children.Remove(element);
    }

    public void ApplyAppearance(OverlayAppearance appearance)
    {
        if (_annotationStyle.Appearance == appearance)
            return;
        _annotationStyle = new OverlayAnnotationStyle(appearance);
        foreach (var annotation in _canvas.Children.OfType<OverlayAnnotation>())
            annotation.ApplyStyle(_annotationStyle);
    }

    public void Clear()
    {
        _session = null;
        _canvas.Children.Clear();
        _renderedWords.Clear();
        _lineElements.Clear();
        _lineOwner.Clear();
    }

    public void SetHighlight(IEnumerable<int> lineIndices, bool highlighted)
    {
        foreach (var index in lineIndices)
            if (index >= 0 && index < _lineElements.Count)
                _lineElements[index].Role = highlighted ? OverlayColorRole.Hover : OverlayColorRole.Underline;
    }

    public void ClearHighlight()
    {
        foreach (var element in _lineElements)
            element.Role = OverlayColorRole.Underline;
    }

    internal static IReadOnlyList<int> GetLineIndicesForWords(
        IEnumerable<int> wordIndices,
        IReadOnlyList<int> lineOwners)
    {
        ArgumentNullException.ThrowIfNull(wordIndices);
        ArgumentNullException.ThrowIfNull(lineOwners);

        var words = wordIndices.ToHashSet();
        return Enumerable.Range(0, lineOwners.Count)
            .Where(lineIndex => words.Contains(lineOwners[lineIndex]))
            .ToArray();
    }

    private static bool Matches(RenderedWord previous, GroupedWord word, bool underlined, double scale, double fontScale)
        => previous.Underlined == underlined && previous.Scale == scale && previous.FontScale == fontScale
            && previous.Word.Surface == word.Surface && previous.Word.Reading == word.Reading
            && previous.Word.HasOverriddenReading == word.HasOverriddenReading
            && Equals(previous.Word.SpanPitch?.Reading, word.SpanPitch?.Reading)
            && previous.Word.SpanPitch?.Source == word.SpanPitch?.Source
            && (previous.Word.SpanPitch?.Positions ?? []).SequenceEqual(word.SpanPitch?.Positions ?? [])
            && PhrasePitchEquals(previous.Word.PhrasePitch, word.PhrasePitch)
            && PhraseSegmentsEquals(previous.Word.PhraseSegments, word.PhraseSegments)
            && previous.Word.CorrectedPitchAccents.SequenceEqual(word.CorrectedPitchAccents)
            && previous.Word.Rects.SequenceEqual(word.Rects)
            && previous.Word.SourceTokens.Select(token => (token.Surface, token.Reading, token.AType))
                .SequenceEqual(word.SourceTokens.Select(token => (token.Surface, token.Reading, token.AType)))
            && previous.Word.SourceTokenLines.Count == word.SourceTokenLines.Count
            && previous.Word.SourceTokenLines.Zip(word.SourceTokenLines).All(pair => pair.First.SequenceEqual(pair.Second));

    private static bool PhrasePitchEquals(AccentualPhrasePitch? left, AccentualPhrasePitch? right)
    {
        if (ReferenceEquals(left, right))
            return true;
        if (left is null || right is null)
            return false;

        return left.Reading == right.Reading
            && left.PhraseAccentPosition == right.PhraseAccentPosition
            && left.PhraseMoraOffset == right.PhraseMoraOffset
            && left.PhraseMoraCount == right.PhraseMoraCount
            && left.HighMorae.SequenceEqual(right.HighMorae);
    }

    private static bool PhraseSegmentsEquals(
        IReadOnlyList<AccentualPhraseSegment> left,
        IReadOnlyList<AccentualPhraseSegment> right)
    {
        if (ReferenceEquals(left, right))
            return true;
        if (left.Count != right.Count)
            return false;

        for (var i = 0; i < left.Count; i++)
        {
            if (left[i].Surface != right[i].Surface
                || left[i].SurfaceOffset != right[i].SurfaceOffset
                || left[i].Reading != right[i].Reading
                || !PhrasePitchEquals(left[i].Pitch, right[i].Pitch))
            {
                return false;
            }
        }

        return true;
    }

    private void AddPitchAnnotations(GroupedWord word, double scale, double fontScale)
    {
        if (word.PhrasePitch is { HighMorae.Count: > 0 } phrasePitch)
        {
            var phraseMorae = PitchAccent.SplitMorae(phrasePitch.Reading);
            if (phraseMorae.Count == phrasePitch.HighMorae.Count)
            {
                var slicePattern = new PitchAccentPattern(
                    phrasePitch.PhraseAccentPosition,
                    phraseMorae,
                    phrasePitch.HighMorae,
                    string.Empty);
                AddPatternAnnotations(word.Surface, phrasePitch.Reading, slicePattern, null, 0, word, scale, fontScale,
                    showHeibanMarker: phrasePitch.EndsHeibanPhrase);
                return;
            }
        }
        if (word.SpanPitch is { Positions.Count: > 0 } spanPitch
            && PitchAccent.CreatePattern(spanPitch.Reading, spanPitch.Positions[0]) is { } spanPattern)
        {
            AddPatternAnnotations(word.Surface, spanPitch.Reading, spanPattern, null, 0, word, scale, fontScale);
            return;
        }
        if (word.PhraseSegments.Count > 0)
        {
            foreach (var segment in word.PhraseSegments)
            {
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
                        AddPatternAnnotations(segment.Surface, segmentPitch.Reading, slicePattern, null, segment.SurfaceOffset,
                            word, scale, fontScale, showHeibanMarker: segmentPitch.EndsHeibanPhrase);
                        continue;
                    }
                }

                AddMonochromeFurigana(segment.Surface, segment.Reading, null, segment.SurfaceOffset, word, scale, fontScale);
            }
            return;
        }
        if (word.HasOverriddenReading)
        {
            if (word.CorrectedPitchAccents.Count > 0)
            {
                foreach (var segment in word.CorrectedPitchAccents)
                {
                    var reading = Kana.ToHiragana(segment.Reading);
                    var pattern = PitchAccent.CreatePattern(reading, segment.AccentPosition);
                    if (pattern is null)
                        AddMonochromeFurigana(segment.Surface, reading, null, segment.SurfaceOffset, word, scale, fontScale);
                    else
                        AddPatternAnnotations(segment.Surface, reading, pattern, null, segment.SurfaceOffset, word, scale, fontScale);
                }
                return;
            }
            AddMonochromeFurigana(word.Surface, word.Reading, null, 0, word, scale, fontScale);
            return;
        }

        var segments = word.PitchAccents;
        for (var index = 0; index < segments.Count; index++)
        {
            var segment = segments[index];
            var pattern = PitchAccent.CreatePattern(Kana.ToHiragana(segment.Reading), segment.AccentPosition);
            if (pattern is null)
                AddMonochromeFurigana(segment.Surface, segment.Reading, index, 0, word, scale, fontScale);
            else
                AddPatternAnnotations(segment.Surface, segment.Reading, pattern, index, 0, word, scale, fontScale);
        }
    }

    private void AddPatternAnnotations(string surface, string reading, PitchAccentPattern pattern,
        int? sourceTokenIndex, int spanSurfaceOffset, GroupedWord word, double scale, double fontScale,
        bool? showHeibanMarker = null)
    {
        var drawHeibanMarker = showHeibanMarker ?? (pattern.AccentPosition == 0 && pattern.Morae.Count > 1);
        var segments = FuriganaSettings.GetFuriganaSegments(surface, reading);
        var allowNumericFurigana = FuriganaSettings.ContainsKanji(surface);
        var moraOffset = 0;
        foreach (var segment in segments)
        {
            var text = surface.Substring(segment.SurfaceStart, segment.SurfaceLength);
            var moraCount = PitchAccent.SplitMorae(segment.IsKana ? text : segment.Reading).Count;
            if (moraCount == 0)
                continue;

            if (segment.IsKana)
                AddPitchDots(text, segment.SurfaceStart, pattern, moraOffset, sourceTokenIndex, spanSurfaceOffset, word, scale, fontScale, drawHeibanMarker);
            else if (ShouldRenderFurigana(text, allowNumericFurigana))
                AddColoredFurigana(segment, pattern, moraOffset, moraCount, sourceTokenIndex, spanSurfaceOffset, word, scale, fontScale, drawHeibanMarker);
            moraOffset += moraCount;
        }
    }

    private void AddMonochromeFurigana(
        string surface,
        string reading,
        int? sourceTokenIndex,
        int spanSurfaceOffset,
        GroupedWord word,
        double scale,
        double fontScale)
    {
        var allowNumericFurigana = FuriganaSettings.ContainsKanji(surface);
        foreach (var segment in FuriganaSettings.GetFuriganaSegments(surface, reading))
        {
            if (segment.IsKana || string.IsNullOrEmpty(segment.Reading))
                continue;

            var surfaceText = surface.Substring(segment.SurfaceStart, segment.SurfaceLength);
            if (!ShouldRenderFurigana(surfaceText, allowNumericFurigana))
                continue;

            var morae = PitchAccent.SplitMorae(Kana.ToHiragana(segment.Reading));
            var parts = GetLayoutParts(word, sourceTokenIndex, spanSurfaceOffset + segment.SurfaceStart, segment.SurfaceLength, morae.Count);
            foreach (var part in parts)
            {
                var fontSize = (part.Bounds.Height / scale) * fontScale;
                var text = OverlayAnnotation.CreateText(string.Concat(morae.Skip(part.MoraStart).Take(part.MoraCount)),
                    fontSize, OverlayColorRole.Furigana, _annotationStyle, scale);
                AddTextCentered(text, part.Bounds, scale, fontSize);
            }
        }
    }

    private static bool ShouldRenderFurigana(string text, bool allowNumericFurigana)
        => FuriganaSettings.ContainsKanji(text) || (allowNumericFurigana && text.All(char.IsDigit));

    private void AddColoredFurigana(
        FuriganaSegment furiganaSegment,
        PitchAccentPattern pattern,
        int moraOffset,
        int moraCount,
        int? sourceTokenIndex,
        int spanSurfaceOffset,
        GroupedWord word,
        double scale,
        double fontScale,
        bool showHeibanMarker)
    {
        if (string.IsNullOrEmpty(furiganaSegment.Reading) || moraCount <= 0)
            return;

        foreach (var part in GetLayoutParts(word, sourceTokenIndex,
            spanSurfaceOffset + furiganaSegment.SurfaceStart, furiganaSegment.SurfaceLength, moraCount))
        {
            var bounds = part.Bounds;
            var fontSize = (bounds.Height / scale) * fontScale;
            var readingStart = moraOffset + part.MoraStart;
            var fontMorae = pattern.Morae.Skip(readingStart).Take(part.MoraCount).ToArray();
            var highMorae = pattern.HighMorae.Skip(readingStart).Take(fontMorae.Length).ToArray();
            var textBlocks = new List<OverlayAnnotation>(fontMorae.Length);
            var totalWidth = 0d;
            for (var i = 0; i < fontMorae.Length; i++)
            {
                var block = OverlayAnnotation.CreateText(fontMorae[i], fontSize,
                    highMorae[i] ? OverlayColorRole.High : OverlayColorRole.Low, _annotationStyle, scale);
                block.Measure(new Size(double.PositiveInfinity, fontSize));
                textBlocks.Add(block);
                totalWidth += block.DesiredSize.Width;
            }

            var cursor = (bounds.X - _session!.Target.Bounds.X) / scale
                + (bounds.Width / scale - totalWidth) / 2;
            var top = TopDip(bounds, scale, fontSize);
            for (var i = 0; i < textBlocks.Count; i++)
            {
                var block = textBlocks[i];
                _canvas.Children.Add(block);
                Canvas.SetLeft(block, Math.Max(0, cursor));
                Canvas.SetTop(block, top);
                cursor += block.DesiredSize.Width;
            }

            if (showHeibanMarker && readingStart + fontMorae.Length == pattern.Morae.Count && fontMorae.Length > 0)
                AddHeibanMarker(cursor, top + fontSize / 2, fontSize);
        }
    }

    private void AddPitchDots(
        string kanaSurface,
        int surfaceOffset,
        PitchAccentPattern pattern,
        int moraOffset,
        int? sourceTokenIndex,
        int spanSurfaceOffset,
        GroupedWord word,
        double scale,
        double fontScale,
        bool showHeibanMarker)
    {
        var kanaMorae = PitchAccent.SplitMorae(kanaSurface);
        for (var i = 0; i < kanaMorae.Count && moraOffset + i < pattern.Morae.Count; i++)
        {
            foreach (var part in GetLayoutParts(word, sourceTokenIndex, spanSurfaceOffset + surfaceOffset, kanaMorae[i].Length, 1))
            {
                var bounds = part.Bounds;
                var fontSize = (bounds.Height / scale) * fontScale;
                var dotRadius = Math.Max(2d, fontSize / 4d);
                var centerY = Math.Max(dotRadius, (bounds.Y - _session!.Target.Bounds.Y) / scale - dotRadius - 2);
                var centerX = (bounds.X - _session.Target.Bounds.X + bounds.Width / 2d) / scale;
                var dot = OverlayAnnotation.CreatePill(dotRadius * 2, dotRadius * 2,
                    pattern.HighMorae[moraOffset + i] ? OverlayColorRole.High : OverlayColorRole.Low, _annotationStyle);
                _canvas.Children.Add(dot);
                Canvas.SetLeft(dot, centerX - dotRadius);
                Canvas.SetTop(dot, centerY - dotRadius);

                if (showHeibanMarker && moraOffset + i + 1 == pattern.Morae.Count)
                    AddHeibanMarker((bounds.Right - _session.Target.Bounds.X) / scale, centerY, fontSize);
            }
            surfaceOffset += kanaMorae[i].Length;
        }
    }

    private static IReadOnlyList<FuriganaLinePart> GetLayoutParts(GroupedWord word, int? sourceTokenIndex,
        int surfaceOffset, int surfaceLength, int moraCount)
        => sourceTokenIndex is int tokenIndex
            ? FuriganaLayout.GetParts(word, tokenIndex, surfaceOffset, surfaceLength, moraCount)
            : FuriganaLayout.GetSpanParts(word, surfaceOffset, surfaceLength, moraCount);

    private void AddTextCentered(OverlayAnnotation text, ScreenRect bounds, double scale, double fontSize)
    {
        _canvas.Children.Add(text);
        text.Measure(new Size(double.PositiveInfinity, fontSize));
        var center = (bounds.X - _session!.Target.Bounds.X + bounds.Width / 2d) / scale;
        Canvas.SetLeft(text, Math.Max(0, center - text.DesiredSize.Width / 2));
        Canvas.SetTop(text, TopDip(bounds, scale, fontSize));
    }

    private void AddHeibanMarker(double x, double y, double fontSize)
    {
        var marker = OverlayAnnotation.CreatePill(Math.Max(3, fontSize / 3), Math.Max(1, fontSize / 8),
            OverlayColorRole.Heiban, _annotationStyle);
        _canvas.Children.Add(marker);
        Canvas.SetLeft(marker, x + 1);
        Canvas.SetTop(marker, y);
    }

    private double TopDip(ScreenRect bounds, double scale, double fontSize)
    {
        var topDip = (bounds.Y - _session!.Target.Bounds.Y) / scale - fontSize - 2;
        return Math.Max(0, topDip);
    }

}
