using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using KotobaSenpai.Core.Japanese;
using KotobaSenpai.Core.Tokenization;

namespace KotobaSenpai.Platform.Windows.Japanese;

/// <summary>Encoded per-mora tensor buffer and token/gap alignment metadata matching <c>feature_schema.py</c>.</summary>
internal sealed record EncodedMoraSequence(
    long[] FeatureIds,
    int SequenceLength,
    int[] MoraTokenIndices,
    bool[] PrevGaps);

/// <summary>
/// Exact C# port of <c>tools/PitchAccentModelTrainer/pitch_trainer/feature_schema.py</c> and <c>vocab.py</c>
/// for the frozen 19-feature UniDic 3.1.0 mora representation (<c>schema_version = 1</c>).
/// </summary>
internal sealed class OnnxPitchFeatureEncoder
{
    internal const int SchemaVersion = 1;
    internal const int FeatureCount = 19;

    internal static readonly string[] FeatureNames =
    [
        "mora",
        "pos1",
        "pos2",
        "pos3",
        "c_type",
        "c_form",
        "a_type_primary",
        "a_type_raw",
        "a_con_type",
        "a_mod_type",
        "mora_pos_in_token",
        "mora_index_from_start",
        "mora_index_from_end",
        "token_mora_len",
        "is_a_type_nucleus",
        "is_special_mora",
        "is_devoiced",
        "script_type",
        "prev_gap",
    ];

    private readonly Dictionary<string, int>[] _vocabs;
    private readonly long _unkId;

    private OnnxPitchFeatureEncoder(Dictionary<string, int>[] vocabs, long unkId)
    {
        _vocabs = vocabs;
        _unkId = unkId;
    }

    internal static OnnxPitchFeatureEncoder LoadFromFile(string vocabPath)
    {
        using var stream = File.OpenRead(vocabPath);
        using var doc = JsonDocument.Parse(stream);
        var root = doc.RootElement;

        if (!root.TryGetProperty("schema_version", out var versionElement)
            || versionElement.GetInt32() != SchemaVersion)
        {
            throw new InvalidDataException($"Unsupported vocab schema_version in '{vocabPath}'; expected {SchemaVersion}.");
        }

        if (!root.TryGetProperty("feature_names", out var namesElement)
            || namesElement.ValueKind != JsonValueKind.Array
            || namesElement.GetArrayLength() != FeatureCount)
        {
            throw new InvalidDataException($"Vocab '{vocabPath}' must declare exactly {FeatureCount} feature_names.");
        }

        for (var i = 0; i < FeatureCount; i++)
        {
            var actualName = namesElement[i].GetString();
            if (!string.Equals(actualName, FeatureNames[i], StringComparison.Ordinal))
            {
                throw new InvalidDataException(
                    $"Feature order mismatch in '{vocabPath}' at index {i}: expected '{FeatureNames[i]}', got '{actualName}'.");
            }
        }

        var unkId = root.TryGetProperty("unk_id", out var unkElement) ? unkElement.GetInt64() : 1L;
        if (unkId < 0)
            throw new InvalidDataException($"Invalid unk_id {unkId} in '{vocabPath}'.");

        if (!root.TryGetProperty("vocabs", out var vocabsElement) || vocabsElement.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException($"Missing 'vocabs' object in '{vocabPath}'.");

        var vocabs = new Dictionary<string, int>[FeatureCount];
        for (var i = 0; i < FeatureCount; i++)
        {
            var featureName = FeatureNames[i];
            if (!vocabsElement.TryGetProperty(featureName, out var tableElement)
                || tableElement.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException($"Missing vocabulary table for feature '{featureName}' in '{vocabPath}'.");
            }

            var table = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var entry in tableElement.EnumerateObject())
            {
                var id = entry.Value.GetInt32();
                if (id < 0)
                    throw new InvalidDataException($"Negative vocab ID {id} for '{featureName}'='{entry.Name}' in '{vocabPath}'.");
                table[entry.Name] = id;
            }
            vocabs[i] = table;
        }

        return new OnnxPitchFeatureEncoder(vocabs, unkId);
    }

