using KotobaSenpai.Core.Dictionary;
using KotobaSenpai.Core.Japanese;
using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.Tokenization;
using KotobaSenpai.Core.WordGrouping;

namespace KotobaSenpai.Core.Tests.WordGrouping;

public sealed class SpanPitchResolverTests
{
    [Theory]
    [InlineData("一週間", "いっしゅうかん", 3, SpanPitchSource.Dictionary)]
    [InlineData("1週間", "いっしゅうかん", 3, SpanPitchSource.Dictionary)]
    [InlineData("１週間", "いっしゅうかん", 3, SpanPitchSource.Dictionary)]
    [InlineData("一時間", "いちじかん", 3, SpanPitchSource.Dictionary)]
    [InlineData("二週間", "にしゅうかん", 2, SpanPitchSource.CounterRule)]
    [InlineData("三週間", "さんしゅうかん", 3, SpanPitchSource.CounterRule)]
    [InlineData("四時間", "よじかん", 2, SpanPitchSource.CounterRule)]
    [InlineData("三年生", "さんねんせい", 3, SpanPitchSource.CounterRule)]
    [InlineData("三ヶ月", "さんかげつ", 3, SpanPitchSource.CounterRule)]
    [InlineData("火曜日", "かようび", 2, SpanPitchSource.CounterRule)]
    [InlineData("五人", "ごにん", 2, SpanPitchSource.CounterRule)]
    [InlineData("12人", "じゅうににん", 3, SpanPitchSource.CounterRule)]
    [InlineData("四人", "よにん", 0, SpanPitchSource.CounterRule)]
    [InlineData("一人", "ひとり", 2, SpanPitchSource.CounterRule)]
    [InlineData("二人", "ふたり", 3, SpanPitchSource.CounterRule)]
    [InlineData("四回", "よんかい", 3, SpanPitchSource.CounterRule)]
    [InlineData("二回", "にかい", 0, SpanPitchSource.CounterRule)]
    [InlineData("12回", "じゅうにかい", 4, SpanPitchSource.CounterRule)]
    [InlineData("五枚", "ごまい", 1, SpanPitchSource.CounterRule)]
    [InlineData("12枚", "じゅうにまい", 3, SpanPitchSource.CounterRule)]
    [InlineData("三冊", "さんさつ", 1, SpanPitchSource.CounterRule)]
    [InlineData("12冊", "じゅうにさつ", 3, SpanPitchSource.CounterRule)]
    [InlineData("九本", "きゅうほん", 1, SpanPitchSource.CounterRule)]
    [InlineData("12本", "じゅうにほん", 3, SpanPitchSource.CounterRule)]
    [InlineData("三個", "さんこ", 1, SpanPitchSource.CounterRule)]
    [InlineData("12個", "じゅうにこ", 3, SpanPitchSource.CounterRule)]
    [InlineData("3分", "さんぷん", 1, SpanPitchSource.CounterRule)]
    [InlineData("15分", "じゅうごふん", 3, SpanPitchSource.CounterRule)]
    [InlineData("五円", "ごえん", 1, SpanPitchSource.CounterRule)]
    [InlineData("12円", "じゅうにえん", 3, SpanPitchSource.CounterRule)]
    [InlineData("二年", "にねん", 1, SpanPitchSource.CounterRule)]
    [InlineData("12年", "じゅうにねん", 3, SpanPitchSource.CounterRule)]
    [InlineData("12日", "じゅうににち", 3, SpanPitchSource.CounterRule)]
    [InlineData("14日", "じゅうよっか", 3, SpanPitchSource.CounterRule)]
    [InlineData("二十日", "はつか", 0, SpanPitchSource.CounterRule)]
    [InlineData("三歳", "さんさい", 1, SpanPitchSource.CounterRule)]
    [InlineData("12歳", "じゅうにさい", 3, SpanPitchSource.CounterRule)]
    [InlineData("二十歳", "はたち", 1, SpanPitchSource.CounterRule)]
    [InlineData("四階", "よんかい", 0, SpanPitchSource.CounterRule)]
    [InlineData("11階", "じゅういっかい", 5, SpanPitchSource.CounterRule)]
    [InlineData("12階", "じゅうにかい", 4, SpanPitchSource.CounterRule)]
    [InlineData("何階", "なんがい", 1, SpanPitchSource.CounterRule)]
    [InlineData("1円", "いちえん", 0, SpanPitchSource.CounterRule)]
    [InlineData("10円", "じゅうえん", 0, SpanPitchSource.CounterRule)]
    [InlineData("100円", "ひゃくえん", 0, SpanPitchSource.CounterRule)]
    [InlineData("1000円", "せんえん", 0, SpanPitchSource.CounterRule)]
    [InlineData("200円", "にひゃくえん", 3, SpanPitchSource.CounterRule)]
    [InlineData("1日", "いちにち", 4, SpanPitchSource.CounterRule)]
    [InlineData("14人", "じゅうよにん", 3, SpanPitchSource.CounterRule)]
    [InlineData("24人", "にじゅうよにん", 4, SpanPitchSource.CounterRule)]
    [InlineData("何週間", "なんしゅうかん", 1, SpanPitchSource.CounterRule)]
    [InlineData("何年生", "なんねんせい", 0, SpanPitchSource.CounterRule)]
    [InlineData("100回", "ひゃっかい", 3, SpanPitchSource.CounterRule)]
    [InlineData("300本", "さんびゃっぽん", 3, SpanPitchSource.CounterRule)]
    [InlineData("1000本", "せんぼん", 1, SpanPitchSource.CounterRule)]
    [InlineData("10秒", "じゅうびょう", 1, SpanPitchSource.CounterRule)]
    [InlineData("30秒", "さんじゅうびょう", 3, SpanPitchSource.CounterRule)]
    [InlineData("4時", "よじ", 1, SpanPitchSource.CounterRule)]
    [InlineData("12時", "じゅうにじ", 3, SpanPitchSource.CounterRule)]
    [InlineData("3台", "さんだい", 1, SpanPitchSource.CounterRule)]
    [InlineData("1件", "いっけん", 1, SpanPitchSource.CounterRule)]
    [InlineData("3杯", "さんばい", 1, SpanPitchSource.CounterRule)]
    [InlineData("3番", "さんばん", 0, SpanPitchSource.CounterRule)]
    [InlineData("2番", "にばん", 1, SpanPitchSource.CounterRule)]
    [InlineData("18番", "じゅうはちばん", 4, SpanPitchSource.CounterRule)]
    public void ResolvesDictionaryBeforeCounterRules(string surface, string reading, int position, SpanPitchSource source)
    {
        var dictionary = new AccentDictionary
        {
            Entries = { [("一週間", "いっしゅうかん")] = [3], [("一時間", "いちじかん")] = [3] },
        };
        var pitch = Assert.Single(new SpanPitchResolver(dictionary).Resolve([Word(surface, reading)]));
        Assert.NotNull(pitch);
        Assert.Equal(source, pitch.Source);
        Assert.Equal([position], pitch.Positions);
    }

