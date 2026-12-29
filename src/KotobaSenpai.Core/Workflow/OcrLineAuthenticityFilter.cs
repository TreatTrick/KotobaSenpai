using System.Text;
using KotobaSenpai.Core.Dictionary;
using KotobaSenpai.Core.Logging;
using KotobaSenpai.Core.Ocr;
using KotobaSenpai.Core.Tokenization;

namespace KotobaSenpai.Core.Workflow;

/// <summary>
/// Filters medium/low-confidence OCR lines using local UniDic OOV ratio, batch JMdict lexical coverage,
/// Japanese script distribution, and spatial isolation against high-confidence anchor lines.
/// </summary>
public sealed class OcrLineAuthenticityFilter(
    ITokenizer tokenizer,
    IBatchDictionaryLookup dictionary,
    ILogger? logger = null) : IOcrLineAuthenticityFilter
{
    internal const float HighConfidenceBypassThreshold = 0.78f;
    internal const float AdmissionThreshold = 0.45f;
    internal const float MinAnchorHeightRatio = 0.45f;
    internal const float MaxAnchorHeightRatio = 2.2f;
    internal const float MaxAnchorVerticalGapMultiplier = 3.0f;

    private static readonly HashSet<char> CommonGrammarHiragana =
    [
        'は', 'が', 'を', 'に', 'で', 'と', 'の', 'て', 'た', 'も', 'へ', 'か', 'ね', 'よ',
    ];

    private readonly ITokenizer _tokenizer = tokenizer ?? throw new ArgumentNullException(nameof(tokenizer));
    private readonly IBatchDictionaryLookup _dictionary = dictionary ?? throw new ArgumentNullException(nameof(dictionary));

    public IReadOnlyList<OcrLine> Filter(IReadOnlyList<OcrLine> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        if (lines.Count == 0)
            return lines;

        var anchors = new List<AnchorGeometry>(lines.Count);
        var hasCandidates = false;
        foreach (var line in lines)
        {
            if (line.MeanConfidence >= HighConfidenceBypassThreshold)
                anchors.Add(ComputeLineGeometry(line));
            else
                hasCandidates = true;
        }

        if (!hasCandidates)
            return lines;

        var hasAnchors = anchors.Count > 0;
        var anchorMedianHeight = hasAnchors ? ComputeMedian(anchors.Select(a => a.MedianHeight).ToArray()) : 0f;
        var allGeometries = lines.Select(ComputeLineGeometry).ToArray();

        var tokenizedByLine = new Dictionary<int, IReadOnlyList<Token>>();
        var lookupForms = new HashSet<string>(StringComparer.Ordinal);

        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            if (line.MeanConfidence >= HighConfidenceBypassThreshold)
                continue;

            var tokens = _tokenizer.Tokenize(line.Text);
            tokenizedByLine[i] = tokens;
            foreach (var token in tokens)
            {
                if (IsSymbolOrWhitespace(token))
                    continue;
                if (!string.IsNullOrWhiteSpace(token.Surface))
                    lookupForms.Add(token.Surface);
                if (!string.IsNullOrWhiteSpace(token.Lemma))
                    lookupForms.Add(token.Lemma);
                if (!string.IsNullOrWhiteSpace(token.OrthBase))
                    lookupForms.Add(token.OrthBase);
            }
        }

        var dictEntries = lookupForms.Count > 0
            ? _dictionary.LookupForms(lookupForms)
            : new Dictionary<string, IReadOnlyList<DictionaryEntry>>();

        var accepted = new List<OcrLine>(lines.Count);
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            if (line.MeanConfidence >= HighConfidenceBypassThreshold)
            {
                accepted.Add(line);
                continue;
            }

            var tokens = tokenizedByLine[i];
            var (score, oovCount, tokenCount, dictHits) = ScoreCandidate(
                line,
                tokens,
                dictEntries,
                allGeometries,
                i,
                anchors,
                anchorMedianHeight,
                hasAnchors);

            if (score >= AdmissionThreshold)
            {
                accepted.Add(line);
            }
            else
            {
                logger?.Log(
                    LogLevel.Trace,
                    null,
                    "[OCR] Authenticity filter rejected line '{0}' (meanConf={1:F2}, oov={2}/{3}, dictHits={4}, score={5:F2}).",
                    Truncate(line.Text), line.MeanConfidence, oovCount, tokenCount, dictHits, score);
            }
        }

        return accepted;
    }

    private static (float Score, int OovCount, int TokenCount, int DictHits) ScoreCandidate(
        OcrLine line,
        IReadOnlyList<Token> tokens,
        IReadOnlyDictionary<string, IReadOnlyList<DictionaryEntry>> dictEntries,
        AnchorGeometry[] allGeometries,
        int lineIndex,
        List<AnchorGeometry> anchors,
        float anchorMedianHeight,
        bool hasAnchors)
    {
        var contentTokens = tokens.Where(t => !IsSymbolOrWhitespace(t)).ToArray();
        if (contentTokens.Length == 0)
            return (0f, 0, 0, 0);

        var totalChars = 0;
        var knownUniDicChars = 0;
        var dictHitChars = 0;
        var oovCount = 0;
        var dictHits = 0;

        foreach (var token in contentTokens)
        {
            var len = token.Surface.Length;
            totalChars += len;
            if (!token.IsUnknown)
                knownUniDicChars += len;
            else
                oovCount++;

            if (HasDictionaryMatch(token, dictEntries))
            {
                dictHitChars += len;
                dictHits++;
            }
        }

        if (totalChars == 0)
            return (0f, oovCount, contentTokens.Length, dictHits);

        var knownUniDicRatio = (float)knownUniDicChars / totalChars;
        var dictHitRatio = (float)dictHitChars / totalChars;

        var confidenceBase = 0.30f * Math.Clamp(line.MeanConfidence, 0f, 1f);
        var lexicalScore = 0.30f * knownUniDicRatio + 0.20f * dictHitRatio;
        var scriptScore = ComputeScriptScore(line.Text, knownUniDicRatio, dictHitRatio);
        var spatialPenalty = hasAnchors
            ? ComputeSpatialPenalty(allGeometries, lineIndex, anchors, anchorMedianHeight)
            : 0f;

        var finalScore = confidenceBase + lexicalScore + scriptScore - spatialPenalty;
        return (finalScore, oovCount, contentTokens.Length, dictHits);
    }

    private static float ComputeScriptScore(string text, float knownUniDicRatio, float dictHitRatio)
    {
        var hasHiragana = false;
        var hasGrammarHiragana = false;
        var hasKatakana = false;
        var hasStandardKanji = false;
        var hasExtendedOrCompatKanji = false;
        var japaneseCount = 0;
        var nonWhitespaceCount = 0;

        foreach (var rune in text.EnumerateRunes())
        {
            if (Rune.IsWhiteSpace(rune))
                continue;
            nonWhitespaceCount++;

            var v = rune.Value;
            if (v is (>= 0x3041 and <= 0x3096) or (>= 0x309D and <= 0x309F))
            {
                hasHiragana = true;
                japaneseCount++;
                if (v <= 0xFFFF && CommonGrammarHiragana.Contains((char)v))
                    hasGrammarHiragana = true;
            }
            else if (v is (>= 0x30A1 and <= 0x30FA) or (>= 0x30FD and <= 0x30FF)
                or (>= 0x31F0 and <= 0x31FF) or (>= 0xFF66 and <= 0xFF9D))
            {
                hasKatakana = true;
                japaneseCount++;
            }
            else if (v is >= 0x4E00 and <= 0x9FFF)
            {
                hasStandardKanji = true;
                japaneseCount++;
            }
            else if (v is (>= 0x3400 and <= 0x4DBF) or (>= 0xF900 and <= 0xFAFF) or >= 0x20000)
            {
                hasExtendedOrCompatKanji = true;
                japaneseCount++;
            }
        }

        if (hasHiragana)
            return hasGrammarHiragana ? 0.25f : 0.20f;

        if (dictHitRatio >= 0.5f)
            return 0.15f;

        if (nonWhitespaceCount == 0 || japaneseCount * 2 < nonWhitespaceCount)
            return -0.25f;

        if (hasExtendedOrCompatKanji && !hasStandardKanji && dictHitRatio == 0f)
            return -0.25f;

        if ((hasKatakana || hasStandardKanji || hasExtendedOrCompatKanji)
            && dictHitRatio == 0f
            && knownUniDicRatio < 0.5f)
            return -0.20f;

        return 0f;
    }

    private static float ComputeSpatialPenalty(
        AnchorGeometry[] allGeometries,
        int lineIndex,
        List<AnchorGeometry> anchors,
        float anchorMedianHeight)
    {
        if (anchorMedianHeight <= 0f)
            return 0f;

        var candidate = allGeometries[lineIndex];
        var penalty = 0f;

        if (candidate.MedianHeight < anchorMedianHeight * MinAnchorHeightRatio
            || candidate.MedianHeight > anchorMedianHeight * MaxAnchorHeightRatio)
            penalty += 0.20f;

        var minAnchorDistance = anchors.Min(a => MathF.Abs(candidate.CenterY - a.CenterY));
        if (minAnchorDistance > anchorMedianHeight * MaxAnchorVerticalGapMultiplier)
        {
            var hasNearbySibling = false;
            for (var i = 0; i < allGeometries.Length; i++)
            {
                if (i == lineIndex)
                    continue;
                if (MathF.Abs(candidate.CenterY - allGeometries[i].CenterY) <= anchorMedianHeight * 2.0f)
                {
                    hasNearbySibling = true;
                    break;
                }
            }

            if (!hasNearbySibling)
                penalty += 0.15f;
        }

        return penalty;
    }

    private static bool HasDictionaryMatch(
        Token token,
        IReadOnlyDictionary<string, IReadOnlyList<DictionaryEntry>> dictEntries)
        => HasNonEmptyEntries(token.Surface, dictEntries)
            || HasNonEmptyEntries(token.Lemma, dictEntries)
            || HasNonEmptyEntries(token.OrthBase, dictEntries);

    private static bool HasNonEmptyEntries(
        string? form,
        IReadOnlyDictionary<string, IReadOnlyList<DictionaryEntry>> dictEntries)
        => !string.IsNullOrWhiteSpace(form)
            && dictEntries.TryGetValue(form, out var entries)
            && entries.Count > 0;

    private static bool IsSymbolOrWhitespace(Token token)
    {
        if (token.PartsOfSpeech.Pos1 is "補助記号" or "記号" or "空白")
            return true;

        return token.Surface.All(ch => char.IsWhiteSpace(ch) || char.IsPunctuation(ch) || char.IsSymbol(ch));
    }

    private static AnchorGeometry ComputeLineGeometry(OcrLine line)
    {
        if (line.Words.Count == 0)
            return new AnchorGeometry(0f, 0f);

        var heights = new float[line.Words.Count];
        var centers = new float[line.Words.Count];
        for (var i = 0; i < line.Words.Count; i++)
        {
            var bounds = line.Words[i].FrameBounds;
            heights[i] = bounds.Height;
            centers[i] = bounds.Y + bounds.Height / 2f;
        }

        return new AnchorGeometry(ComputeMedian(heights), ComputeMedian(centers));
    }

    private static float ComputeMedian(float[] values)
    {
        if (values.Length == 0)
            return 0f;
        Array.Sort(values);
        var mid = values.Length / 2;
        return values.Length % 2 == 1 ? values[mid] : (values[mid - 1] + values[mid]) / 2f;
    }

    private static string Truncate(string text)
        => text.Length <= 80 ? text : text[..80] + "…";

    private readonly record struct AnchorGeometry(float MedianHeight, float CenterY);
}
