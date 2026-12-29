namespace KotobaSenpai.Platform.Windows.Ocr.MeikiOcr;

/// <summary>
/// Re-attaches replacement text (the PP-OCRv5 CTC line) onto the character boxes meikiocr produced. The two strings are
/// aligned with an edit-distance dynamic program: matched or substituted characters reuse the original pixel box
/// verbatim, deleted original boxes are dropped, and inserted characters get an interpolated box that stays inside the
/// line bounds and monotonic left to right.
/// </summary>
internal static class OcrCharacterBoxAligner
{
    private enum StepKind
    {
        Match,
        Delete,
        Insert,
    }

    private readonly record struct Step(StepKind Kind, int OriginalIndex, int ReplacementIndex);

    /// <summary>
    /// Aligns <paramref name="replacementChars"/> onto <paramref name="originalChars"/> and returns the rewritten
    /// character list in left-to-right order. <paramref name="lineBox"/> bounds every interpolated box; it is widened to
    /// the original character union when it is degenerate.
    /// </summary>
    internal static IReadOnlyList<MeikiChar> Align(
        IReadOnlyList<MeikiChar> originalChars,
        IReadOnlyList<PpOcrV5Char> replacementChars,
        MeikiBox lineBox)
    {
        ArgumentNullException.ThrowIfNull(originalChars);
        ArgumentNullException.ThrowIfNull(replacementChars);
        if (replacementChars.Count == 0)
            return originalChars;

        var bounds = ResolveBounds(lineBox, originalChars);
        var width = Math.Max(1, MedianBoxWidth(originalChars));

        if (originalChars.Count == 0)
        {
            var slotWidth = Math.Max(1, (bounds.X2 - bounds.X1) / replacementChars.Count);
            var synthesized = new List<MeikiChar>(replacementChars.Count);
            for (var index = 0; index < replacementChars.Count; index++)
            {
                var x1 = Math.Min(bounds.X2 - 1, bounds.X1 + index * slotWidth);
                synthesized.Add(new MeikiChar(
                    replacementChars[index].Text,
                    x1,
                    bounds.Y1,
                    Math.Max(x1 + 1, Math.Min(bounds.X2, x1 + slotWidth)),
                    bounds.Y2,
                    replacementChars[index].Conf));
            }

            return synthesized;
        }

        var slots = BuildSlots(originalChars, replacementChars);
        FillInsertionBoxes(slots, originalChars, bounds, width);

        var aligned = new List<MeikiChar>(slots.Count);
        foreach (var (character, box) in slots)
        {
            var resolved = box ?? new MeikiBox(bounds.X1, bounds.Y1, Math.Min(bounds.X2, bounds.X1 + width), bounds.Y2);
            aligned.Add(new MeikiChar(character.Text, resolved.X1, resolved.Y1, resolved.X2, resolved.Y2, character.Conf));
        }

        return aligned;
    }

