using System.Text;
using KotobaSenpai.Core.Japanese;
using KotobaSenpai.Core.PhraseAnalysis;
using KotobaSenpai.Core.Tokenization;
using KotobaSenpai.Core.WordGrouping;

namespace KotobaSenpai.Core.Speech;

/// <summary>
/// Converts KotobaSenpai's resolved word, phrase, and sentence pitch analysis into engine-agnostic
/// mora-level accent phrases so TTS output stays strictly aligned with displayed furigana and pitch accents.
/// </summary>
public static class SpeechProsodyBuilder
{
    private static readonly HashSet<char> PausePunctuation = ['、', '，', ',', '…', '—', '―', '。', '.', '！', '!', '；', ';', '：', ':'];
    private static readonly HashSet<char> QuestionPunctuation = ['？', '?'];

    public static SpeechUtterance FromWord(GroupedWord word)
    {
        ArgumentNullException.ThrowIfNull(word);
        var phrases = new List<SpeechAccentPhrase>();

        var lexicalPitch = word.GetLexicalPitch();
        if (!lexicalPitch.IsEmpty)
        {
            foreach (var entry in lexicalPitch.Entries)
            {
                var reading = ResolveEntryReading(word, entry);
                var accent = entry.Positions.Count > 0 ? entry.Positions[0] : 0;
                AddPhrase(phrases, reading, accent, isParticleOnly: IsSingleParticle(word));
            }
        }
        else
        {
            var segments = word.GetOverlayPitchSegments();
            if (segments.Count > 0)
            {
                foreach (var segment in segments)
                {
                    var reading = ResolveSegmentReading(word, segment);
                    var accent = segment.Pattern?.AccentPosition ?? 0;
                    AddPhrase(phrases, reading, accent, isParticleOnly: IsSingleParticle(word));
                }
            }
            else
            {
                var reading = ResolveWordReading(word);
                AddPhrase(phrases, reading, 0, isParticleOnly: IsSingleParticle(word));
            }
        }

        if (phrases.Count == 0 && !string.IsNullOrWhiteSpace(word.Reading))
            AddPhrase(phrases, word.Reading, 0, isParticleOnly: IsSingleParticle(word));

        return phrases.Count == 0 ? SpeechUtterance.Empty : new SpeechUtterance(word.Surface, phrases);
    }

    public static SpeechUtterance FromWordMeaning(WordMeaningView meaning)
    {
        ArgumentNullException.ThrowIfNull(meaning);
        var phrases = new List<SpeechAccentPhrase>();

        var lexicalPitch = meaning.EffectiveLexicalPitch;
        if (!lexicalPitch.IsEmpty)
        {
            foreach (var entry in lexicalPitch.Entries)
            {
                var accent = entry.Positions.Count > 0 ? entry.Positions[0] : 0;
                AddPhrase(phrases, entry.Reading, accent, isParticleOnly: false);
            }
        }
        else if (!string.IsNullOrWhiteSpace(meaning.Reading))
        {
            AddPhrase(phrases, meaning.Reading, 0, isParticleOnly: false);
        }

        return phrases.Count == 0 ? SpeechUtterance.Empty : new SpeechUtterance(meaning.Headword, phrases);
    }

    public static SpeechUtterance FromPhrase(
        IReadOnlyList<GroupedWord> coveredWords,
        IReadOnlyList<WordMeaningView>? memberMeanings,
        string? fallbackReading,
        string displayText = "")
    {
        ArgumentNullException.ThrowIfNull(coveredWords);
        if (coveredWords.Count > 0)
        {
            var merged = BuildFromWords(coveredWords, fallbackRawText: null);
            if (merged.Count > 0)
                return new SpeechUtterance(displayText, merged);
        }

        var phrases = new List<SpeechAccentPhrase>();
        if (memberMeanings is { Count: > 0 })
        {
            foreach (var meaning in memberMeanings)
            {
                var utterance = FromWordMeaning(meaning);
                phrases.AddRange(utterance.Phrases);
            }
        }
        if (phrases.Count == 0 && !string.IsNullOrWhiteSpace(fallbackReading))
        {
            foreach (var part in fallbackReading.Split([' ', '\u3000'], StringSplitOptions.RemoveEmptyEntries))
                AddPhrase(phrases, part, 0, isParticleOnly: false);
        }

        return phrases.Count == 0 ? SpeechUtterance.Empty : new SpeechUtterance(displayText, phrases);
    }