    [Fact]
    public void UsesExactReadingAndNeverQueriesDictionaryForm()
    {
        var dictionary = new AccentDictionary
        {
            Entries = { [("額", "ひたい")] = [0], [("食べる", "たべて")] = [2], [("頭", "こうべ")] = [0, 3] },
        };
        var resolver = new SpanPitchResolver(dictionary);
        var words = new[] { Word("額", "がく").WithOverriddenReading("ひたい"), Word("食べて", "たべて", "食べる"),
            Word("三軒", "さんげん"), Word("頭", "あたま"), Word("頭", "こうべ"), Word("三週間", "みっか") };
        var results = resolver.Resolve(words).ToArray();
        Assert.Equal([0], results[0]!.Positions);
        Assert.All(results[1..4], Assert.Null);
        Assert.Equal([0, 3], results[4]!.Positions);
        Assert.Null(results[5]);
        Assert.DoesNotContain(("食べる", "たべて"), dictionary.LastRequest);
        Assert.Equal(1, dictionary.CallCount);
    }

    [Fact]
    public void ManualOverrideWinsOnlyForTheExactReading()
    {
        var dictionary = new AccentDictionary
        {
            Entries = { [("額", "ひたい")] = [0], [("額", "がく")] = [0, 2] },
        };
        var overrides = new Dictionary<(string, string), IReadOnlyList<int>> { [("額", "ひたい")] = [2] };
        var results = new SpanPitchResolver(dictionary, overrides).Resolve([Word("額", "ひたい"), Word("額", "がく")]);
        Assert.Equal(SpanPitchSource.ManualOverride, results[0]!.Source);
        Assert.Equal([2], results[0]!.Positions);
        Assert.Equal(SpanPitchSource.Dictionary, results[1]!.Source);
        Assert.Equal([("額", "がく")], dictionary.LastRequest);
    }

