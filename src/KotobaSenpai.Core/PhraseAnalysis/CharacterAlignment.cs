namespace KotobaSenpai.Core.PhraseAnalysis;

/// <summary>Banded edit-distance calculation and unambiguous character alignment for small OCR variations.</summary>
internal static class CharacterAlignment
{
    public static bool IsSameTextOrSmallCharacterVariant(string left, string right)
    {
        if (Math.Min(left.Length, right.Length) >= OcrTextNormalizer.MinimumPunctuationInsensitiveMatchLength
            && !OcrTextNormalizer.HaveSameSentenceFinalPunctuation(left, right))
            return false;
        if (left == right) return true;
        if (Math.Min(left.Length, right.Length) < OcrTextNormalizer.MinimumFuzzyMatchLength) return false;
        if (TryAlign(left, right, out _)) return true;
        if (Math.Min(left.Length, right.Length) < OcrTextNormalizer.MinimumPunctuationInsensitiveMatchLength) return false;

        var leftContent = OcrTextNormalizer.GetFuzzyMatchText(left, ignorePunctuation: true);
        var rightContent = OcrTextNormalizer.GetFuzzyMatchText(right, ignorePunctuation: true);
        return Math.Min(leftContent.Length, rightContent.Length) >= OcrTextNormalizer.MinimumFuzzyMatchLength
            && TryAlign(leftContent, rightContent, out _);
    }

    public static bool TryGetFuzzyMatchEditCount(string left, string right, bool ignorePunctuation,
        int maximumEdits, out int editCount)
    {
        var leftMatchText = OcrTextNormalizer.GetFuzzyMatchText(left, ignorePunctuation);
        var rightMatchText = OcrTextNormalizer.GetFuzzyMatchText(right, ignorePunctuation);
        if (Math.Min(leftMatchText.Length, rightMatchText.Length) < OcrTextNormalizer.MinimumFuzzyMatchLength)
        {
            editCount = int.MaxValue;
            return false;
        }
        return TryAlign(leftMatchText, rightMatchText, maximumEdits, out _, out editCount);
    }

    public static bool TryAlign(string left, string right, out int[] oldToNew)
        => TryAlign(left, right, OcrTextNormalizer.MaximumFuzzyCharacterEdits, out oldToNew, out _);

    public static bool TryAlign(string left, string right, int maximumEdits, out int[] oldToNew)
        => TryAlign(left, right, maximumEdits, out oldToNew, out _);

    public static bool TryAlign(string left, string right, out int[] oldToNew, out int editCount)
        => TryAlign(left, right, OcrTextNormalizer.MaximumFuzzyCharacterEdits, out oldToNew, out editCount);