    public static SpeechUtterance FromSentence(IReadOnlyList<GroupedWord> sentenceWords, string? fallbackRawText = null)
    {
        ArgumentNullException.ThrowIfNull(sentenceWords);
        var phrases = BuildFromWords(sentenceWords, fallbackRawText);
        if (phrases.Count == 0)
            return SpeechUtterance.Empty;

        var display = !string.IsNullOrWhiteSpace(fallbackRawText)
            ? fallbackRawText
            : string.Concat(sentenceWords.Select(word => word.Surface));
        return new SpeechUtterance(display, phrases);
    }

    /// <summary>Natural Japanese sample utterance used by Settings → Speech preview.</summary>
    public static SpeechUtterance FromPreviewSample()
    {
        var phrases = new List<SpeechAccentPhrase>
        {
            BuildPhrase(["コ", "ン", "ニ", "チ", "ワ"], 0, hasPauseAfter: true),
            BuildPhrase(["コ", "ト", "バ", "セ", "ン", "パ", "イ", "ノ"], 5),
            BuildPhrase(["オ", "ン", "セ", "イ"], 1),
            BuildPhrase(["テ", "ス", "ト"], 1),
            BuildPhrase(["デ", "ス"], 0),
        };
        return new SpeechUtterance("こんにちは。言葉先輩の音声テストです。", phrases);
    }

    private static List<SpeechAccentPhrase> BuildFromWords(IReadOnlyList<GroupedWord> words, string? fallbackRawText)
    {
        var phrases = new List<SpeechAccentPhrase>();
        var index = 0;

        while (index < words.Count)
        {
            var word = words[index];
            var punctuationKind = ClassifyPunctuation(word.Surface);
            if (punctuationKind != PunctuationKind.None)
            {
                ApplyPunctuation(phrases, punctuationKind);
                index++;
                continue;
            }

            if (TryConsumeMergedAccentualPhrase(words, ref index, phrases))
                continue;

            var segments = word.GetOverlayPitchSegments();
            if (segments.Count > 0)
            {
                foreach (var segment in segments)
                {
                    if (string.IsNullOrWhiteSpace(segment.Reading))
                    {
                        var segPunct = ClassifyPunctuation(segment.Surface);
                        if (segPunct != PunctuationKind.None)
                            ApplyPunctuation(phrases, segPunct);
                        continue;
                    }

                    var reading = ResolveSegmentReading(word, segment);
                    var accent = segment.Pattern?.AccentPosition ?? 0;
                    AddPhrase(phrases, reading, accent, isParticleOnly: IsSingleParticle(word));
                }
            }
            else
            {
                var reading = ResolveWordReading(word);
                AddPhrase(phrases, reading, 0, isParticleOnly: IsSingleParticle(word));
            }

            // Detect trailing punctuation attached directly to the word's surface (e.g., token gap).
            if (index + 1 < words.Count && word.SourceTokens.Count > 0 && words[index + 1].SourceTokens.Count > 0)
            {
                var endOffset = word.SourceTokens[^1].StartOffset + word.SourceTokens[^1].Surface.Length;
                var nextStart = words[index + 1].SourceTokens[0].StartOffset;
                if (nextStart > endOffset && !string.IsNullOrEmpty(fallbackRawText) && nextStart <= fallbackRawText.Length)
                {
                    var gap = fallbackRawText.Substring(endOffset, nextStart - endOffset);
                    ApplyPunctuation(phrases, ClassifyPunctuation(gap));
                }
            }

            index++;
        }

        if (phrases.Count > 0 && !string.IsNullOrWhiteSpace(fallbackRawText))
        {
            var trimmed = fallbackRawText.TrimEnd();
            if (trimmed.Length > 0 && QuestionPunctuation.Contains(trimmed[^1]))
                phrases[^1] = phrases[^1] with { IsInterrogative = true };
        }

        return phrases;
    }

    private static bool TryConsumeMergedAccentualPhrase(
        IReadOnlyList<GroupedWord> words,
        ref int index,
        List<SpeechAccentPhrase> phrases)
    {
        var first = words[index];
        if (first.PhrasePitch is not { PhraseMoraOffset: 0, PhraseMoraCount: > 0 } firstPitch)
            return false;

        var totalMorae = firstPitch.PhraseMoraCount;
        var accentPosition = firstPitch.PhraseAccentPosition;
        var collectedMorae = new List<string>(totalMorae);
        var expectedOffset = 0;
        var cursor = index;

        while (cursor < words.Count)
        {
            var current = words[cursor];
            if (current.PhrasePitch is not { } currentPitch
                || currentPitch.PhraseMoraCount != totalMorae
                || currentPitch.PhraseAccentPosition != accentPosition
                || currentPitch.PhraseMoraOffset != expectedOffset
                || !string.Equals(current.SegmentId, first.SegmentId, StringComparison.Ordinal))
            {
                break;
            }

            var sliceMorae = ResolvePhraseSliceMorae(current, currentPitch);
            if (sliceMorae.Count != currentPitch.HighMorae.Count)
                break;

            collectedMorae.AddRange(sliceMorae);
            expectedOffset += sliceMorae.Count;
            cursor++;
            if (expectedOffset >= totalMorae)
                break;
        }

        if (cursor == index || expectedOffset != totalMorae || collectedMorae.Count == 0)
            return false;

        phrases.Add(BuildPhrase(collectedMorae, accentPosition));
        index = cursor;
        return true;
    }

