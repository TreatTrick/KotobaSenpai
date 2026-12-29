namespace KotobaSenpai.Core.Japanese;

internal static class WhitelistedCounterPitchRules
{
    private enum EuphonyKind
    {
        None,
        Sokuon0168,
        Sokuon018,
        Hon,
        Fun,
        Kai,
        Hai,
        Nichi,
        Nin,
        Jikan,
        Ji,
        En,
        Nen,
        Nensei,
        Sai,
        Ken,
    }

    private enum AccentKind
    {
        PrefixRetract,
        CounterHead,
        HeibanUpToTenThenCounterHead,
        Person,
        KaiCounter,
        Day,
        Yen,
        Ban,
    }

    private sealed record CounterSpec(
        string Surface,
        string BaseReading,
        string[] AcceptedSuffixes,
        EuphonyKind Euphony,
        AccentKind Accent,
        int NanAccent,
        string? NanReadingOverride = null);

    private static readonly CounterSpec[] Counters =
    [
        new("週間", "しゅうかん", ["しゅうかん"], EuphonyKind.Sokuon018, AccentKind.CounterHead, NanAccent: 1),
        new("時間", "じかん", ["じかん"], EuphonyKind.Jikan, AccentKind.CounterHead, NanAccent: 3),
        new("年生", "ねんせい", ["ねんせい"], EuphonyKind.Nensei, AccentKind.CounterHead, NanAccent: 0),
        new("ヶ月", "かげつ", ["かげつ"], EuphonyKind.Sokuon0168, AccentKind.CounterHead, NanAccent: 3),
        new("か月", "かげつ", ["かげつ"], EuphonyKind.Sokuon0168, AccentKind.CounterHead, NanAccent: 3),
        new("ヵ月", "かげつ", ["かげつ"], EuphonyKind.Sokuon0168, AccentKind.CounterHead, NanAccent: 3),
        new("カ月", "かげつ", ["かげつ"], EuphonyKind.Sokuon0168, AccentKind.CounterHead, NanAccent: 3),
        new("箇月", "かげつ", ["かげつ"], EuphonyKind.Sokuon0168, AccentKind.CounterHead, NanAccent: 3),
        new("曜日", "ようび", ["ようび"], EuphonyKind.None, AccentKind.CounterHead, NanAccent: 3),
        new("人", "にん", ["にん"], EuphonyKind.Nin, AccentKind.Person, NanAccent: 1),
        new("回", "かい", ["かい"], EuphonyKind.Sokuon0168, AccentKind.KaiCounter, NanAccent: 1),
        new("枚", "まい", ["まい"], EuphonyKind.None, AccentKind.PrefixRetract, NanAccent: 1),
        new("冊", "さつ", ["さつ"], EuphonyKind.Sokuon018, AccentKind.PrefixRetract, NanAccent: 1),
        new("本", "ほん", ["ほん", "ぽん", "ぼん"], EuphonyKind.Hon, AccentKind.PrefixRetract, NanAccent: 1, NanReadingOverride: "なんぼん"),
        new("個", "こ", ["こ"], EuphonyKind.Sokuon0168, AccentKind.PrefixRetract, NanAccent: 1),
        // Restrict 分 to minutes (ふん/ぷん) so 十分(じゅうぶん) and 十二分(じゅうにぶん) stay on dictionary pitch.
        new("分", "ふん", ["ふん", "ぷん"], EuphonyKind.Fun, AccentKind.PrefixRetract, NanAccent: 1, NanReadingOverride: "なんぷん"),
        new("円", "えん", ["えん"], EuphonyKind.En, AccentKind.Yen, NanAccent: 1),
        new("年", "ねん", ["ねん"], EuphonyKind.Nen, AccentKind.PrefixRetract, NanAccent: 1),
        new("日", "にち", ["にち"], EuphonyKind.Nichi, AccentKind.Day, NanAccent: 1),
        new("歳", "さい", ["さい"], EuphonyKind.Sai, AccentKind.PrefixRetract, NanAccent: 1),
        new("才", "さい", ["さい"], EuphonyKind.Sai, AccentKind.PrefixRetract, NanAccent: 1),
        new("階", "かい", ["かい", "がい"], EuphonyKind.Kai, AccentKind.HeibanUpToTenThenCounterHead, NanAccent: 1, NanReadingOverride: "なんがい"),
        new("秒", "びょう", ["びょう"], EuphonyKind.None, AccentKind.PrefixRetract, NanAccent: 1),
        new("時", "じ", ["じ"], EuphonyKind.Ji, AccentKind.PrefixRetract, NanAccent: 1),
        new("台", "だい", ["だい"], EuphonyKind.None, AccentKind.PrefixRetract, NanAccent: 1),
        new("件", "けん", ["けん"], EuphonyKind.Ken, AccentKind.PrefixRetract, NanAccent: 1),
        new("杯", "はい", ["はい", "ぱい", "ばい"], EuphonyKind.Hai, AccentKind.PrefixRetract, NanAccent: 1, NanReadingOverride: "なんばい"),
        new("番", "ばん", ["ばん"], EuphonyKind.None, AccentKind.Ban, NanAccent: 1),
    ];

