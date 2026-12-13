namespace KotobaSenpai.Platform.Windows.Ocr.MeikiOcr;

/// <summary>
/// Filters decoded OCR lines using aggregate confidence thresholds, short-fragment rules, and aspect-ratio sanity
/// checks before ruby filtering.
/// </summary>
internal static class MeikiLineConfidenceGate
{
    internal readonly record struct Thresholds(
        float MinLineMeanConfidence,
        float MinLineMaxConfidence,
        float MinShortFragmentConfidence,
        float MinMalformedAspectConfidence,
        float MaxNormalAspectRatio,
        float MaxThinAspectRatio)
    {
        public Thresholds()
            : this(0.55f, 0.68f, 0.75f, 0.70f, 4.5f, 6.0f)
        {
        }
    }

    internal static Thresholds DefaultThresholds { get; } = new();

    private static readonly HashSet<char> AspectExemptGlyphs =
    [
        '一', 'ー', '―', '－', '…', '‥', '|', '｜', '「', '」', '『', '』', '(', ')', '（', '）',
    ];

    internal static (IReadOnlyList<MeikiLine> Lines, int RejectedLineCount, int RejectedMalformedCharCount) Filter(
        IReadOnlyList<MeikiLine> lines,
        Thresholds? thresholds = null)
    {
        ArgumentNullException.ThrowIfNull(lines);
        if (lines.Count == 0)
            return (lines, 0, 0);

        var t = thresholds ?? DefaultThresholds;
        var accepted = new List<MeikiLine>(lines.Count);
        var rejectedLines = 0;
        var rejectedMalformedChars = 0;

        foreach (var line in lines)
        {
            if (line.Chars.Count == 0)
            {
                rejectedLines++;
                continue;
            }

            var filteredChars = new List<MeikiChar>(line.Chars.Count);
            var strippedCount = 0;
            foreach (var c in line.Chars)
            {
                if (IsLowConfidenceMalformedBox(c, t))
                {
                    strippedCount++;
                    continue;
                }

                filteredChars.Add(c);
            }

            rejectedMalformedChars += strippedCount;
            if (filteredChars.Count == 0)
            {
                rejectedLines++;
                continue;
            }

            var (meanConf, maxConf) = ComputeLineConfidence(filteredChars);
            if (meanConf < t.MinLineMeanConfidence || maxConf < t.MinLineMaxConfidence)
            {
                rejectedLines++;
                continue;
            }

            if (filteredChars.Count <= 2)
            {
                var hasJapaneseOrAlphanumeric = filteredChars.Any(c => IsJapaneseOrAlphanumeric(c.Char));
                if (!hasJapaneseOrAlphanumeric || meanConf < t.MinShortFragmentConfidence)
                {
                    rejectedLines++;
                    continue;
                }
            }

            if (strippedCount > 0)
            {
                var text = new string(filteredChars.Select(c => c.Char).ToArray());
                accepted.Add(new MeikiLine(text, filteredChars));
            }
            else
            {
                accepted.Add(line);
            }
        }

        return (accepted, rejectedLines, rejectedMalformedChars);
    }

    private static bool IsLowConfidenceMalformedBox(MeikiChar c, Thresholds t)
    {
        if (c.Conf >= t.MinMalformedAspectConfidence || AspectExemptGlyphs.Contains(c.Char))
            return false;

        var width = Math.Max(1, c.X2 - c.X1);
        var height = Math.Max(1, c.Y2 - c.Y1);
        var widthToHeight = (float)width / height;
        var heightToWidth = (float)height / width;
        return widthToHeight > t.MaxNormalAspectRatio || heightToWidth > t.MaxThinAspectRatio;
    }

    private static (float MeanConf, float MaxConf) ComputeLineConfidence(IReadOnlyList<MeikiChar> chars)
    {
        var sum = 0f;
        var max = float.MinValue;
        var count = 0;

        foreach (var c in chars)
        {
            if (MeikiOcrResultDecoder.IsPunctuation(c.Char))
                continue;

            sum += c.Conf;
            if (c.Conf > max)
                max = c.Conf;
            count++;
        }

        if (count == 0)
        {
            foreach (var c in chars)
            {
                sum += c.Conf;
                if (c.Conf > max)
                    max = c.Conf;
                count++;
            }
        }

        return count == 0 ? (0f, 0f) : (sum / count, max);
    }

    private static bool IsJapaneseOrAlphanumeric(char ch)
        => ch is (>= '\u3041' and <= '\u3096')
            or (>= '\u309D' and <= '\u309F')
            or (>= '\u30A1' and <= '\u30FA')
            or (>= '\u30FD' and <= '\u30FF')
            or (>= '\u31F0' and <= '\u31FF')
            or (>= '\uFF66' and <= '\uFF9D')
            or (>= '\u3400' and <= '\u4DBF')
            or (>= '\u4E00' and <= '\u9FFF')
            or (>= '\uF900' and <= '\uFAFF')
            || char.IsAsciiLetterOrDigit(ch);
}