    private static IReadOnlyList<string> ResolvePhraseSliceMorae(GroupedWord word, AccentualPhrasePitch phrasePitch)
    {
        var baseMorae = PitchAccent.SplitMorae(ToKatakana(phrasePitch.Reading));
        if (!word.HasOverriddenReading)
        {
            var pronunciation = BuildConcatenatedPronunciation(word.SourceTokens);
            if (!string.IsNullOrEmpty(pronunciation))
            {
                var pronMorae = PitchAccent.SplitMorae(ToKatakana(pronunciation));
                if (pronMorae.Count == baseMorae.Count)
                    return pronMorae;
            }
        }

        if (IsSingleParticle(word))
            return NormalizeSingleParticleKatakana(word.Surface, baseMorae);

        return baseMorae;
    }

    private static string ResolveEntryReading(GroupedWord word, LexicalPitchEntry entry)
    {
        if (!word.HasOverriddenReading && word.SourceTokens.Count > 0 && string.Equals(entry.Surface, word.Surface, StringComparison.Ordinal))
        {
            var pronunciation = BuildConcatenatedPronunciation(word.SourceTokens);
            if (!string.IsNullOrEmpty(pronunciation))
            {
                var entryMorae = PitchAccent.SplitMorae(ToKatakana(entry.Reading));
                var pronMorae = PitchAccent.SplitMorae(ToKatakana(pronunciation));
                if (entryMorae.Count == pronMorae.Count)
                    return pronunciation;
            }
        }

        return entry.Reading;
    }

    private static string ResolveSegmentReading(GroupedWord word, OverlayPitchSegment segment)
    {
        if (!word.HasOverriddenReading)
        {
            if (segment.SourceTokenIndex is int tokenIndex && tokenIndex >= 0 && tokenIndex < word.SourceTokens.Count)
            {
                var token = word.SourceTokens[tokenIndex];
                if (TryGetMatchingPronunciation(token.Pronunciation, segment.Reading, out var tokenPron))
                    return tokenPron;
                if (token.PartsOfSpeech.Pos1 == "助詞")
                    return NormalizeSingleParticleString(token.Surface, segment.Reading);
            }
            else if (string.Equals(segment.Surface, word.Surface, StringComparison.Ordinal))
            {
                var pronunciation = BuildConcatenatedPronunciation(word.SourceTokens);
                if (TryGetMatchingPronunciation(pronunciation, segment.Reading, out var spanPron))
                    return spanPron;
            }
        }

        return segment.Reading;
    }

    private static string ResolveWordReading(GroupedWord word)
    {
        if (!word.HasOverriddenReading)
        {
            var pronunciation = BuildConcatenatedPronunciation(word.SourceTokens);
            if (TryGetMatchingPronunciation(pronunciation, word.Reading, out var pron))
                return pron;
        }
        return word.Reading;
    }

    private static bool TryGetMatchingPronunciation(string? candidatePronunciation, string fallbackReading, out string result)
    {
        result = string.Empty;
        if (string.IsNullOrWhiteSpace(candidatePronunciation))
            return false;

        var candidateKata = ToKatakana(candidatePronunciation);
        if (!IsKatakanaPronunciation(candidateKata))
            return false;

        var fallbackMorae = PitchAccent.SplitMorae(ToKatakana(fallbackReading));
        var candidateMorae = PitchAccent.SplitMorae(candidateKata);
        if (fallbackMorae.Count == 0 || candidateMorae.Count != fallbackMorae.Count)
            return false;

        result = candidateKata;
        return true;
    }

    private static string BuildConcatenatedPronunciation(IReadOnlyList<Token> tokens)
    {
        if (tokens.Count == 0)
            return string.Empty;

        var sb = new StringBuilder();
        foreach (var token in tokens)
        {
            if (string.IsNullOrWhiteSpace(token.Pronunciation) || token.Pronunciation == "*")
                return string.Empty;
            sb.Append(token.Pronunciation);
        }
        return sb.ToString();
    }

    private static bool IsSingleParticle(GroupedWord word)
        => word.SourceTokens.Count == 1 && word.SourceTokens[0].PartsOfSpeech.Pos1 == "助詞";