    [Fact]
    public void PrefersOriginalManualOverrideAndFallsBackToTheNormalizedSurface()
    {
        var dictionary = new AccentDictionary { Entries = { [("1週間", "いっしゅうかん")] = [2] } };
        var overrides = new Dictionary<(string, string), IReadOnlyList<int>>
        {
            [("1週間", "いっしゅうかん")] = [1],
            [("一週間", "いっしゅうかん")] = [3],
        };
        var results = new SpanPitchResolver(dictionary, overrides)
            .Resolve([Word("1週間", "いっしゅうかん"), Word("１週間", "いっしゅうかん")]);

        Assert.All(results, pitch => Assert.Equal(SpanPitchSource.ManualOverride, pitch!.Source));
        Assert.Equal([1], results[0]!.Positions);
        Assert.Equal([3], results[1]!.Positions);
        Assert.Equal(0, dictionary.CallCount);
    }

    [Fact]
    public void FallsBackToMorphologicalRulesOnlyWhenDictionaryMissesAndReadingIsNotOverridden()
    {
        var dictionary = new AccentDictionary
        {
            Entries =
            {
                [("食べる", "たべて")] = [2],
                [("論理的", "ろんりてき")] = [0],
            },
        };
        var tabete = new GroupedWord(
            new LookupSpan(
                [
                    new Token("食べ", "食べる", "食べる", "タベ", "タベル", "タベ",
                        new("動詞", "一般", "", ""), "下一段-バ行", "連用形-一般", "2", 0, "C1", "M4@1"),
                    new Token("て", "て", "て", "テ", "テ", "テ",
                        new("助詞", "接続助詞", "", ""), "*", "*", "*", 2, "動詞%F1,形容詞%F2@-1", "*"),
                ],
                "食べる",
                []),
            new ScreenRect(0, 0, 30, 10));
        var overriddenTabete = tabete.WithOverriddenReading("たべて");
        var ronriteki = new GroupedWord(
            new LookupSpan(
                [
                    new Token("論理", "論理", "論理", "ロンリ", "ロンリ", "ロンリ",
                        new("名詞", "普通名詞", "", ""), "*", "*", "1", 0, "C1", "*"),
                    new Token("的", "的", "的", "テキ", "テキ", "テキ",
                        new("接尾辞", "形状詞的", "", ""), "*", "*", "*", 2, "C4", "*"),
                ],
                "論理的",
                []),
            new ScreenRect(0, 0, 30, 10));
        var tabeyou = new GroupedWord(
            new Token("食べよう", "食べる", "食べる", "タベヨウ", "タベル", "タベヨー",
                new("動詞", "一般", "", ""), "下一段-バ行", "意志推量形", "2", 0, "C1", "M1@1"),
            new ScreenRect(0, 0, 40, 10));
        var plainNoun = Word("桜", "さくら");

        var results = new SpanPitchResolver(dictionary)
            .Resolve([tabete, overriddenTabete, ronriteki, tabeyou, plainNoun]);

        Assert.Equal(SpanPitchSource.MorphologicalRule, results[0]!.Source);
        Assert.Equal([1], results[0]!.Positions);
        Assert.Null(results[1]);
        Assert.Equal(SpanPitchSource.Dictionary, results[2]!.Source);
        Assert.Equal([0], results[2]!.Positions);
        Assert.Equal(SpanPitchSource.MorphologicalRule, results[3]!.Source);
        Assert.Equal([3], results[3]!.Positions);
        Assert.Null(results[4]);
    }

