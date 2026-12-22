using System.Text;

namespace KotobaSenpai.Core.Japanese;

internal static class JapaneseText
{
    internal static bool ContainsKanji(string text)
        => text.EnumerateRunes().Any(IsKanji);

    internal static bool IsAllKanji(string text)
        => text.Length > 0 && text.EnumerateRunes().All(IsKanji);

    internal static bool ContainsJapanese(string text)
        => text.EnumerateRunes().Any(IsJapaneseCharacter);

    internal static bool IsHiraganaReading(string reading)
        => Kana.IsHiraganaReading(reading);

    private static bool IsKanji(Rune rune)
        => rune.Value is >= 0x3400 and <= 0x4DBF
            or >= 0x4E00 and <= 0x9FFF or >= 0xF900 and <= 0xFAFF
            or >= 0x20000 and <= 0x2FA1F or >= 0x30000 and <= 0x323AF;

    private static bool IsJapaneseCharacter(Rune rune)
        => IsKanji(rune)
            || rune.Value is (>= 0x3041 and <= 0x3096) or (>= 0x309D and <= 0x309F)
                or (>= 0x30A1 and <= 0x30FA) or (>= 0x30FD and <= 0x30FF)
                or (>= 0x31F0 and <= 0x31FF)
                or (>= 0xFF66 and <= 0xFF9D);
}