    /// <summary>
    /// Runs the edit-distance DP and flattens it into an output slot list: anchors keep the original box, insertions
    /// carry no box yet, deletions disappear.
    /// </summary>
    private static List<(PpOcrV5Char Character, MeikiBox? Box)> BuildSlots(
        IReadOnlyList<MeikiChar> originalChars,
        IReadOnlyList<PpOcrV5Char> replacementChars)
    {
        var originalCount = originalChars.Count;
        var replacementCount = replacementChars.Count;
        var cost = new int[originalCount + 1, replacementCount + 1];
        for (var left = 0; left <= originalCount; left++)
            cost[left, 0] = left;
        for (var right = 0; right <= replacementCount; right++)
            cost[0, right] = right;

        for (var left = 1; left <= originalCount; left++)
        {
            for (var right = 1; right <= replacementCount; right++)
            {
                var substitution = cost[left - 1, right - 1]
                    + (string.Equals(originalChars[left - 1].Text, replacementChars[right - 1].Text, StringComparison.Ordinal) ? 0 : 1);
                var deletion = cost[left - 1, right] + 1;
                var insertion = cost[left, right - 1] + 1;
                cost[left, right] = Math.Min(substitution, Math.Min(deletion, insertion));
            }
        }

        var steps = new List<Step>(originalCount + replacementCount);
        var row = originalCount;
        var column = replacementCount;
        while (row > 0 || column > 0)
        {
            if (row > 0 && column > 0)
            {
                var substitution = cost[row - 1, column - 1]
                    + (string.Equals(originalChars[row - 1].Text, replacementChars[column - 1].Text, StringComparison.Ordinal) ? 0 : 1);
                if (cost[row, column] == substitution)
                {
                    steps.Add(new Step(StepKind.Match, row - 1, column - 1));
                    row--;
                    column--;
                    continue;
                }
            }

            if (row > 0 && cost[row, column] == cost[row - 1, column] + 1)
            {
                steps.Add(new Step(StepKind.Delete, row - 1, -1));
                row--;
                continue;
            }

            steps.Add(new Step(StepKind.Insert, -1, column - 1));
            column--;
        }

        steps.Reverse();

        var slots = new List<(PpOcrV5Char Character, MeikiBox? Box)>(replacementCount);
        foreach (var step in steps)
        {
            switch (step.Kind)
            {
                case StepKind.Delete:
                    continue;
                case StepKind.Match:
                    var anchor = originalChars[step.OriginalIndex];
                    slots.Add((replacementChars[step.ReplacementIndex], new MeikiBox(anchor.X1, anchor.Y1, anchor.X2, anchor.Y2)));
                    break;
                default:
                    slots.Add((replacementChars[step.ReplacementIndex], null));
                    break;
            }
        }

        return slots;
    }

    /// <summary>
    /// Places every run of inserted characters between its nearest aligned neighbors. Adjacent anchors split whatever
    /// room exists evenly, so an insertion never becomes wider than a normal character nor marches past the next anchor;
    /// touching anchors interpolate between their centers; line-start and line-end runs march outwards from their only
    /// anchor. Every resulting box keeps <c>X1</c> monotonic and stays inside the line bounds.
    /// </summary>
    private static void FillInsertionBoxes(
        List<(PpOcrV5Char Character, MeikiBox? Box)> slots,
        IReadOnlyList<MeikiChar> originalChars,
        MeikiBox bounds,
        int medianWidth)
    {
        var height = Math.Max(1, Math.Min(bounds.Y2 - bounds.Y1, MedianBoxHeight(originalChars)));

        for (var index = 0; index < slots.Count; index++)
        {
            if (slots[index].Box is not null)
                continue;

            var runStart = index;
            var runEnd = index;
            while (runEnd + 1 < slots.Count && slots[runEnd + 1].Box is null)
                runEnd++;

            var runLength = runEnd - runStart + 1;
            var previous = runStart > 0 ? slots[runStart - 1].Box : null;
            var next = runEnd + 1 < slots.Count ? slots[runEnd + 1].Box : null;

            for (var offset = 0; offset < runLength; offset++)
            {
                var (left, boxWidth) = ResolveInsertionSlot(previous, next, offset, runLength, medianWidth, bounds);

                // The line box may be padded left of the first character (the PP-OCRv5 path adds left context), so
                // monotonicity has to be anchored on the neighbors: never start left of the previous anchor and never
                // start at the next anchor, whatever the line bounds happen to be.
                var minimumX1 = Math.Max(bounds.X1, previous?.X1 ?? bounds.X1);
                var maximumX1 = Math.Max(minimumX1, (next?.X1 ?? bounds.X2) - 1);
                var x1 = Math.Clamp(left, minimumX1, maximumX1);
                var x2 = Math.Clamp(x1 + boxWidth, x1 + 1, Math.Max(x1 + 1, bounds.X2));
                var y1 = previous?.Y1 ?? next?.Y1 ?? bounds.Y1;
                var y2 = previous?.Y2 ?? next?.Y2 ?? bounds.Y1 + height;
                if (y2 <= y1)
                    y2 = y1 + height;

                slots[runStart + offset] = (slots[runStart + offset].Character, new MeikiBox(x1, y1, x2, y2));
            }

            index = runEnd;
        }
    }