    [Fact]
    public void FallsBackToUniqueKanjiEntryForPureKanaWords()
    {
        var dictionary = new AccentDictionary
        {
            Entries = { [("何", "なに")] = [1] },
        };
        var nani = new GroupedWord(
            new LookupSpan(
                [new Token("なに", "何", "なに", "ナニ", "ナニ", "ナニ", new("名詞", "普通名詞", "", ""), "", "", "0", 0)],
                "何",
                [new DictionaryEntry("何", "なに", [])]),
            new ScreenRect(0, 0, 20, 10));

        var pitch = Assert.Single(new SpanPitchResolver(dictionary).Resolve([nani]));

        Assert.NotNull(pitch);
        Assert.Equal(SpanPitchSource.Dictionary, pitch.Source);
        Assert.Equal([1], pitch.Positions);
    }

    [Fact]
    public void PrefersExactKanaDictionaryEntryOverKanjiFallback()
    {
        var dictionary = new AccentDictionary
        {
            Entries =
            {
                [("なに", "なに")] = [0],
                [("何", "なに")] = [1],
            },
        };
        var nani = new GroupedWord(
            new LookupSpan(
                [new Token("なに", "何", "なに", "ナニ", "ナニ", "ナニ", new("名詞", "普通名詞", "", ""), "", "", "0", 0)],
                "何",
                [new DictionaryEntry("何", "なに", [])]),
            new ScreenRect(0, 0, 20, 10));

        var pitch = Assert.Single(new SpanPitchResolver(dictionary).Resolve([nani]));

        Assert.NotNull(pitch);
        Assert.Equal(SpanPitchSource.Dictionary, pitch.Source);
        Assert.Equal([0], pitch.Positions);
    }

    [Fact]
    public void DoesNotFallBackToKanjiHeadwordWhenPureKanaWordHasMultipleEntries()
    {
        var dictionary = new AccentDictionary
        {
            Entries =
            {
                [("橋", "はし")] = [2],
                [("箸", "はし")] = [1],
            },
        };
        var hashi = new GroupedWord(
            new LookupSpan(
                [new Token("はし", "橋", "はし", "ハシ", "ハシ", "ハシ", new("名詞", "普通名詞", "", ""), "", "", "0", 0)],
                "はし",
                [new DictionaryEntry("橋", "はし", []), new DictionaryEntry("箸", "はし", [])]),
            new ScreenRect(0, 0, 20, 10));

        var pitch = Assert.Single(new SpanPitchResolver(dictionary).Resolve([hashi]));

        Assert.Null(pitch);
        Assert.DoesNotContain(("橋", "はし"), dictionary.LastRequest);
        Assert.DoesNotContain(("箸", "はし"), dictionary.LastRequest);
    }

