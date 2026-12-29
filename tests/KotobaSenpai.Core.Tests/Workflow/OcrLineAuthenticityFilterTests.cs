using KotobaSenpai.Core.Dictionary;
using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.Logging;
using KotobaSenpai.Core.Ocr;
using KotobaSenpai.Core.Tokenization;
using KotobaSenpai.Core.Workflow;

namespace KotobaSenpai.Core.Tests.Workflow;

public sealed class OcrLineAuthenticityFilterTests
{
    [Fact]
    public void High_confidence_line_with_oov_proper_noun_bypasses_linguistic_rejection()
    {
        var tokenizer = new MapTokenizer(new Dictionary<string, IReadOnlyList<Token>>
        {
            ["蒼崎青子"] = [UnknownToken("蒼崎青子", 0)],
        });
        var filter = new OcrLineAuthenticityFilter(tokenizer, new EmptyLookup());
        var line = Line("蒼崎青子", confidence: 0.85f, y: 400, height: 24);

        var result = filter.Filter([line]);

        Assert.Single(result);
        Assert.Equal("蒼崎青子", result[0].Text);
    }

    [Fact]
    public void Medium_low_confidence_background_hallucination_with_spatial_isolation_is_rejected()
    {
        var tokenizer = new MapTokenizer(new Dictionary<string, IReadOnlyList<Token>>
        {
            ["今日はいい天気ですね。"] =
            [
                KnownToken("今日", "今日", "名詞", 0),
                KnownToken("は", "は", "助詞", 2),
                KnownToken("いい", "よい", "形容詞", 3),
                KnownToken("天気", "天気", "名詞", 5),
                KnownToken("です", "です", "助動詞", 7),
                KnownToken("ね", "ね", "助詞", 9),
                KnownToken("。", "。", "補助記号", 10),
            ],
            ["䶮爩"] =
            [
                UnknownToken("䶮爩", 0),
            ],
        });
        var dict = new MapLookup(new Dictionary<string, IReadOnlyList<DictionaryEntry>>
        {
            ["今日"] = [new DictionaryEntry("今日", "きょう", [])],
            ["天気"] = [new DictionaryEntry("天気", "てんき", [])],
        });
        var logger = new RecordingLogger();
        var filter = new OcrLineAuthenticityFilter(tokenizer, dict, logger);

        var anchor = Line("今日はいい天気ですね。", confidence: 0.90f, y: 500, height: 28);
        // Far above anchor (y = 20), tiny height (10px), low confidence (0.58), OOV, zero dict hits, extension kanji.
        var hallucination = Line("䶮爩", confidence: 0.58f, y: 20, height: 10);

        var result = filter.Filter([anchor, hallucination]);

        var kept = Assert.Single(result);
        Assert.Equal("今日はいい天気ですね。", kept.Text);
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Trace && e.Message.Contains("Authenticity filter rejected line", StringComparison.Ordinal));
        Assert.DoesNotContain(logger.Entries, e => e.Level >= LogLevel.Information && e.Message.Contains("䶮爩", StringComparison.Ordinal));
    }

    [Fact]
    public void Medium_confidence_authentic_japanese_line_is_retained()
    {
        var tokenizer = new MapTokenizer(new Dictionary<string, IReadOnlyList<Token>>
        {
            ["日本語の勉強"] =
            [
                KnownToken("日本語", "日本語", "名詞", 0),
                KnownToken("の", "の", "助詞", 3),
                KnownToken("勉強", "勉強", "名詞", 4),
            ],
            ["明日は学校へ行く"] =
            [
                KnownToken("明日", "明日", "名詞", 0),
                KnownToken("は", "は", "助詞", 2),
                KnownToken("学校", "学校", "名詞", 3),
                KnownToken("へ", "へ", "助詞", 5),
                KnownToken("行く", "行く", "動詞", 6),
            ],
        });
        var dict = new MapLookup(new Dictionary<string, IReadOnlyList<DictionaryEntry>>
        {
            ["明日"] = [new DictionaryEntry("明日", "あした", [])],
            ["学校"] = [new DictionaryEntry("学校", "がっこう", [])],
            ["行く"] = [new DictionaryEntry("行く", "いく", [])],
        });
        var filter = new OcrLineAuthenticityFilter(tokenizer, dict);

        var anchor = Line("日本語の勉強", confidence: 0.92f, y: 400, height: 24);
        var candidate = Line("明日は学校へ行く", confidence: 0.62f, y: 432, height: 24);

        var result = filter.Filter([anchor, candidate]);

        Assert.Equal(["日本語の勉強", "明日は学校へ行く"], result.Select(l => l.Text));
    }

    [Fact]
    public void Standalone_medium_confidence_line_without_anchors_receives_zero_spatial_penalty()
    {
        var tokenizer = new MapTokenizer(new Dictionary<string, IReadOnlyList<Token>>
        {
            ["風が吹く"] =
            [
                KnownToken("風", "風", "名詞", 0),
                KnownToken("が", "が", "助詞", 1),
                KnownToken("吹く", "吹く", "動詞", 2),
            ],
        });
        var dict = new MapLookup(new Dictionary<string, IReadOnlyList<DictionaryEntry>>
        {
            ["風"] = [new DictionaryEntry("風", "かぜ", [])],
            ["吹く"] = [new DictionaryEntry("吹く", "ふく", [])],
        });
        var filter = new OcrLineAuthenticityFilter(tokenizer, dict);
        var standalone = Line("風が吹く", confidence: 0.60f, y: 15, height: 12);

        var result = filter.Filter([standalone]);

        var kept = Assert.Single(result);
        Assert.Equal("風が吹く", kept.Text);
    }

    private static OcrLine Line(string text, float confidence, int y, int height)
        => new(text.Select((c, i) => new OcrWord(
            c.ToString(),
            new ScreenRect(10 + i * height, y, height, height),
            confidence)).ToArray());

    private static Token KnownToken(string surface, string lemma, string pos1, int offset)
        => new(surface, lemma, lemma, "", "", "", new PartsOfSpeech(pos1, "", "", ""), "", "", "", offset, isUnknown: false);

    private static Token UnknownToken(string surface, int offset)
        => new(surface, surface, surface, "", "", "", new PartsOfSpeech("名詞", "普通名詞", "一般", "*"), "", "", "", offset, isUnknown: true);

    private sealed class MapTokenizer(IReadOnlyDictionary<string, IReadOnlyList<Token>> map) : ITokenizer
    {
        public IReadOnlyList<Token> Tokenize(string? text)
            => text is not null && map.TryGetValue(text, out var tokens) ? tokens : [];
    }

    private sealed class EmptyLookup : IBatchDictionaryLookup
    {
        public IReadOnlyDictionary<string, IReadOnlyList<DictionaryEntry>> LookupForms(IReadOnlyCollection<string> forms)
            => new Dictionary<string, IReadOnlyList<DictionaryEntry>>();
    }

    private sealed class MapLookup(IReadOnlyDictionary<string, IReadOnlyList<DictionaryEntry>> map) : IBatchDictionaryLookup
    {
        public IReadOnlyDictionary<string, IReadOnlyList<DictionaryEntry>> LookupForms(IReadOnlyCollection<string> forms)
        {
            var result = new Dictionary<string, IReadOnlyList<DictionaryEntry>>(StringComparer.Ordinal);
            foreach (var form in forms)
            {
                if (map.TryGetValue(form, out var entries))
                    result[form] = entries;
            }
            return result;
        }
    }

    private sealed class RecordingLogger : ILogger
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];
        public void Log(LogLevel level, Exception? exception, string message, params object[] args)
            => Entries.Add((level, string.Format(System.Globalization.CultureInfo.InvariantCulture, message, args)));
    }
}
