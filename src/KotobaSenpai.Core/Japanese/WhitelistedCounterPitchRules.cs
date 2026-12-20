namespace KotobaSenpai.Core.Japanese;

internal static class WhitelistedCounterPitchRules
{
    private sealed record Counter(string Surface, string BaseReading, string[] AcceptedSuffixes);

    private static readonly Counter[] Counters =
    [
        new("週間", "しゅうかん", ["しゅうかん"]),
        new("時間", "じかん", ["じかん"]),
        new("年生", "ねんせい", ["ねんせい"]),
        new("ヶ月", "かげつ", ["かげつ"]),
        new("か月", "かげつ", ["かげつ"]),
        new("ヵ月", "かげつ", ["かげつ"]),
        new("カ月", "かげつ", ["かげつ"]),
        new("箇月", "かげつ", ["かげつ"]),
        new("曜日", "ようび", ["ようび"]),
        new("人", "にん", ["にん"]),
        new("回", "かい", ["かい"]),
        new("枚", "まい", ["まい"]),
        new("冊", "さつ", ["さつ"]),
        new("本", "ほん", ["ほん", "ぽん", "ぼん"]),
        new("個", "こ", ["こ"]),
        // Restrict 分 to minutes (ふん/ぷん) so 十分(じゅうぶん) and 十二分(じゅうにぶん) stay on dictionary pitch.
        new("分", "ふん", ["ふん", "ぷん"]),
        new("円", "えん", ["えん"]),
        new("年", "ねん", ["ねん"]),
        new("日", "にち", ["にち"]),
        new("歳", "さい", ["さい"]),
        new("才", "さい", ["さい"]),
        new("階", "かい", ["かい", "がい"]),
    ];

    private static readonly string[] StandardNumbers =
        ["", "いち", "に", "さん", "よん", "ご", "ろく", "なな", "はち", "きゅう"];

    private static readonly Dictionary<int, string> IrregularDayReadings = new()
    {
        [1] = "ついたち",
        [2] = "ふつか",
        [3] = "みっか",
        [4] = "よっか",
        [5] = "いつか",
        [6] = "むいか",
        [7] = "なのか",
        [8] = "ようか",
        [9] = "ここのか",
        [10] = "とおか",
        [14] = "じゅうよっか",
        [20] = "はつか",
        [24] = "にじゅうよっか",
    };

    private static readonly Dictionary<string, int> IrregularDayAccents = new()
    {
        ["ついたち"] = 4,
        ["ふつか"] = 0,
        ["みっか"] = 0,
        ["よっか"] = 0,
        ["いつか"] = 3,
        ["むいか"] = 0,
        ["なのか"] = 0,
        ["ようか"] = 0,
        ["ここのか"] = 4,
        ["とおか"] = 0,
        ["じゅうよっか"] = 3,
        ["はつか"] = 0,
        ["にじゅうよっか"] = 5,
    };

    internal static string? DeriveReading(string surface)
        => Match(surface) is { } match ? match.DerivedReading : null;

    internal static int? ResolvePosition(string surface, string reading)
    {
        if (Match(surface) is not { } match)
            return null;

        var totalMorae = PitchAccent.SplitMorae(reading).Count;
        if (totalMorae == 0)
            return null;

        var position = ResolveAccent(match.Counter, match.IsNan, match.Number, reading);
        return position is int value && value >= 0 && value <= totalMorae ? value : null;
    }

    private static int? ResolveAccent(Counter counter, bool isNan, int number, string reading)
    {
        if (counter.Surface == "人")
        {
            if (reading == "ひとり") return 2;
            if (reading == "ふたり") return 3;
        }
        else if (counter.Surface == "日" && IrregularDayAccents.TryGetValue(reading, out var dayAccent))
        {
            return dayAccent;
        }
        else if (counter.Surface is "歳" or "才" && reading == "はたち")
        {
            return 1;
        }

        string? matchedSuffix = null;
        foreach (var suffix in counter.AcceptedSuffixes)
        {
            if (reading.Length > suffix.Length && reading.EndsWith(suffix, StringComparison.Ordinal))
            {
                matchedSuffix = suffix;
                break;
            }
        }
        if (matchedSuffix is null)
            return null;

        var prefixMorae = PitchAccent.SplitMorae(reading[..^matchedSuffix.Length]);
        if (prefixMorae.Count == 0)
            return null;

        var units = number % 10;
        return counter.Surface switch
        {
            "週間" or "時間" or "年生" or "曜日" => prefixMorae.Count + 1,
            _ when counter.BaseReading == "かげつ" => prefixMorae.Count + 1,
            "回" => isNan ? 1 : (number == 2 ? 0 : prefixMorae.Count + 1),
            "階" => isNan ? 1 : 0,
            "人" => isNan ? 1
                : units == 4 ? 0
                : units is 3 or 5 ? prefixMorae.Count + 1
                : units == 7 && reading.EndsWith("しちにん", StringComparison.Ordinal) ? prefixMorae.Count + 1
                : units == 9 && reading.EndsWith("くにん", StringComparison.Ordinal) ? prefixMorae.Count + 1
                : RetractCounterPrefixAccent(prefixMorae),
            "日" => isNan ? 1 : RetractCounterPrefixAccent(prefixMorae),
            "枚" or "冊" or "本" or "個" or "分" or "円" or "年" or "歳" or "才"
                => RetractCounterPrefixAccent(prefixMorae),
            _ => null,
        };
    }