    [Fact]
    public void DoesNotQueryKanjiHeadwordWhenPureKanaInflectedFormHasDifferentReadingFromEntry()
    {
        var dictionary = new AccentDictionary
        {
            Entries = { [("食べる", "たべて")] = [2] },
        };
        var tabete = new GroupedWord(
            new LookupSpan(
                [
                    new Token("たべ", "食べる", "たべる", "タベ", "タベル", "タベ",
                        new("動詞", "一般", "", ""), "下一段-バ行", "連用形-一般", "2", 0, "C1", "M4@1"),
                    new Token("て", "て", "て", "テ", "テ", "テ",
                        new("助詞", "接続助詞", "", ""), "*", "*", "*", 2, "動詞%F1,形容詞%F2@-1", "*"),
                ],
                "食べる",
                [new DictionaryEntry("食べる", "たべる", [])]),
            new ScreenRect(0, 0, 30, 10));

        var pitch = Assert.Single(new SpanPitchResolver(dictionary).Resolve([tabete]));

        Assert.NotNull(pitch);
        Assert.Equal(SpanPitchSource.MorphologicalRule, pitch.Source);
        Assert.Equal([1], pitch.Positions);
        Assert.DoesNotContain(("食べる", "たべて"), dictionary.LastRequest);
    }

    [Fact]
    public void FallsBackToKanjiLookupKeyWhenSinglePureKanaEntryUsesKanaHeadword()
    {
        var dictionary = new AccentDictionary
        {
            Entries = { [("何", "なに")] = [1] },
        };
        var nani = new GroupedWord(
            new LookupSpan(
                [new Token("なに", "何", "なに", "ナニ", "ナニ", "ナニ", new("名詞", "普通名詞", "", ""), "", "", "0", 0)],
                "何",
                [new DictionaryEntry("なに", "なに", [])]),
            new ScreenRect(0, 0, 20, 10));

        var pitch = Assert.Single(new SpanPitchResolver(dictionary).Resolve([nani]));

        Assert.NotNull(pitch);
        Assert.Equal(SpanPitchSource.Dictionary, pitch.Source);
        Assert.Equal([1], pitch.Positions);
    }

    [Fact]
    public void FallsBackToUniqueKanjiHeadwordAcrossMultipleReadingsOfSameKanjiEntry()
    {
        var dictionary = new AccentDictionary
        {
            Entries = { [("何", "なに")] = [1] },
        };
        var nani = new GroupedWord(
            new LookupSpan(
                [new Token("なに", "何", "なに", "ナニ", "ナニ", "ナニ", new("名詞", "普通名詞", "", ""), "", "", "0", 0)],
                "何",
                [new DictionaryEntry("何", "なに", []), new DictionaryEntry("何", "なん", [])]),
            new ScreenRect(0, 0, 20, 10));

        var pitch = Assert.Single(new SpanPitchResolver(dictionary).Resolve([nani]));

        Assert.NotNull(pitch);
        Assert.Equal(SpanPitchSource.Dictionary, pitch.Source);
        Assert.Equal([1], pitch.Positions);
    }

    [Fact]
    public void FallsBackToUniqueKanjiHeadwordForPureKanaSecondaryReading()
    {
        var dictionary = new AccentDictionary
        {
            Entries = { [("明日", "あす")] = [2] },
        };
        var asu = new GroupedWord(
            new LookupSpan(
                [new Token("あす", "明日", "あす", "アス", "アス", "アス", new("名詞", "普通名詞", "", ""), "", "", "2", 0)],
                "明日",
                [new DictionaryEntry("明日", "あした", [], ["あした", "あす", "みょうにち"])]),
            new ScreenRect(0, 0, 20, 10));

        var pitch = Assert.Single(new SpanPitchResolver(dictionary).Resolve([asu]));

        Assert.NotNull(pitch);
        Assert.Equal(SpanPitchSource.Dictionary, pitch.Source);
        Assert.Equal([2], pitch.Positions);
    }

