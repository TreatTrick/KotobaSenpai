using KotobaSenpai.Core.Japanese;
using KotobaSenpai.Core.Tokenization;

namespace KotobaSenpai.Core.WordGrouping;

internal static partial class AccentualPhrasePitchResolver
{
    private static bool TryResolveHost(
        GroupedWord word,
        out string hostReading,
        out IReadOnlyList<string> hostMorae,
        out int hostAccent,
        out string hostCategory)
    {
        hostReading = string.Empty;
        hostMorae = [];
        hostAccent = 0;
        hostCategory = string.Empty;

        if (word.SourceTokens.Count == 0
            || word.SourceTokens.All(token => token.PartsOfSpeech.Pos1 is "助詞" or "助動詞" or "接頭辞" or "接尾辞" or "補助記号" or "記号"))
        {
            return false;
        }

        if (!TryResolveWordPitch(
                word,
                includeMorphologicalRule: false,
                requireUnoverriddenTokenPitch: true,
                out var candidateReading,
                out var morae,
                out var candidateAccent))
        {
            return false;
        }

        var category = MorphologicalPitchRules.MapHostCategory(word.SourceTokens);
        if (category is null)
            return false;

        hostReading = candidateReading;
        hostMorae = morae;
        hostAccent = candidateAccent;
        hostCategory = category;
        return true;
    }

    private static bool TryResolveAttachedKoNameSuffix(
        GroupedWord previous,
        GroupedWord next,
        int memberSliceCount,
        bool hasAttachedFunctionWord,
        IReadOnlyList<string> baseMorae,
        out int koAccent)
    {
        koAccent = 0;
        if (memberSliceCount != 1
            || hasAttachedFunctionWord
            || !string.Equals(previous.SegmentId, next.SegmentId, StringComparison.Ordinal)
            || previous.SourceTokens.Count != 1
            || next.SourceTokens.Count != 1)
        {
            return false;
        }

        var prevToken = previous.SourceTokens[0];
        var nextToken = next.SourceTokens[0];
        if (prevToken.StartOffset + prevToken.Surface.Length != nextToken.StartOffset)
            return false;

        if (prevToken.PartsOfSpeech.Pos1 != "名詞"
            || prevToken.PartsOfSpeech.Pos2 is not ("普通名詞" or "固有名詞")
            || prevToken.PartsOfSpeech.Pos3 is "副詞可能" or "助数詞可能"
            || prevToken.Surface.Length is < 1 or > 2
            || !JapaneseText.IsAllKanji(prevToken.Surface))
        {
            return false;
        }

        if (nextToken.Surface != "子" || Kana.ToHiragana(next.Reading) != "こ")
            return false;

        // Explicitly allows next.HasOverriddenReading == true only for this exact 子 -> こ case.
        if (nextToken.PartsOfSpeech.Pos1 != "接尾辞"
            && !(nextToken.PartsOfSpeech.Pos1 == "名詞"
                && nextToken.PartsOfSpeech.Pos2 == "普通名詞"
                && nextToken.PartsOfSpeech.Pos3 == "一般"))
        {
            return false;
        }

        var n1 = baseMorae.Count;
        if (n1 <= 0)
            return false;

        koAccent = n1 <= 2 ? 1 : (PitchAccent.IsSpecialMora(baseMorae[n1 - 1]) ? n1 - 1 : n1);
        return true;
    }