    private static string NormalizeSingleParticleString(string surface, string reading) => surface switch
    {
        "は" => "ワ",
        "へ" => "エ",
        "を" => "オ",
        _ => reading,
    };

    private static IReadOnlyList<string> NormalizeSingleParticleKatakana(string surface, IReadOnlyList<string> morae)
    {
        if (morae.Count != 1)
            return morae;

        return surface switch
        {
            "は" => ["ワ"],
            "へ" => ["エ"],
            "を" => ["オ"],
            _ => morae,
        };
    }

    private static void AddPhrase(List<SpeechAccentPhrase> phrases, string? reading, int accentPosition, bool isParticleOnly)
    {
        if (string.IsNullOrWhiteSpace(reading))
            return;

        var katakana = ToKatakana(reading);
        var morae = PitchAccent.SplitMorae(katakana);
        if (morae.Count == 0)
            return;

        if (isParticleOnly && morae.Count == 1)
        {
            morae = morae[0] switch
            {
                "ハ" => ["ワ"],
                "ヘ" => ["エ"],
                "ヲ" => ["オ"],
                _ => morae,
            };
        }

        // Filter non-kana punctuation out of reading-derived morae.
        var cleanMorae = new List<string>(morae.Count);
        foreach (var mora in morae)
        {
            if (ContainsKanaOrProlongedMark(mora))
                cleanMorae.Add(mora);
        }

        if (cleanMorae.Count == 0)
            return;

        var clampedAccent = accentPosition >= 0 && accentPosition <= cleanMorae.Count ? accentPosition : 0;
        phrases.Add(BuildPhrase(cleanMorae, clampedAccent));
    }

    private static SpeechAccentPhrase BuildPhrase(
        IReadOnlyList<string> katakanaMorae,
        int accentPosition,
        bool hasPauseAfter = false,
        bool isInterrogative = false)
    {
        var morae = new SpeechMora[katakanaMorae.Count];
        var previousDevoiced = false;

        for (var i = 0; i < katakanaMorae.Count; i++)
        {
            var kata = katakanaMorae[i];
            var isNucleus = accentPosition > 0 && i + 1 == accentPosition;
            var devoiced = !previousDevoiced
                && !isNucleus
                && !PitchAccent.IsSpecialMora(kata)
                && PitchAccent.IsDevoicedVowel(katakanaMorae, i);
            morae[i] = new SpeechMora(kata, devoiced);
            previousDevoiced = devoiced;
        }

        var normalizedAccent = accentPosition >= 0 && accentPosition <= morae.Length ? accentPosition : 0;
        return new SpeechAccentPhrase(morae, normalizedAccent, hasPauseAfter, isInterrogative);
    }

    private enum PunctuationKind
    {
        None,
        Pause,
        Question,
    }

    private static PunctuationKind ClassifyPunctuation(string text)
    {
        var result = PunctuationKind.None;
        foreach (var ch in text)
        {
            if (QuestionPunctuation.Contains(ch))
                return PunctuationKind.Question;
            if (PausePunctuation.Contains(ch))
                result = PunctuationKind.Pause;
        }
        return result;
    }

    private static void ApplyPunctuation(List<SpeechAccentPhrase> phrases, PunctuationKind kind)
    {
        if (phrases.Count == 0 || kind == PunctuationKind.None)
            return;

        var last = phrases[^1];
        phrases[^1] = kind switch
        {
            PunctuationKind.Question => last with { IsInterrogative = true, HasPauseAfter = true },
            PunctuationKind.Pause => last with { HasPauseAfter = true },
            _ => last,
        };
    }

    private static bool ContainsKanaOrProlongedMark(string mora)
    {
        foreach (var ch in mora)
        {
            if (ch is (>= 'ァ' and <= 'ヶ') or 'ー' or 'ヴ' or 'ヵ' or 'ヶ')
                return true;
        }
        return false;
    }

    private static bool IsKatakanaPronunciation(string text)
    {
        if (string.IsNullOrEmpty(text))
            return false;

        foreach (var ch in text)
        {
            if (ch is not ((>= 'ァ' and <= 'ヶ') or 'ー'))
                return false;
        }
        return true;
    }

    internal static string ToKatakana(string text)
    {
        if (string.IsNullOrEmpty(text))
            return string.Empty;

        var chars = text.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
        {
            var c = chars[i];
            if (c is >= 'ぁ' and <= 'ゖ')
                chars[i] = (char)(c + 0x60);
            else if (c == 'ゝ')
                chars[i] = 'ヽ';
            else if (c == 'ゞ')
                chars[i] = 'ヾ';
        }
        return new string(chars);
    }
}
