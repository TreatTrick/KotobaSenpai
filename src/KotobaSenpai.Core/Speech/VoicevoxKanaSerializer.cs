using System.Text;

namespace KotobaSenpai.Core.Speech;

/// <summary>
/// Serializes engine-agnostic <see cref="SpeechUtterance"/> instances into VOICEVOX AquesTalk-like kana notation
/// validated against the exact <c>MORA_KANA_TO_MORA_PHONEMES</c> table in <c>voicevox_core 0.17.2</c>.
/// </summary>
public static class VoicevoxKanaSerializer
{
    private const char UnvoiceSymbol = '_';
    private const char AccentSymbol = '\'';
    private const char NoPauseDelimiter = '/';
    private const char PauseDelimiter = '、';
    private const char WideInterrogationMark = '？';

    // Exact mora katakana keys accepted by voicevox_core 0.17.2 kana_parser.rs -> MORA_KANA_TO_MORA_PHONEMES.
    private static readonly Dictionary<string, char> MoraToVowelKana = new(StringComparer.Ordinal)
    {
        ["ヴォ"] = 'オ', ["ヴェ"] = 'エ', ["ヴィ"] = 'イ', ["ヴァ"] = 'ア', ["ヴ"] = 'ウ',
        ["ン"] = '\0', ["ッ"] = '\0',
        ["ワ"] = 'ア',
        ["ラ"] = 'ア', ["リ"] = 'イ', ["ル"] = 'ウ', ["レ"] = 'エ', ["ロ"] = 'オ',
        ["リャ"] = 'ア', ["リェ"] = 'エ', ["リュ"] = 'ウ', ["リョ"] = 'オ',
        ["ヤ"] = 'ア', ["ユ"] = 'ウ', ["ヨ"] = 'オ', ["イェ"] = 'エ',
        ["マ"] = 'ア', ["ミ"] = 'イ', ["ム"] = 'ウ', ["メ"] = 'エ', ["モ"] = 'オ',
        ["ミャ"] = 'ア', ["ミェ"] = 'エ', ["ミュ"] = 'ウ', ["ミョ"] = 'オ',
        ["パ"] = 'ア', ["ピ"] = 'イ', ["プ"] = 'ウ', ["ペ"] = 'エ', ["ポ"] = 'オ',
        ["ピャ"] = 'ア', ["ピェ"] = 'エ', ["ピュ"] = 'ウ', ["ピョ"] = 'オ',
        ["バ"] = 'ア', ["ビ"] = 'イ', ["ブ"] = 'ウ', ["ベ"] = 'エ', ["ボ"] = 'オ',
        ["ビャ"] = 'ア', ["ビェ"] = 'エ', ["ビュ"] = 'ウ', ["ビョ"] = 'オ',
        ["ハ"] = 'ア', ["ヒ"] = 'イ', ["フ"] = 'ウ', ["ヘ"] = 'エ', ["ホ"] = 'オ',
        ["ヒャ"] = 'ア', ["ヒェ"] = 'エ', ["ヒュ"] = 'ウ', ["ヒョ"] = 'オ',
        ["ファ"] = 'ア', ["フィ"] = 'イ', ["フェ"] = 'エ', ["フォ"] = 'オ',
        ["ナ"] = 'ア', ["ニ"] = 'イ', ["ヌ"] = 'ウ', ["ネ"] = 'エ', ["ノ"] = 'オ',
        ["ニャ"] = 'ア', ["ニェ"] = 'エ', ["ニュ"] = 'ウ', ["ニョ"] = 'オ',
        ["ダ"] = 'ア', ["デ"] = 'エ', ["ド"] = 'オ', ["ドゥ"] = 'ウ', ["ディ"] = 'イ',
        ["デャ"] = 'ア', ["デュ"] = 'ウ', ["デョ"] = 'オ',
        ["タ"] = 'ア', ["テ"] = 'エ', ["ト"] = 'オ', ["トゥ"] = 'ウ', ["ティ"] = 'イ',
        ["テャ"] = 'ア', ["テュ"] = 'ウ', ["テョ"] = 'オ',
        ["ツ"] = 'ウ', ["ツァ"] = 'ア', ["ツィ"] = 'イ', ["ツェ"] = 'エ', ["ツォ"] = 'オ',
        ["チ"] = 'イ', ["チャ"] = 'ア', ["チェ"] = 'エ', ["チュ"] = 'ウ', ["チョ"] = 'オ',
        ["ザ"] = 'ア', ["ズ"] = 'ウ', ["ゼ"] = 'エ', ["ゾ"] = 'オ', ["ズィ"] = 'イ',
        ["サ"] = 'ア', ["ス"] = 'ウ', ["セ"] = 'エ', ["ソ"] = 'オ', ["スィ"] = 'イ',
        ["ジ"] = 'イ', ["ジャ"] = 'ア', ["ジェ"] = 'エ', ["ジュ"] = 'ウ', ["ジョ"] = 'オ',
        ["シ"] = 'イ', ["シャ"] = 'ア', ["シェ"] = 'エ', ["シュ"] = 'ウ', ["ショ"] = 'オ',
        ["ガ"] = 'ア', ["ギ"] = 'イ', ["グ"] = 'ウ', ["ゲ"] = 'エ', ["ゴ"] = 'オ',
        ["グヮ"] = 'ア', ["ギャ"] = 'ア', ["ギェ"] = 'エ', ["ギュ"] = 'ウ', ["ギョ"] = 'オ',
        ["カ"] = 'ア', ["キ"] = 'イ', ["ク"] = 'ウ', ["ケ"] = 'エ', ["コ"] = 'オ',
        ["クヮ"] = 'ア', ["キャ"] = 'ア', ["キェ"] = 'エ', ["キュ"] = 'ウ', ["キョ"] = 'オ',
        ["ア"] = 'ア', ["イ"] = 'イ', ["ウ"] = 'ウ', ["エ"] = 'エ', ["オ"] = 'オ',
        ["ウィ"] = 'イ', ["ウェ"] = 'エ', ["ウォ"] = 'オ',
    };