    internal EncodedMoraSequence Encode(IReadOnlyList<Token> tokens)
    {
        ArgumentNullException.ThrowIfNull(tokens);

        var keptTokens = new List<Token>(tokens.Count);
        var keptReadings = new List<string>(tokens.Count);
        var tokenMoraeList = new List<IReadOnlyList<string>>(tokens.Count);
        var tokenPrevGaps = new List<bool>(tokens.Count);
        var flatMorae = new List<string>(tokens.Count * 2);
        var moraTokenIndices = new List<int>(tokens.Count * 2);

        int? previousEndOffset = null;
        var sawSkipped = false;
        for (var tokenIndex = 0; tokenIndex < tokens.Count; tokenIndex++)
        {
            var token = tokens[tokenIndex];
            var reading = ResolveEffectiveReading(token);
            if (reading.Length == 0)
            {
                sawSkipped = true;
                continue;
            }

            var morae = PitchAccent.SplitMorae(reading);
            var hasGap = previousEndOffset is null
                || sawSkipped
                || previousEndOffset.Value != token.StartOffset;

            keptTokens.Add(token);
            keptReadings.Add(reading);
            tokenMoraeList.Add(morae);
            tokenPrevGaps.Add(hasGap);
            flatMorae.AddRange(morae);
            for (var m = 0; m < morae.Count; m++)
                moraTokenIndices.Add(tokenIndex);

            previousEndOffset = token.StartOffset + token.Surface.Length;
            sawSkipped = false;
        }

        var seqLen = flatMorae.Count;
        if (seqLen == 0)
            return new EncodedMoraSequence([], 0, [], []);

        var featureIds = new long[seqLen * FeatureCount];
        var prevGaps = new bool[seqLen];
        var globalIndex = 0;

        for (var k = 0; k < keptTokens.Count; k++)
        {
            var token = keptTokens[k];
            var reading = keptReadings[k];
            var morae = tokenMoraeList[k];
            var hasGap = tokenPrevGaps[k];

            var pos1 = NormalizeUniDicField(token.PartsOfSpeech.Pos1);
            var pos2 = NormalizeUniDicField(token.PartsOfSpeech.Pos2);
            var pos3 = NormalizeUniDicField(token.PartsOfSpeech.Pos3);
            var cType = NormalizeUniDicField(token.ConjugationType);
            var cForm = NormalizeUniDicField(token.ConjugationForm);
            var aTypeRaw = NormalizeUniDicField(token.AType);
            var primaryPos = PitchAccent.ParsePosition(token.AType, reading);
            var aTypePrimary = primaryPos is null ? "*" : primaryPos.Value.ToString(CultureInfo.InvariantCulture);
            var aConType = NormalizeUniDicField(token.AConType);
            var aModType = NormalizeUniDicField(token.AModType);
            var tokenLen = morae.Count;
            var tokenLenFeat = ClampTokenLength(tokenLen);
            var script = ClassifyScript(token.Surface);

            var pos1Id = Lookup(1, pos1);
            var pos2Id = Lookup(2, pos2);
            var pos3Id = Lookup(3, pos3);
            var cTypeId = Lookup(4, cType);
            var cFormId = Lookup(5, cForm);
            var aTypePrimaryId = Lookup(6, aTypePrimary);
            var aTypeRawId = Lookup(7, aTypeRaw);
            var aConTypeId = Lookup(8, aConType);
            var aModTypeId = Lookup(9, aModType);
            var tokenLenId = Lookup(13, tokenLenFeat);
            var scriptId = Lookup(17, script);

            for (var localIndex = 0; localIndex < tokenLen; localIndex++)
            {
                var mora = morae[localIndex];
                var isNucleus = primaryPos is null
                    ? "*"
                    : primaryPos.Value == 0
                        ? "H"
                        : primaryPos.Value == localIndex + 1
                            ? "1"
                            : "0";

                var gapFlag = localIndex == 0 && hasGap;
                prevGaps[globalIndex] = gapFlag;

                var rowOffset = globalIndex * FeatureCount;
                featureIds[rowOffset + 0] = Lookup(0, mora);
                featureIds[rowOffset + 1] = pos1Id;
                featureIds[rowOffset + 2] = pos2Id;
                featureIds[rowOffset + 3] = pos3Id;
                featureIds[rowOffset + 4] = cTypeId;
                featureIds[rowOffset + 5] = cFormId;
                featureIds[rowOffset + 6] = aTypePrimaryId;
                featureIds[rowOffset + 7] = aTypeRawId;
                featureIds[rowOffset + 8] = aConTypeId;
                featureIds[rowOffset + 9] = aModTypeId;
                featureIds[rowOffset + 10] = Lookup(10, MoraPosition(localIndex, tokenLen));
                featureIds[rowOffset + 11] = Lookup(11, ClampIndex(localIndex));
                featureIds[rowOffset + 12] = Lookup(12, ClampIndex(tokenLen - 1 - localIndex));
                featureIds[rowOffset + 13] = tokenLenId;
                featureIds[rowOffset + 14] = Lookup(14, isNucleus);
                featureIds[rowOffset + 15] = Lookup(15, PitchAccent.IsSpecialMora(mora) ? "1" : "0");
                featureIds[rowOffset + 16] = Lookup(16, PitchAccent.IsDevoicedVowel(flatMorae, globalIndex) ? "1" : "0");
                featureIds[rowOffset + 17] = scriptId;
                featureIds[rowOffset + 18] = Lookup(18, gapFlag ? "1" : "0");

                globalIndex++;
            }
        }

        return new EncodedMoraSequence(featureIds, seqLen, moraTokenIndices.ToArray(), prevGaps);
    }