    private static bool TryResolveAttachedVerbalSpan(
        GroupedWord previous,
        GroupedWord next,
        bool hasAttachedFunctionWord,
        string phraseCategory,
        IReadOnlyList<Token> attachedTokens,
        out string verbalReading,
        out IReadOnlyList<string> verbalMorae,
        out int verbalAccent,
        out string verbalCategory)
    {
        verbalReading = string.Empty;
        verbalMorae = [];
        verbalAccent = 0;
        verbalCategory = string.Empty;

        if (!string.Equals(previous.SegmentId, next.SegmentId, StringComparison.Ordinal)
            || previous.SourceTokens.Count == 0
            || next.SourceTokens.Count == 0
            || next.HasOverriddenReading)
        {
            return false;
        }

        var prevLast = previous.SourceTokens[^1];
        var nextFirst = next.SourceTokens[0];
        if (prevLast.StartOffset + prevLast.Surface.Length != nextFirst.StartOffset)
            return false;

        for (var i = 1; i < next.SourceTokens.Count; i++)
        {
            if (next.SourceTokens[i].PartsOfSpeech.Pos1 is not ("助詞" or "助動詞"))
                return false;
        }

        var isSuruContinuation = !hasAttachedFunctionWord
            && prevLast.PartsOfSpeech.Pos1 == "名詞"
            && prevLast.PartsOfSpeech.Pos3 is "サ変可能" or "サ変形状詞可能"
            && nextFirst.PartsOfSpeech.Pos1 == "動詞"
            && nextFirst.PartsOfSpeech.Pos2 == "非自立可能"
            && nextFirst.ConjugationType == "サ行変格"
            && nextFirst.Lemma == "為る";

        var isIruContinuation = !isSuruContinuation
            && prevLast.PartsOfSpeech.Pos1 == "助詞"
            && prevLast.PartsOfSpeech.Pos2 == "接続助詞"
            && prevLast.Surface is "て" or "で"
            && ResolveEffectiveCategory(phraseCategory, attachedTokens) is "動詞" or "形容詞"
            && nextFirst.PartsOfSpeech.Pos1 == "動詞"
            && nextFirst.PartsOfSpeech.Pos2 == "非自立可能"
            && nextFirst.Lemma == "居る";

        if (!isSuruContinuation && !isIruContinuation)
            return false;

        if (!TryResolveWordPitch(
                next,
                includeMorphologicalRule: true,
                requireUnoverriddenTokenPitch: false,
                out verbalReading,
                out verbalMorae,
                out verbalAccent))
        {
            return false;
        }

        verbalCategory = MorphologicalPitchRules.MapHostCategory(next.SourceTokens) ?? "動詞";
        return true;
    }

    private static string ResolveEffectiveCategory(string baseCategory, IReadOnlyList<Token> attachedTokens)
    {
        var category = baseCategory;
        foreach (var token in attachedTokens)
        {
            if (token.PartsOfSpeech.Pos1 == "助動詞")
            {
                if (token.ConjugationType is "助動詞-ナイ" or "助動詞-タイ")
                    category = "形容詞";
                else if (token.ConjugationType is "助動詞-レル" or "助動詞-マス")
                    category = "動詞";
            }
        }
        return category;
    }

    private static bool TryResolveWordPitch(
        GroupedWord word,
        bool includeMorphologicalRule,
        bool requireUnoverriddenTokenPitch,
        out string reading,
        out IReadOnlyList<string> morae,
        out int accent)
    {
        reading = string.Empty;
        morae = [];
        accent = 0;

        string candidateReading;
        int candidateAccent;
        if (word.SpanPitch is { Positions.Count: > 0 } spanPitch)
        {
            candidateReading = Kana.ToHiragana(spanPitch.Reading);
            candidateAccent = spanPitch.Positions[0];
        }
        else if (includeMorphologicalRule && MorphologicalPitchRules.ResolvePosition(word.SourceTokens) is int morphAccent)
        {
            candidateReading = Kana.ToHiragana(word.Reading);
            candidateAccent = morphAccent;
        }
        else if ((!requireUnoverriddenTokenPitch || !word.HasOverriddenReading)
            && word.SourceTokens.Count == 1
            && word.Token.PitchAccentPosition is int tokenAccent)
        {
            candidateReading = Kana.ToHiragana(word.Reading);
            candidateAccent = tokenAccent;
        }
        else if (word.SourceTokens.Count == 1 && word.WordPitch is { Positions.Count: > 0 } wordPitch)
        {
            candidateReading = Kana.ToHiragana(wordPitch.Reading);
            candidateAccent = wordPitch.Positions[0];
        }
        else
        {
            return false;
        }

        if (!JapaneseText.IsHiraganaReading(candidateReading))
            return false;

        var candidateMorae = PitchAccent.SplitMorae(candidateReading);
        if (candidateMorae.Count == 0 || candidateAccent < 0 || candidateAccent > candidateMorae.Count)
            return false;

        reading = candidateReading;
        morae = candidateMorae;
        accent = candidateAccent;
        return true;
    }

    private static bool TryFoldPendingAttachedTokens(
        List<string> baseMorae,
        ref int phraseBaseAccent,
        List<Token> attachedTokens,
        int? bestAccent)
    {
        if (attachedTokens.Count == 0)
            return true;

        var pending = new List<string>();
        foreach (var token in attachedTokens)
        {
            var reading = Kana.ToHiragana(token.Reading);
            if (!JapaneseText.IsHiraganaReading(reading))
                return false;
            var morae = PitchAccent.SplitMorae(reading);
            if (morae.Count == 0)
                return false;
            pending.AddRange(morae);
        }

        baseMorae.AddRange(pending);
        if (bestAccent is int resolved)
            phraseBaseAccent = resolved;
        attachedTokens.Clear();
        return true;
    }
}