    [Fact]
    public void DoesNotFallBackWhenPureKanaSecondaryReadingMatchesMultipleKanjiHeadwords()
    {
        var dictionary = new AccentDictionary
        {
            Entries =
            {
                [("昨日", "さくじつ")] = [2],
                [("朔日", "さくじつ")] = [2],
            },
        };
        var sakujitsu = new GroupedWord(
            new LookupSpan(
                [new Token("さくじつ", "昨日", "さくじつ", "サクジツ", "サクジツ", "サクジツ", new("名詞", "普通名詞", "", ""), "", "", "2", 0)],
                "さくじつ",
                [
                    new DictionaryEntry("昨日", "きのう", [], ["きのう", "さくじつ"]),
                    new DictionaryEntry("朔日", "さくじつ", [], ["さくじつ"]),
                ]),
            new ScreenRect(0, 0, 40, 10));

        var pitch = Assert.Single(new SpanPitchResolver(dictionary).Resolve([sakujitsu]));

        Assert.Null(pitch);
        Assert.DoesNotContain(("昨日", "さくじつ"), dictionary.LastRequest);
        Assert.DoesNotContain(("朔日", "さくじつ"), dictionary.LastRequest);
    }

    [Fact]
    public void DoesNotFallBackToKanjiHeadwordForPureFunctionTokens()
    {
        var dictionary = new AccentDictionary
        {
            Entries = { [("手", "て")] = [1] },
        };
        var particleTe = new GroupedWord(
            new LookupSpan(
                [new Token("て", "て", "て", "テ", "テ", "テ", new("助詞", "接続助詞", "", ""), "*", "*", "*", 0)],
                "て",
                [new DictionaryEntry("手", "て", [])]),
            new ScreenRect(0, 0, 20, 10));

        var pitch = Assert.Single(new SpanPitchResolver(dictionary).Resolve([particleTe]));

        Assert.Null(pitch);
        Assert.DoesNotContain(("手", "て"), dictionary.LastRequest);
    }

    [Fact]
    public void DoesNotQueryDictionaryForStandaloneParticlesOrAuxiliaries()
    {
        var dictionary = new AccentDictionary
        {
            Entries =
            {
                [("は", "は")] = [1],
                [("に", "に")] = [1],
                [("で", "で")] = [1],
                [("も", "も")] = [1],
                [("へ", "へ")] = [1],
                [("や", "や")] = [1],
                [("です", "です")] = [1],
                [("だ", "だ")] = [1],
            },
        };
        var words = new[]
        {
            FunctionWord("は", "ハ", "助詞"),
            FunctionWord("に", "ニ", "助詞"),
            FunctionWord("で", "デ", "助詞"),
            FunctionWord("も", "モ", "助詞"),
            FunctionWord("へ", "ヘ", "助詞"),
            FunctionWord("や", "ヤ", "助詞"),
            FunctionWord("です", "デス", "助動詞"),
            FunctionWord("だ", "ダ", "助動詞"),
        };

        var results = new SpanPitchResolver(dictionary).Resolve(words);

        Assert.All(results, Assert.Null);
        Assert.Equal(0, dictionary.CallCount);
    }

    [Fact]
    public void DoesNotQueryDictionaryForStandalonePrefixesOrSuffixes()
    {
        var dictionary = new AccentDictionary
        {
            Entries =
            {
                [("お", "お")] = [1],
                [("ちゃん", "ちゃん")] = [1],
                [("君", "くん")] = [0],
                [("的", "てき")] = [0],
                [("風", "ふう")] = [1],
            },
        };
        var words = new[]
        {
            FunctionWord("お", "オ", "接頭辞"),
            FunctionWord("ちゃん", "チャン", "接尾辞"),
            FunctionWord("君", "クン", "接尾辞"),
            FunctionWord("的", "テキ", "接尾辞"),
            FunctionWord("風", "フウ", "接尾辞"),
        };

        var results = new SpanPitchResolver(dictionary).Resolve(words);

        Assert.All(results, Assert.Null);
        Assert.Equal(0, dictionary.CallCount);
    }