    private static int RetractCounterPrefixAccent(IReadOnlyList<string> prefixMorae)
    {
        var count = prefixMorae.Count;
        if (count <= 1)
            return count;

        if (PitchAccent.IsSpecialMora(prefixMorae[count - 1]))
            return count - 1;

        // Retract off the second mora of long /u:/ in きゅう / じゅう.
        if (prefixMorae[count - 1] == "う" && EndsWithUVowel(prefixMorae[count - 2]))
            return count - 1;

        return count;
    }

    private static bool EndsWithUVowel(string mora)
        => mora[^1] is 'う' or 'く' or 'ぐ' or 'す' or 'ず' or 'つ' or 'づ'
            or 'ぬ' or 'ふ' or 'ぶ' or 'ぷ' or 'む' or 'ゆ' or 'ゅ' or 'る';

    private static (Counter Counter, bool IsNan, int Number, string DerivedReading)? Match(string surface)
    {
        foreach (var counter in Counters)
        {
            if (!surface.EndsWith(counter.Surface, StringComparison.Ordinal) || surface.Length == counter.Surface.Length)
                continue;

            var prefix = surface[..^counter.Surface.Length];
            if (prefix == "何")
            {
                var nanReading = counter.Surface switch
                {
                    "本" => "なんぼん",
                    "分" => "なんぷん",
                    "階" => "なんがい",
                    _ => "なん" + counter.BaseReading,
                };
                return (counter, true, 0, nanReading);
            }
            if (counter.Surface == "曜日")
            {
                var day = prefix switch
                {
                    "月" => "げつ", "火" => "か", "水" => "すい", "木" => "もく",
                    "金" => "きん", "土" => "ど", "日" => "にち", _ => null,
                };
                return day is null ? null : (counter, false, 0, day + counter.BaseReading);
            }
            if (!JapaneseNumerals.TryParse(prefix, out var number))
                return null;

            return (counter, false, number, DeriveNumericReading(number, counter));
        }
        return null;
    }

    private static string DeriveNumericReading(int number, Counter counter)
    {
        var tens = number / 10;
        var units = number % 10;
        var tensPrefix = tens > 1 ? StandardNumbers[tens] : "";
        var prefix = tens == 0 ? "" : tensPrefix + "じゅう";

        return counter.Surface switch
        {
            "人" => number switch
            {
                1 => "ひとり",
                2 => "ふたり",
                _ when units == 4 => prefix + "よにん",
                _ when units == 7 => prefix + "ななにん",
                _ => prefix + StandardNumbers[units] + "にん",
            },
            "回" => (units is 0 or 1 or 6 or 8 ? Sokuon() : prefix + StandardNumbers[units]) + "かい",
            "枚" => prefix + StandardNumbers[units] + "まい",
            "冊" => (units is 0 or 1 or 8 ? Sokuon() : prefix + StandardNumbers[units]) + "さつ",
            "本" => units switch
            {
                0 or 1 or 6 or 8 => Sokuon() + "ぽん",
                3 => prefix + "さんぼん",
                _ => prefix + StandardNumbers[units] + "ほん",
            },
            "個" => (units is 0 or 1 or 6 or 8 ? Sokuon() : prefix + StandardNumbers[units]) + "こ",
            "分" => units switch
            {
                0 or 1 or 6 or 8 => Sokuon() + "ぷん",
                3 or 4 => prefix + StandardNumbers[units] + "ぷん",
                _ => prefix + StandardNumbers[units] + "ふん",
            },
            "円" => prefix + (units == 4 ? "よえん" : StandardNumbers[units] + "えん"),
            "年" => prefix + (units == 4 ? "よねん" : StandardNumbers[units] + "ねん"),
            "日" => IrregularDayReadings.TryGetValue(number, out var irregularDay)
                ? irregularDay
                : prefix + StandardNumbers[units] + "にち",
            "歳" or "才" => number == 20
                ? "はたち"
                : (units is 0 or 1 or 8 ? Sokuon() : prefix + StandardNumbers[units]) + "さい",
            "階" => units switch
            {
                0 or 1 or 6 or 8 => Sokuon() + "かい",
                3 => prefix + "さんがい",
                _ => prefix + StandardNumbers[units] + "かい",
            },
            "週間" => (units is 0 or 1 or 8 ? Sokuon() : prefix + StandardNumbers[units]) + counter.BaseReading,
            "時間" => (units switch { 4 => prefix + "よ", 7 => prefix + "しち", 9 => prefix + "く", _ => prefix + StandardNumbers[units] })
                + counter.BaseReading,
            "年生" => (units == 4 ? prefix + "よ" : prefix + StandardNumbers[units]) + counter.BaseReading,
            _ when counter.BaseReading == "かげつ"
                => (units is 0 or 1 or 6 or 8 ? Sokuon() : prefix + StandardNumbers[units]) + counter.BaseReading,
            _ => prefix + StandardNumbers[units] + counter.BaseReading,
        };

        string Sokuon() => units switch
        {
            0 => tensPrefix + "じゅっ",
            1 => prefix + "いっ",
            6 => prefix + "ろっ",
            _ => prefix + "はっ",
        };
    }
}