    internal static string ResolveEffectiveReading(Token token)
    {
        if (token.PartsOfSpeech.Pos1 is "空白" or "補助記号" or "記号")
            return string.Empty;

        var reading = Kana.ToHiragana(token.Reading);
        if (Kana.IsHiraganaReading(reading) && PitchAccent.SplitMorae(reading).Count > 0)
            return reading;

        if (string.IsNullOrWhiteSpace(token.Reading) || token.Reading.Trim() == "*")
        {
            var surfaceHira = Kana.ToHiragana(token.Surface);
            if (Kana.IsHiraganaReading(surfaceHira) && PitchAccent.SplitMorae(surfaceHira).Count > 0)
                return surfaceHira;
        }
        return string.Empty;
    }

    internal static string ClassifyScript(string surface)
    {
        if (string.IsNullOrEmpty(surface))
            return "OTHER";

        var hasKanji = false;
        var hasHiragana = false;
        var hasKatakana = false;
        var hasDigit = false;
        var hasOther = false;
        var allHiraganaOrProlonged = true;

        foreach (var rune in surface.EnumerateRunes())
        {
            var code = rune.Value;
            if (IsKanjiCodepoint(code) || code == '々')
            {
                hasKanji = true;
                allHiraganaOrProlonged = false;
            }
            else if (code is >= 0x3041 and <= 0x3096 or 'ゝ' or 'ゞ')
            {
                hasHiragana = true;
            }
            else if (code is >= 0x30A1 and <= 0x30FA or 'ー' or 'ヽ' or 'ヾ')
            {
                // Prolonged sound mark ー counts as katakana-like unless every other char is hiragana.
                hasKatakana = true;
                if (code != 'ー')
                    allHiraganaOrProlonged = false;
            }
            else if (Rune.IsDigit(rune))
            {
                hasDigit = true;
                allHiraganaOrProlonged = false;
            }
            else
            {
                hasOther = true;
                allHiraganaOrProlonged = false;
            }
        }

        var kindCount = (hasKanji ? 1 : 0)
            + (hasHiragana ? 1 : 0)
            + (hasKatakana ? 1 : 0)
            + (hasDigit ? 1 : 0)
            + (hasOther ? 1 : 0);

        if (kindCount == 1)
        {
            if (hasKanji) return "KANJI";
            if (hasHiragana) return "HIRAGANA";
            if (hasKatakana) return "KATAKANA";
            if (hasDigit) return "DIGIT";
            return "OTHER";
        }

        if (kindCount == 2 && hasHiragana && hasKatakana && allHiraganaOrProlonged)
            return "HIRAGANA";

        return "MIXED";
    }

    private long Lookup(int featureIndex, string value)
        => _vocabs[featureIndex].TryGetValue(value, out var id) ? id : _unkId;

    private static string NormalizeUniDicField(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return "*";
        var trimmed = value.Trim();
        return trimmed.Length > 0 && trimmed != "*" ? trimmed : "*";
    }

    private static string ClampIndex(int value)
        => value >= 7 ? "7+" : value.ToString(CultureInfo.InvariantCulture);

    private static string ClampTokenLength(int value)
        => value >= 8 ? "8+" : value.ToString(CultureInfo.InvariantCulture);

    private static string MoraPosition(int index, int length)
    {
        if (length == 1) return "SINGLE";
        if (index == 0) return "FIRST";
        if (index == length - 1) return "LAST";
        return "MIDDLE";
    }

    private static bool IsKanjiCodepoint(int code)
        => code is (>= 0x3400 and <= 0x4DBF)
            or (>= 0x4E00 and <= 0x9FFF)
            or (>= 0xF900 and <= 0xFAFF)
            or (>= 0x20000 and <= 0x2FA1F)
            or (>= 0x30000 and <= 0x323AF);
}