    [Fact]
    public void RejectsBunSuffixForMinuteCounterAndDerivesExpandedCounterReadings()
    {
        var dictionary = new AccentDictionary();
        var resolver = new SpanPitchResolver(dictionary);
        var results = resolver.Resolve([Word("十分", "じゅうぶん"), Word("十二分", "じゅうにぶん"), Word("三分", "さんぶ")]);
        Assert.All(results, Assert.Null);

        Assert.Equal("ひとり", WhitelistedCounterPitchRules.DeriveReading("一人"));
        Assert.Equal("ふたり", WhitelistedCounterPitchRules.DeriveReading("二人"));
        Assert.Equal("さんぼん", WhitelistedCounterPitchRules.DeriveReading("三本"));
        Assert.Equal("ろっぽん", WhitelistedCounterPitchRules.DeriveReading("六本"));
        Assert.Equal("じゅっぷん", WhitelistedCounterPitchRules.DeriveReading("十分"));
        Assert.Equal("なんぷん", WhitelistedCounterPitchRules.DeriveReading("何分"));
        Assert.Equal("ついたち", WhitelistedCounterPitchRules.DeriveReading("一日"));
        Assert.Equal("はつか", WhitelistedCounterPitchRules.DeriveReading("二十日"));
        Assert.Equal("にじゅうよっか", WhitelistedCounterPitchRules.DeriveReading("24日"));
        Assert.Equal("はたち", WhitelistedCounterPitchRules.DeriveReading("二十歳"));
        Assert.Equal("さんがい", WhitelistedCounterPitchRules.DeriveReading("三階"));
        Assert.Equal("なんがい", WhitelistedCounterPitchRules.DeriveReading("何階"));
        Assert.Equal("ひゃくえん", WhitelistedCounterPitchRules.DeriveReading("100円"));
        Assert.Equal("せんえん", WhitelistedCounterPitchRules.DeriveReading("1000円"));
        Assert.Equal("さんびゃっぽん", WhitelistedCounterPitchRules.DeriveReading("300本"));
        Assert.Equal("ひゃっかい", WhitelistedCounterPitchRules.DeriveReading("100回"));
        Assert.Equal("ひゃくさつ", WhitelistedCounterPitchRules.DeriveReading("100冊"));
        Assert.Equal("ひゃくさい", WhitelistedCounterPitchRules.DeriveReading("100歳"));
        Assert.Equal("せんぼん", WhitelistedCounterPitchRules.DeriveReading("1000本"));
        Assert.Equal("よじ", WhitelistedCounterPitchRules.DeriveReading("4時"));
        Assert.Equal("さんばい", WhitelistedCounterPitchRules.DeriveReading("3杯"));
        Assert.Equal("いっけん", WhitelistedCounterPitchRules.DeriveReading("1件"));
        Assert.Equal("なんしゅうかん", WhitelistedCounterPitchRules.DeriveReading("何週間"));
        Assert.Equal("なんばい", WhitelistedCounterPitchRules.DeriveReading("何杯"));
        Assert.Null(WhitelistedCounterPitchRules.DeriveReading("三軒"));
    }

    private static GroupedWord FunctionWord(string surface, string reading, string pos1)
        => new(new Token(surface, surface, surface, reading, reading, reading,
            new(pos1, "", "", ""), "*", "*", "*", 0), new ScreenRect(0, 0, 10, 10));

    private static GroupedWord Word(string surface, string reading, string? lemma = null)
        => new(new Token(surface, lemma ?? surface, lemma ?? surface, reading, reading, reading,
            new("名詞", "", "", ""), "", "", "", 0), new ScreenRect(0, 0, 10, 10));

    private sealed class AccentDictionary : IPitchAccentDictionary
    {
        public Dictionary<(string Surface, string Reading), IReadOnlyList<int>> Entries { get; } = new();
        public IReadOnlyCollection<(string Surface, string Reading)> LastRequest { get; private set; } = [];
        public int CallCount { get; private set; }

        public IReadOnlyDictionary<(string Surface, string Reading), IReadOnlyList<int>> FindByKeys(
            IReadOnlyCollection<(string Surface, string Reading)> keys)
        {
            CallCount++;
            LastRequest = keys;
            return Entries.Where(pair => keys.Contains(pair.Key)).ToDictionary();
        }
    }
}
