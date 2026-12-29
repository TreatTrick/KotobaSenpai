using System.Text.RegularExpressions;

namespace KotobaSenpai.Core.Japanese;

internal static partial class JapaneseNumerals
{
    private const string Digits = "〇一二三四五六七八九";

    [GeneratedRegex("[0-9０-９]+")]
    private static partial Regex ArabicRuns();

    internal static string Normalize(string surface)
        => ArabicRuns().Replace(surface, match => TryParseArabic(match.ValueSpan, out var number)
            ? Format(number)
            : match.Value);

    internal static bool IsArabicDigit(char character) => character is >= '0' and <= '9' or >= '０' and <= '９';

    internal static bool IsNumericCharacter(char character)
        => IsArabicDigit(character) || Digits.Contains(character) || "零十百千万億兆".Contains(character);

    internal static bool TryParse(string text, out int number)
    {
        if (TryParseArabic(text, out number))
            return true;

        number = 0;
        if (string.IsNullOrEmpty(text))
            return false;

        // Parse optional [一..九]?千, [一..九]?百, [一..九]?十, [一..九]? strictly in descending order.
        var index = 0;
        if (!TryParsePlace(text, ref index, '千', 1000, ref number)
            || !TryParsePlace(text, ref index, '百', 100, ref number)
            || !TryParsePlace(text, ref index, '十', 10, ref number))
        {
            number = 0;
            return false;
        }

        if (index < text.Length)
        {
            var digit = Digits.IndexOf(text[index]);
            if (digit <= 0 || index + 1 != text.Length)
            {
                number = 0;
                return false;
            }
            number += digit;
        }

        // Enforce strict canonical Kanji numerals (e.g. reject nonstandard "一十").
        return number is >= 1 and <= 9999 && Format(number) == text;
    }

    private static bool TryParsePlace(string text, ref int index, char unitChar, int unitValue, ref int total)
    {
        var unitIndex = text.IndexOf(unitChar, index);
        if (unitIndex < 0)
            return true;

        int multiplier;
        if (unitIndex == index)
        {
            multiplier = 1;
        }
        else if (unitIndex == index + 1)
        {
            multiplier = Digits.IndexOf(text[index]);
            if (multiplier <= 0)
                return false;
        }
        else
        {
            return false;
        }

        total += multiplier * unitValue;
        index = unitIndex + 1;
        return true;
    }

    private static bool TryParseArabic(ReadOnlySpan<char> text, out int number)
    {
        number = 0;
        if (text.Length is < 1 or > 4 || text[0] is '0' or '０')
            return false;
        foreach (var character in text)
        {
            if (!IsArabicDigit(character))
                return false;
            number = number * 10 + (character <= '9' ? character - '0' : character - '０');
        }
        return number is >= 1 and <= 9999;
    }

    private static string Format(int number)
    {
        var thousands = number / 1000;
        var hundreds = (number / 100) % 10;
        var tens = (number / 10) % 10;
        var units = number % 10;
        return string.Concat(
            FormatPlace(thousands, "千"),
            FormatPlace(hundreds, "百"),
            FormatPlace(tens, "十"),
            units == 0 ? string.Empty : Digits[units].ToString());
    }

    private static string FormatPlace(int digit, string unit) => digit switch
    {
        0 => string.Empty,
        1 => unit,
        _ => Digits[digit] + unit,
    };
}