    private static readonly string[] StandardNumbers =
        ["", "いち", "に", "さん", "よん", "ご", "ろく", "なな", "はち", "きゅう"];

    private static readonly string[] HundredsReadings =
        ["", "ひゃく", "にひゃく", "さんびゃく", "よんひゃく", "ごひゃく", "ろっぴゃく", "ななひゃく", "はっぴゃく", "きゅうひゃく"];

    private static readonly string[] HundredsSokuonReadings =
        ["", "ひゃっ", "にひゃっ", "さんびゃっ", "よんひゃっ", "ごひゃっ", "ろっぴゃっ", "ななひゃっ", "はっぴゃっ", "きゅうひゃっ"];

    private static readonly string[] ThousandsReadings =
        ["", "せん", "にせん", "さんぜん", "よんせん", "ごせん", "ろくせん", "ななせん", "はっせん", "きゅうせん"];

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
        ["いちにち"] = 4,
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

    private static int? ResolveAccent(CounterSpec counter, bool isNan, int number, string reading)
    {
        if (counter.Accent == AccentKind.Person)
        {
            if (reading == "ひとり") return 2;
            if (reading == "ふたり") return 3;
        }
        else if (counter.Accent == AccentKind.Day && IrregularDayAccents.TryGetValue(reading, out var dayAccent))
        {
            return dayAccent;
        }
        else if (counter.Euphony == EuphonyKind.Sai && reading == "はたち")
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
        return counter.Accent switch
        {
            AccentKind.CounterHead => isNan ? counter.NanAccent : prefixMorae.Count + 1,
            AccentKind.KaiCounter => isNan ? counter.NanAccent : (number == 2 ? 0 : prefixMorae.Count + 1),
            AccentKind.HeibanUpToTenThenCounterHead => isNan
                ? counter.NanAccent
                : (number <= 10 ? 0 : prefixMorae.Count + 1),
            AccentKind.Person => isNan ? counter.NanAccent
                : number == 4 ? 0
                : units is 3 or 5 ? prefixMorae.Count + 1
                : units == 7 && reading.EndsWith("しちにん", StringComparison.Ordinal) ? prefixMorae.Count + 1
                : units == 9 && reading.EndsWith("くにん", StringComparison.Ordinal) ? prefixMorae.Count + 1
                : RetractCounterPrefixAccent(prefixMorae),
            AccentKind.Day => isNan ? counter.NanAccent : RetractCounterPrefixAccent(prefixMorae),
            AccentKind.Yen => isNan ? counter.NanAccent
                : number is 1 or 10 or 100 or 1000 ? 0
                : RetractCounterPrefixAccent(prefixMorae),
            AccentKind.Ban => isNan ? counter.NanAccent
                : number == 3 ? 0
                : RetractCounterPrefixAccent(prefixMorae),
            AccentKind.PrefixRetract => isNan ? counter.NanAccent : RetractCounterPrefixAccent(prefixMorae),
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

    private static (CounterSpec Counter, bool IsNan, int Number, string DerivedReading)? Match(string surface)
    {
        foreach (var counter in Counters)
        {
            if (!surface.EndsWith(counter.Surface, StringComparison.Ordinal) || surface.Length == counter.Surface.Length)
                continue;

            var prefix = surface[..^counter.Surface.Length];
            if (prefix == "何")
                return (counter, true, 0, counter.NanReadingOverride ?? ("なん" + counter.BaseReading));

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

    private static string DeriveNumericReading(int number, CounterSpec counter)
    {
        if (counter.Euphony == EuphonyKind.Nin)
        {
            if (number == 1) return "ひとり";
            if (number == 2) return "ふたり";
        }
        else if (counter.Euphony == EuphonyKind.Nichi && IrregularDayReadings.TryGetValue(number, out var irregularDay))
        {
            return irregularDay;
        }
        else if (counter.Euphony == EuphonyKind.Sai && number == 20)
        {
            return "はたち";
        }

        var thousands = number / 1000;
        var hundreds = (number / 100) % 10;
        var tens = (number / 10) % 10;
        var units = number % 10;

        // Exact multiples of 1000 end in ん, triggering voiced/p-sound sandhi on Hon, Fun, Hai, and Kai.
        if (number % 1000 == 0)
        {
            var thousandPrefix = ThousandsReadings[thousands];
            var suffix = counter.Euphony switch
            {
                EuphonyKind.Hon => "ぼん",
                EuphonyKind.Fun => "ぷん",
                EuphonyKind.Hai => "ばい",
                EuphonyKind.Kai => "がい",
                _ => counter.BaseReading,
            };
            return thousandPrefix + suffix;
        }

        // Exact multiples of 100 geminate (ひゃっ) before k-initial and h-initial (-> p) counters, not s-initial counters.
        if (number % 100 == 0)
        {
            var thousandPart = ThousandsReadings[thousands];
            var sokuonSuffix = counter.Euphony switch
            {
                EuphonyKind.Sokuon0168 or EuphonyKind.Ken or EuphonyKind.Kai
                    => counter.BaseReading,
                EuphonyKind.Hon => "ぽん",
                EuphonyKind.Fun => "ぷん",
                EuphonyKind.Hai => "ぱい",
                _ => null,
            };
            return sokuonSuffix is not null
                ? thousandPart + HundredsSokuonReadings[hundreds] + sokuonSuffix
                : thousandPart + HundredsReadings[hundreds] + counter.BaseReading;
        }

        var higherPrefix = ThousandsReadings[thousands] + HundredsReadings[hundreds];
        var tensStem = tens switch
        {
            0 => string.Empty,
            1 => string.Empty,
            _ => StandardNumbers[tens],
        };
        var tensPrefix = tens == 0 ? higherPrefix : higherPrefix + tensStem + "じゅう";

        return counter.Euphony switch
        {
            EuphonyKind.Nin => units switch
            {
                4 => tensPrefix + "よにん",
                7 => tensPrefix + "ななにん",
                _ => tensPrefix + StandardNumbers[units] + "にん",
            },
            EuphonyKind.Sokuon0168 => (units is 0 or 1 or 6 or 8 ? Sokuon() : tensPrefix + StandardNumbers[units]) + counter.BaseReading,
            EuphonyKind.Sokuon018 or EuphonyKind.Sai => (units is 0 or 1 or 8 ? Sokuon() : tensPrefix + StandardNumbers[units]) + counter.BaseReading,
            EuphonyKind.Ken => (units is 0 or 1 or 6 or 8 ? Sokuon() : tensPrefix + StandardNumbers[units]) + "けん",
            EuphonyKind.Hon => units switch
            {
                0 or 1 or 6 or 8 => Sokuon() + "ぽん",
                3 => tensPrefix + "さんぼん",
                _ => tensPrefix + StandardNumbers[units] + "ほん",
            },
            EuphonyKind.Hai => units switch
            {
                0 or 1 or 6 or 8 => Sokuon() + "ぱい",
                3 => tensPrefix + "さんばい",
                _ => tensPrefix + StandardNumbers[units] + "はい",
            },
            EuphonyKind.Fun => units switch
            {
                0 or 1 or 6 or 8 => Sokuon() + "ぷん",
                3 or 4 => tensPrefix + StandardNumbers[units] + "ぷん",
                _ => tensPrefix + StandardNumbers[units] + "ふん",
            },
            EuphonyKind.Kai => units switch
            {
                0 or 1 or 6 or 8 => Sokuon() + "かい",
                3 => tensPrefix + "さんがい",
                _ => tensPrefix + StandardNumbers[units] + "かい",
            },
            EuphonyKind.En => tensPrefix + (units == 4 ? "よえん" : StandardNumbers[units] + "えん"),
            EuphonyKind.Nen => tensPrefix + (units == 4 ? "よねん" : StandardNumbers[units] + "ねん"),
            EuphonyKind.Nensei => tensPrefix + (units == 4 ? "よねんせい" : StandardNumbers[units] + "ねんせい"),
            EuphonyKind.Jikan => tensPrefix + (units switch
            {
                4 => "よ",
                7 => "しち",
                9 => "く",
                _ => StandardNumbers[units],
            }) + "じかん",
            EuphonyKind.Ji => tensPrefix + (units switch
            {
                4 => "よ",
                7 => "しち",
                9 => "く",
                _ => StandardNumbers[units],
            }) + "じ",
            _ => tensPrefix + StandardNumbers[units] + counter.BaseReading,
        };

        string Sokuon() => units switch
        {
            0 => higherPrefix + tensStem + "じゅっ",
            1 => tensPrefix + "いっ",
            6 => tensPrefix + "ろっ",
            _ => tensPrefix + "はっ",
        };
    }
}