    /// <summary>
    /// Left edge and width of one inserted character. The width is capped by the slot the character occupies inside the
    /// run, never by the line's median character width alone, so a wide median cannot squeeze a wide box into a narrow
    /// gap between two adjacent characters.
    /// </summary>
    private static (int Left, int Width) ResolveInsertionSlot(
        MeikiBox? previous,
        MeikiBox? next,
        int offset,
        int runLength,
        int medianWidth,
        MeikiBox bounds)
    {
        if (previous is { } previousBox && next is { } nextBox)
        {
            // A real gap is split evenly; touching boxes fall back to the span between their centers.
            var (from, to) = previousBox.X2 < nextBox.X1
                ? (previousBox.X2, nextBox.X1)
                : ((previousBox.X1 + previousBox.X2) * 0.5f, (nextBox.X1 + nextBox.X2) * 0.5f);
            var span = Math.Max(0f, to - from);
            // A gap narrower than one pixel per character yields one-pixel boxes: a median-width box there would swallow
            // a neighbor.
            var width = ResolveInsertionWidth(span / (runLength + 1), 1, medianWidth);
            var center = from + span * (offset + 1) / (runLength + 1);
            return ((int)MathF.Round(center - width * 0.5f), width);
        }

        if (previous is { } trailingAnchor)
        {
            var available = Math.Max(0, bounds.X2 - trailingAnchor.X2);
            var width = ResolveInsertionWidth(available / (float)runLength, Math.Max(1, medianWidth / 2), medianWidth);
            return (trailingAnchor.X2 + offset * width, width);
        }

        if (next is { } leadingAnchor)
        {
            var available = Math.Max(0, leadingAnchor.X1 - bounds.X1);
            var width = ResolveInsertionWidth(available / (float)runLength, Math.Max(1, medianWidth / 2), medianWidth);
            return (leadingAnchor.X1 - (runLength - offset) * width, width);
        }

        var fallbackWidth = ResolveInsertionWidth((bounds.X2 - bounds.X1) / (float)runLength, 1, medianWidth);
        return (bounds.X1 + offset * fallbackWidth, fallbackWidth);
    }

    /// <summary>
    /// Width of one inserted character: the width of its slot inside the run, capped by a normal character and floored at
    /// <paramref name="minimumWidth"/> so the box stays visible. A run between two anchors passes a one-pixel floor, while
    /// a line-edge run passes half a character so the insertion does not disappear against a flush frame edge.
    /// </summary>
    private static int ResolveInsertionWidth(float slotWidth, int minimumWidth, int medianWidth)
        => Math.Min(medianWidth, Math.Max(minimumWidth, (int)MathF.Round(slotWidth)));

    private static MeikiBox ResolveBounds(MeikiBox lineBox, IReadOnlyList<MeikiChar> originalChars)
    {
        var x1 = lineBox.X1;
        var y1 = lineBox.Y1;
        var x2 = lineBox.X2;
        var y2 = lineBox.Y2;

        if (x2 <= x1 || y2 <= y1)
        {
            x1 = int.MaxValue;
            y1 = int.MaxValue;
            x2 = int.MinValue;
            y2 = int.MinValue;
            foreach (var character in originalChars)
            {
                x1 = Math.Min(x1, character.X1);
                y1 = Math.Min(y1, character.Y1);
                x2 = Math.Max(x2, character.X2);
                y2 = Math.Max(y2, character.Y2);
            }

            if (x2 <= x1)
                x2 = x1 + 1;
            if (y2 <= y1)
                y2 = y1 + 1;
        }

        return new MeikiBox(x1, y1, x2, y2);
    }

    private static int MedianBoxWidth(IReadOnlyList<MeikiChar> chars)
    {
        if (chars.Count == 0)
            return 1;

        var widths = new int[chars.Count];
        for (var index = 0; index < chars.Count; index++)
            widths[index] = Math.Max(1, chars[index].X2 - chars[index].X1);
        Array.Sort(widths);
        return widths[(widths.Length - 1) / 2];
    }

    private static int MedianBoxHeight(IReadOnlyList<MeikiChar> chars)
    {
        if (chars.Count == 0)
            return 1;

        var heights = new int[chars.Count];
        for (var index = 0; index < chars.Count; index++)
            heights[index] = Math.Max(1, chars[index].Y2 - chars[index].Y1);
        Array.Sort(heights);
        return heights[(heights.Length - 1) / 2];
    }
}