    private static readonly Dictionary<string, string> MoraAliases = new(StringComparer.Ordinal)
    {
        ["ヲ"] = "オ",
        ["ヂ"] = "ジ",
        ["ヅ"] = "ズ",
        ["ヰ"] = "イ",
        ["ヱ"] = "エ",
        ["ヮ"] = "ワ",
        ["ヵ"] = "カ",
        ["ヶ"] = "ケ",
        ["ァ"] = "ア",
        ["ィ"] = "イ",
        ["ゥ"] = "ウ",
        ["ェ"] = "エ",
        ["ォ"] = "オ",
        ["ャ"] = "ヤ",
        ["ュ"] = "ユ",
        ["ョ"] = "ヨ",
        ["ヂャ"] = "ジャ",
        ["ヂェ"] = "ジェ",
        ["ヂュ"] = "ジュ",
        ["ヂョ"] = "ジョ",
        ["ヂィ"] = "ジ",
        ["ヅァ"] = "ザ",
        ["ヅィ"] = "ズィ",
        ["ヅェ"] = "ゼ",
        ["ヅォ"] = "ゾ",
        ["フュ"] = "ヒュ",
        ["フャ"] = "ヒャ",
        ["フョ"] = "ヒョ",
        ["スュ"] = "シュ",
        ["ズュ"] = "ジュ",
        ["ツュ"] = "チュ",
    };

    public static string Serialize(SpeechUtterance utterance)
    {
        ArgumentNullException.ThrowIfNull(utterance);
        if (!utterance.HasContent)
            return string.Empty;

        var serializedPhrases = new List<(string Text, bool HasPauseAfter)>(utterance.Phrases.Count);

        foreach (var phrase in utterance.Phrases)
        {
            var normalized = NormalizeMorae(phrase.Morae, out var accentMap);
            if (normalized.Count == 0)
                continue;

            var voicevoxAccent = phrase.AccentPosition <= 0
                ? normalized.Count
                : MapAccentIndex(phrase.AccentPosition, accentMap, normalized.Count);

            var sb = new StringBuilder(normalized.Count * 2 + 4);
            for (var i = 0; i < normalized.Count; i++)
            {
                var mora = normalized[i];
                if (mora.Devoiced && mora.Katakana is not ("ッ" or "ン"))
                    sb.Append(UnvoiceSymbol);
                sb.Append(mora.Katakana);
                if (i + 1 == voicevoxAccent)
                    sb.Append(AccentSymbol);
            }

            if (phrase.IsInterrogative)
                sb.Append(WideInterrogationMark);

            serializedPhrases.Add((sb.ToString(), phrase.HasPauseAfter));
        }

        if (serializedPhrases.Count == 0)
            return string.Empty;

        var output = new StringBuilder();
        for (var i = 0; i < serializedPhrases.Count; i++)
        {
            output.Append(serializedPhrases[i].Text);
            if (i + 1 < serializedPhrases.Count)
                output.Append(serializedPhrases[i].HasPauseAfter ? PauseDelimiter : NoPauseDelimiter);
        }

        return output.ToString();
    }

    private static List<SpeechMora> NormalizeMorae(IReadOnlyList<SpeechMora> source, out int[] originalToNormalizedEnd)
    {
        var result = new List<SpeechMora>(source.Count);
        originalToNormalizedEnd = new int[source.Count];
        var lastVowel = '\0';

        for (var i = 0; i < source.Count; i++)
        {
            var raw = SpeechProsodyBuilder.ToKatakana(source[i].Katakana);
            var devoiced = source[i].Devoiced;

            if (raw == "ー")
            {
                if (lastVowel != '\0')
                    result.Add(new SpeechMora(lastVowel.ToString(), false));
                originalToNormalizedEnd[i] = result.Count;
                continue;
            }

            if (MoraAliases.TryGetValue(raw, out var alias))
                raw = alias;

            if (MoraToVowelKana.TryGetValue(raw, out var vowel))
            {
                result.Add(new SpeechMora(raw, devoiced && raw is not ("ッ" or "ン")));
                if (vowel != '\0')
                    lastVowel = vowel;
                originalToNormalizedEnd[i] = result.Count;
                continue;
            }

            // Decompose unsupported multi-character combinations into valid single-character morae.
            foreach (var ch in raw)
            {
                var single = ch.ToString();
                if (single == "ー")
                {
                    if (lastVowel != '\0')
                        result.Add(new SpeechMora(lastVowel.ToString(), false));
                    continue;
                }

                if (MoraAliases.TryGetValue(single, out var singleAlias))
                    single = singleAlias;

                if (MoraToVowelKana.TryGetValue(single, out var singleVowel))
                {
                    result.Add(new SpeechMora(single, false));
                    if (singleVowel != '\0')
                        lastVowel = singleVowel;
                }
            }

            originalToNormalizedEnd[i] = result.Count;
        }

        return result;
    }

    private static int MapAccentIndex(int originalAccent, int[] originalToNormalizedEnd, int normalizedCount)
    {
        if (normalizedCount <= 0)
            return 0;

        var originalIndex = Math.Clamp(originalAccent - 1, 0, originalToNormalizedEnd.Length - 1);
        var mapped = originalToNormalizedEnd[originalIndex];
        return mapped <= 0 ? Math.Min(1, normalizedCount) : Math.Min(mapped, normalizedCount);
    }
}