    public static bool TryAlign(string left, string right, int maximumEdits,
        out int[] oldToNew, out int editCount, bool allowPunctuationEdits = false)
    {
        var bandRadius = maximumEdits;
        var bandWidth = bandRadius * 2 + 1;
        var unreachable = (byte)(maximumEdits + 1);
        oldToNew = Array.Empty<int>();
        editCount = int.MaxValue;
        if (Math.Abs(left.Length - right.Length) > maximumEdits)
            return false;

        var distances = CreateDistanceTable(left.Length, bandWidth, unreachable);
        distances[0, bandRadius] = 0;
        for (var j = 1; j <= Math.Min(right.Length, bandRadius); j++)
            distances[0, j + bandRadius] = (byte)j;

        for (var i = 1; i <= left.Length; i++)
        {
            var firstColumn = Math.Max(0, i - bandRadius);
            var lastColumn = Math.Min(right.Length, i + bandRadius);
            for (var j = firstColumn; j <= lastColumn; j++)
            {
                if (j == 0)
                {
                    distances[i, bandRadius - i] = (byte)i;
                    continue;
                }

                var substitutionCost = left[i - 1] == right[j - 1] ? 0 : 1;
                var best = Math.Min(GetDistance(i - 1, j - 1) + substitutionCost,
                    Math.Min(GetDistance(i - 1, j) + 1, GetDistance(i, j - 1) + 1));
                if (best <= maximumEdits)
                    distances[i, j - i + bandRadius] = (byte)best;
            }
        }

        var totalEdits = GetDistance(left.Length, right.Length);
        if (totalEdits > maximumEdits)
            return false;

        // Keep only character mappings shared by every minimum-edit alignment. Repeated kana can make
        // the whole alignment ambiguous while leaving most token positions safe to rebind.
        var remainingDistances = CreateDistanceTable(left.Length, bandWidth, unreachable);
        remainingDistances[left.Length, right.Length - left.Length + bandRadius] = 0;
        for (var i = left.Length; i >= 0; i--)
        {
            var firstColumn = Math.Max(0, i - bandRadius);
            var lastColumn = Math.Min(right.Length, i + bandRadius);
            for (var j = lastColumn; j >= firstColumn; j--)
            {
                if (i == left.Length && j == right.Length)
                    continue;

                var best = (int)unreachable;
                if (i < left.Length && j < right.Length)
                {
                    var substitutionCost = left[i] == right[j] ? 0 : 1;
                    best = Math.Min(best, GetRemainingDistance(i + 1, j + 1) + substitutionCost);
                }
                if (i < left.Length)
                    best = Math.Min(best, GetRemainingDistance(i + 1, j) + 1);
                if (j < right.Length)
                    best = Math.Min(best, GetRemainingDistance(i, j + 1) + 1);
                if (best <= maximumEdits)
                    remainingDistances[i, j - i + bandRadius] = (byte)best;
            }
        }

        var mappings = Enumerable.Repeat(-1, left.Length).ToArray();
        var ambiguous = new bool[left.Length];
        for (var i = 0; i < left.Length; i++)
        {
            var firstColumn = Math.Max(0, i - bandRadius);
            var lastColumn = Math.Min(right.Length, i + bandRadius);
            for (var j = firstColumn; j <= lastColumn; j++)
            {
                var prefixEdits = GetDistance(i, j);
                var suffixEdits = GetRemainingDistance(i, j);
                if (prefixEdits > maximumEdits || suffixEdits > maximumEdits
                    || prefixEdits + suffixEdits != totalEdits)
                    continue;

                if (j < right.Length)
                {
                    var substitutionCost = left[i] == right[j] ? 0 : 1;
                    if (prefixEdits + substitutionCost + GetRemainingDistance(i + 1, j + 1) == totalEdits)
                    {
                        if (substitutionCost == 0)
                        {
                            if (mappings[i] < 0)
                                mappings[i] = j;
                            else if (mappings[i] != j)
                                ambiguous[i] = true;
                        }
                        else
                        {
                            ambiguous[i] = true;
                            if (!allowPunctuationEdits && (char.IsPunctuation(left[i]) || char.IsPunctuation(right[j])))
                                return false;
                        }
                    }

                    if (prefixEdits + 1 + GetRemainingDistance(i, j + 1) == totalEdits
                        && !allowPunctuationEdits && char.IsPunctuation(right[j]))
                        return false;
                }

                if (prefixEdits + 1 + GetRemainingDistance(i + 1, j) == totalEdits)
                {
                    ambiguous[i] = true;
                    if (!allowPunctuationEdits && char.IsPunctuation(left[i]))
                        return false;
                }
            }
        }

        for (var i = 0; i < mappings.Length; i++)
            if (ambiguous[i]) mappings[i] = -1;
        oldToNew = mappings;
        editCount = totalEdits;
        return true;

        byte[,] CreateDistanceTable(int rows, int columns, byte initialValue)
        {
            var table = new byte[rows + 1, columns];
            for (var i = 0; i <= rows; i++)
                for (var j = 0; j < columns; j++)
                    table[i, j] = initialValue;
            return table;
        }

        byte GetDistance(int i, int j)
        {
            var bandIndex = j - i + bandRadius;
            return i < 0 || i > left.Length || j < 0 || j > right.Length
                || bandIndex < 0 || bandIndex >= bandWidth
                ? unreachable
                : distances[i, bandIndex];
        }

        byte GetRemainingDistance(int i, int j)
        {
            var bandIndex = j - i + bandRadius;
            return i < 0 || i > left.Length || j < 0 || j > right.Length
                || bandIndex < 0 || bandIndex >= bandWidth
                ? unreachable
                : remainingDistances[i, bandIndex];
        }
    }
}
