using KotobaSenpai.Core.Japanese;
using System.Text.RegularExpressions;

namespace KotobaSenpai.Presentation.Wpf.Overlay;

/// <summary>A surface range and the reading assigned to it.</summary>
public sealed record FuriganaSegment(int SurfaceStart, int SurfaceLength, string Reading, bool IsKana);

/// <summary>Pure furigana segmentation and kanji detection rules.</summary>
public static class FuriganaSettings
{
    private static readonly Regex CJKIdeograph = new(@"\p{IsCJKUnifiedIdeographs}", RegexOptions.Compiled);

    /// <summary>True when the surface text contains at least one CJK ideograph (kanji); pure kana/katakana/other scripts are skipped.</summary>
    public static bool ContainsKanji(string text) => CJKIdeograph.IsMatch(text);

    /// <summary>
    /// Distributes a reading over alternating kana and non-kana surface runs. Kana runs that match the reading are
    /// returned without a reading so callers can render pitch markers instead of duplicate furigana text.
    /// </summary>
    public static IReadOnlyList<FuriganaSegment> GetFuriganaSegments(string surface, string reading)
    {
        ArgumentNullException.ThrowIfNull(surface);
        ArgumentNullException.ThrowIfNull(reading);
        if (surface.Length == 0)
            return Array.Empty<FuriganaSegment>();
        if (surface == reading)
            return [new FuriganaSegment(0, surface.Length, string.Empty, surface.All(IsKana))];

        var groups = new List<(string Text, bool IsKana)>();
        for (var i = 0; i < surface.Length;)
        {
            var isKana = IsKana(surface[i]);
            var start = i++;
            while (i < surface.Length && IsKana(surface[i]) == isKana)
                i++;
            groups.Add((surface[start..i], isKana));
        }

        var normalizedReading = Kana.ToHiragana(reading);
        var normalizedGroups = groups
            .Select(group => (group.Text, group.IsKana, NormalizedText: group.IsKana ? Kana.ToHiragana(group.Text) : null))
            .ToArray();
        var distributed = Distribute(normalizedReading, reading, normalizedGroups, 0);
        if (distributed is null)
            return [new FuriganaSegment(0, surface.Length, reading, false)];

        var result = new List<FuriganaSegment>(distributed.Count);
        var surfaceOffset = 0;
        foreach (var segment in distributed)
        {
            result.Add(new FuriganaSegment(
                surfaceOffset,
                segment.Text.Length,
                segment.Reading,
                segment.IsKana));
            surfaceOffset += segment.Text.Length;
        }
        return result;
    }

    private static IReadOnlyList<(string Text, string Reading, bool IsKana)>? Distribute(
        string normalizedReading,
        string originalReading,
        IReadOnlyList<(string Text, bool IsKana, string? NormalizedText)> groups,
        int groupStart)
    {
        if (groupStart >= groups.Count)
            return normalizedReading.Length == 0 ? Array.Empty<(string, string, bool)>() : null;

        var group = groups[groupStart];
        if (group.IsKana)
        {
            if (group.NormalizedText is null || !normalizedReading.StartsWith(group.NormalizedText, StringComparison.Ordinal))
                return null;
            var next = Distribute(
                normalizedReading[group.NormalizedText.Length..],
                originalReading[group.NormalizedText.Length..],
                groups,
                groupStart + 1);
            if (next is null)
                return null;
            return [(group.Text, string.Empty, true), .. next];
        }

        IReadOnlyList<(string Text, string Reading, bool IsKana)>? result = null;
        for (var i = normalizedReading.Length; i >= group.Text.Length; i--)
        {
            var next = Distribute(
                normalizedReading[i..],
                originalReading[i..],
                groups,
                groupStart + 1);
            if (next is null)
                continue;
            if (result is not null)
                return null;
            result = [(group.Text, originalReading[..i], false), .. next];
            if (groups.Count - groupStart == 1)
                break;
        }
        return result;
    }

    private static bool IsKana(char character)
        => (character >= '\u3040' && character <= '\u30ff')
            || (character >= '\u31f0' && character <= '\u31ff');
}
