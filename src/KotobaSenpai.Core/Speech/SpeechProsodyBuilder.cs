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
    private static readonly HashSet<char> PausePunctuation =
    [
        '、', '，', ',', '。', '．', '.', '！', '!', '；', ';', '：', ':',
        '…', '‥', '—', '―', '─', '━',
        '「', '」', '『', '』', '（', '）', '(', ')', '【', '】', '［', '］', '[', ']', '《', '》', '〈', '〉', '〔', '〕', '“', '”',
        '\u3000', '\r', '\n',
    ];
    private static readonly HashSet<char> QuestionPunctuation = ['？', '?'];
    private static readonly HashSet<char> ClosingWrappers =
    [
        '」', '』', '”', '’', '"', '\'', '）', ')', '】', '］', ']', '》', '〉', '〕',
    ];

    public static SpeechUtterance FromWord(GroupedWord word)
    {
        ArgumentNullException.ThrowIfNull(word);
        var phrases = new List<SpeechAccentPhrase>();

        if (!TryAppendStandalonePhrasePitch(phrases, word))
            AppendWordProsody(phrases, word);

        if (phrases.Count == 0 && !string.IsNullOrWhiteSpace(word.Reading))
            AddPhrase(phrases, word.Reading, 0, isParticleOnly: IsSingleParticle(word));

        return phrases.Count == 0 ? SpeechUtterance.Empty : new SpeechUtterance(word.Surface, phrases);
    }

    public static SpeechUtterance FromWordMeaning(WordMeaningView meaning)
    {
        ArgumentNullException.ThrowIfNull(meaning);
        var phrases = new List<SpeechAccentPhrase>();
        var isSingleParticleMeaning = string.Equals(meaning.Pos, "助詞", StringComparison.Ordinal)
            && meaning.Headword is "は" or "へ" or "を";

        var lexicalPitch = meaning.EffectiveLexicalPitch;
        if (!lexicalPitch.IsEmpty && CoversReadingExact(lexicalPitch.Entries.Select(e => e.Reading), meaning.Reading))
        {
            foreach (var entry in lexicalPitch.Entries)
            {
                var accent = entry.Positions.Count > 0 ? entry.Positions[0] : 0;
                AddPhrase(phrases, entry.Reading, accent, isParticleOnly: isSingleParticleMeaning);
            }
        }
        else if (meaning.PitchAccents is { Count: > 0 } pitchAccents
            && CoversReadingExact(pitchAccents.Select(p => p.Reading), meaning.Reading))
        {
            var startPhraseCount = phrases.Count;
            foreach (var segment in pitchAccents)
            {
                var reading = segment.AccentPosition is null
                    && segment.Surface is "は" or "へ" or "を"
                    && string.Equals(Kana.ToHiragana(segment.Reading), segment.Surface, StringComparison.Ordinal)
                    ? NormalizeSingleParticleString(segment.Surface, segment.Reading)
                    : segment.Reading;
                var cleanMorae = ExtractCleanKatakanaMorae(reading, isParticleOnly: isSingleParticleMeaning);
                if (cleanMorae.Count == 0)
                {
                    ApplyPunctuation(phrases, ClassifyPunctuation(segment.Surface));
                    continue;
                }

                if (segment.AccentPosition is null
                    && phrases.Count > startPhraseCount
                    && !JapaneseText.ContainsKanji(segment.Surface)
                    && CanAttachToLastPhrase(phrases))
                {
                    AppendMoraeToLastPhrase(phrases, cleanMorae);
                }
                else
                {
                    var clampedAccent = segment.AccentPosition is int pos && pos >= 0 && pos <= cleanMorae.Count ? pos : 0;
                    phrases.Add(BuildPhrase(cleanMorae, clampedAccent));
                }
            }
        }
        else if (!string.IsNullOrWhiteSpace(meaning.Reading))
        {
            AddPhrase(phrases, meaning.Reading, 0, isParticleOnly: isSingleParticleMeaning);
        }

        return phrases.Count == 0 ? SpeechUtterance.Empty : new SpeechUtterance(meaning.Headword, phrases);
    }

    public static SpeechUtterance FromPhrase(
        IReadOnlyList<GroupedWord> coveredWords,
        IReadOnlyList<WordMeaningView>? memberMeanings,
        string? fallbackReading,
        string displayText = "",
        string? fallbackRawText = null)
    {
        ArgumentNullException.ThrowIfNull(coveredWords);
        if (coveredWords.Count > 0)
        {
            var merged = BuildFromWords(coveredWords, fallbackRawText);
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
            if (IsPurePunctuationOrWhitespace(word.Surface))
            {
                ApplyPunctuation(phrases, ClassifyPunctuation(word.Surface));
                index++;
                continue;
            }

            // Apply any punctuation attached directly to the start of the word surface before emitting it.
            ApplyPunctuation(phrases, ClassifyLeadingPunctuation(word.Surface));

            GroupedWord lastConsumedWord;
            if (TryConsumeMergedAccentualPhrase(words, ref index, phrases))
            {
                lastConsumedWord = words[index - 1];
            }
            else
            {
                AppendWordProsody(phrases, word);
                lastConsumedWord = word;
                index++;
            }

            // Apply trailing punctuation attached directly to the word surface, then always inspect stripped gap punctuation.
            ApplyPunctuation(phrases, ClassifyTrailingPunctuation(lastConsumedWord.Surface));
            if (index < words.Count)
                ApplyInterWordGapPunctuation(phrases, lastConsumedWord, words[index], fallbackRawText);
        }

        if (phrases.Count > 0 && HasTrailingQuestionPunctuation(fallbackRawText))
            phrases[^1] = phrases[^1] with { IsInterrogative = true };

        return phrases;
    }

    private static void ApplyInterWordGapPunctuation(
        List<SpeechAccentPhrase> phrases,
        GroupedWord lastConsumedWord,
        GroupedWord nextWord,
        string? fallbackRawText)
    {
        if (phrases.Count == 0
            || string.IsNullOrEmpty(fallbackRawText)
            || lastConsumedWord.SourceTokens.Count == 0
            || nextWord.SourceTokens.Count == 0)
        {
            return;
        }

        var lastToken = lastConsumedWord.SourceTokens[^1];
        var endOffset = lastToken.StartOffset + lastToken.Surface.Length;
        var nextStart = nextWord.SourceTokens[0].StartOffset;
        if (endOffset >= 0 && nextStart > endOffset && nextStart <= fallbackRawText.Length)
        {
            var gap = fallbackRawText.Substring(endOffset, nextStart - endOffset);
            ApplyPunctuation(phrases, ClassifyPunctuation(gap));
        }
    }

    private static bool HasTrailingQuestionPunctuation(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return false;

        for (var i = text.Length - 1; i >= 0; i--)
        {
            var ch = text[i];
            if (char.IsWhiteSpace(ch) || ClosingWrappers.Contains(ch))
                continue;
            return QuestionPunctuation.Contains(ch);
        }

        return false;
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

    private static bool TryAppendStandalonePhrasePitch(List<SpeechAccentPhrase> phrases, GroupedWord word)
    {
        if (word.PhrasePitch is not { PhraseMoraOffset: 0, PhraseMoraCount: > 0 } phrasePitch
            || phrasePitch.HighMorae.Count != phrasePitch.PhraseMoraCount
            || !CoversReadingExact([phrasePitch.Reading], word.Reading))
        {
            return false;
        }

        var sliceMorae = ResolvePhraseSliceMorae(word, phrasePitch);
        if (sliceMorae.Count != phrasePitch.HighMorae.Count)
            return false;

        var clampedAccent = phrasePitch.PhraseAccentPosition >= 0 && phrasePitch.PhraseAccentPosition <= sliceMorae.Count
            ? phrasePitch.PhraseAccentPosition
            : 0;
        phrases.Add(BuildPhrase(sliceMorae, clampedAccent));
        return true;
    }

    private static void AppendWordProsody(List<SpeechAccentPhrase> phrases, GroupedWord word)
    {
        var startPhraseCount = phrases.Count;
        var isSingleParticle = IsSingleParticle(word);

        if (word.SpanPitch is { Positions.Count: > 0 } spanPitch
            && CoversReadingExact([spanPitch.Reading], word.Reading))
        {
            var reading = spanPitch.Reading;
            if (!word.HasOverriddenReading && TryResolveSpanPronunciation(word.SourceTokens, reading, out var spanPron))
                reading = spanPron;
            else if (isSingleParticle && string.Equals(Kana.ToHiragana(reading), Kana.ToHiragana(word.SourceTokens[0].Reading), StringComparison.Ordinal))
                reading = NormalizeSingleParticleString(word.Surface, reading);

            AddPhrase(phrases, reading, spanPitch.Positions[0], isParticleOnly: isSingleParticle);
            if (phrases.Count > startPhraseCount)
                return;
        }

        if (word.PhraseSegments.Count > 0 && TryAppendPhraseSegments(phrases, word, word.PhraseSegments))
            return;

        if (word.HasOverriddenReading)
        {
            if (TryAppendFromCorrectedPitchAccents(phrases, word))
                return;

            if (word.WordPitch is { Positions.Count: > 0 } wordPitch
                && string.Equals(wordPitch.Surface, word.Surface, StringComparison.Ordinal)
                && string.Equals(Kana.ToHiragana(wordPitch.Reading), Kana.ToHiragana(word.Reading), StringComparison.Ordinal))
            {
                AddPhrase(phrases, wordPitch.Reading, wordPitch.Positions[0], isParticleOnly: isSingleParticle);
                if (phrases.Count > startPhraseCount)
                    return;
            }

            AddPhrase(phrases, word.Reading, 0, isParticleOnly: isSingleParticle);
            return;
        }

        AppendFromSourceTokens(phrases, word);

        if (phrases.Count == startPhraseCount && !string.IsNullOrWhiteSpace(word.Reading))
            AddPhrase(phrases, ResolveWordReading(word), 0, isParticleOnly: isSingleParticle);
    }

    private static bool TryAppendPhraseSegments(
        List<SpeechAccentPhrase> phrases,
        GroupedWord word,
        IReadOnlyList<AccentualPhraseSegment> segments)
    {
        if (!CoversReadingExact(segments.Select(s => s.Pitch?.Reading ?? s.Reading), word.Reading))
            return false;

        var startPhraseCount = phrases.Count;
        var index = 0;

        while (index < segments.Count)
        {
            var segment = segments[index];
            if (string.IsNullOrWhiteSpace(segment.Reading))
            {
                ApplyPunctuation(phrases, ClassifyPunctuation(segment.Surface));
                index++;
                continue;
            }

            if (TryConsumeMergedSegmentPhrase(word, segments, ref index, phrases))
                continue;

            var alignedTokens = FindAlignedTokens(word, segment.SurfaceOffset, segment.Surface);
            var cleanMorae = ResolveSegmentCleanMorae(word, segment, alignedTokens);
            if (cleanMorae.Count == 0)
            {
                ApplyPunctuation(phrases, ClassifyPunctuation(segment.Surface));
                index++;
                continue;
            }

            var localAccent = ResolveStandaloneSegmentAccent(word, segment, alignedTokens);
            if (localAccent is null
                && phrases.Count > startPhraseCount
                && AreBoundTokens(alignedTokens)
                && CanAttachToLastPhrase(phrases))
            {
                AppendMoraeToLastPhrase(phrases, cleanMorae);
            }
            else
            {
                var clampedAccent = localAccent is int pos && pos >= 0 && pos <= cleanMorae.Count ? pos : 0;
                phrases.Add(BuildPhrase(cleanMorae, clampedAccent));
            }

            index++;
        }

        return phrases.Count > startPhraseCount;
    }

    private static bool TryConsumeMergedSegmentPhrase(
        GroupedWord word,
        IReadOnlyList<AccentualPhraseSegment> segments,
        ref int index,
        List<SpeechAccentPhrase> phrases)
    {
        var first = segments[index];
        if (first.Pitch is not { PhraseMoraOffset: 0, PhraseMoraCount: > 0 } firstPitch)
            return false;

        var totalMorae = firstPitch.PhraseMoraCount;
        var accentPosition = firstPitch.PhraseAccentPosition;
        var collectedMorae = new List<string>(totalMorae);
        var expectedOffset = 0;
        var cursor = index;

        while (cursor < segments.Count)
        {
            var current = segments[cursor];
            if (current.Pitch is not { } currentPitch
                || currentPitch.PhraseMoraCount != totalMorae
                || currentPitch.PhraseAccentPosition != accentPosition
                || currentPitch.PhraseMoraOffset != expectedOffset)
            {
                break;
            }

            var alignedTokens = FindAlignedTokens(word, current.SurfaceOffset, current.Surface);
            var sliceMorae = ResolveSegmentCleanMorae(word, current, alignedTokens);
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

        var clampedAccent = accentPosition >= 0 && accentPosition <= collectedMorae.Count ? accentPosition : 0;
        phrases.Add(BuildPhrase(collectedMorae, clampedAccent));
        index = cursor;
        return true;
    }

    private static bool TryAppendFromCorrectedPitchAccents(List<SpeechAccentPhrase> phrases, GroupedWord word)
    {
        if (word.CorrectedPitchAccents.Count == 0)
            return false;

        if (!CoversReadingExact(word.CorrectedPitchAccents.Select(s => s.Reading), word.Reading))
            return false;

        var startPhraseCount = phrases.Count;
        var isSingleParticle = IsSingleParticle(word);

        foreach (var segment in word.CorrectedPitchAccents)
        {
            var alignedTokens = FindAlignedTokens(word, segment.SurfaceOffset, segment.Surface);
            var reading = segment.Reading;
            if (alignedTokens.Count > 0
                && AreBoundTokens(alignedTokens)
                && string.Equals(
                    Kana.ToHiragana(reading),
                    Kana.ToHiragana(string.Concat(alignedTokens.Select(t => t.Reading))),
                    StringComparison.Ordinal))
            {
                if (TryResolveSpanPronunciation(alignedTokens, reading, out var pron))
                    reading = pron;
                else if (alignedTokens.Count == 1 && alignedTokens[0].PartsOfSpeech.Pos1 == "助詞")
                    reading = NormalizeSingleParticleString(alignedTokens[0].Surface, reading);
            }

            var cleanMorae = ExtractCleanKatakanaMorae(reading, isParticleOnly: isSingleParticle);
            if (cleanMorae.Count == 0)
            {
                ApplyPunctuation(phrases, ClassifyPunctuation(segment.Surface));
                continue;
            }

            var accent = segment.AccentPosition;
            if (accent is not null
                && word.WordPitch is { Positions.Count: > 0 } wordPitch
                && string.Equals(wordPitch.Surface, segment.Surface, StringComparison.Ordinal)
                && string.Equals(Kana.ToHiragana(wordPitch.Reading), Kana.ToHiragana(segment.Reading), StringComparison.Ordinal))
            {
                accent = wordPitch.Positions[0];
            }

            if (accent is null
                && phrases.Count > startPhraseCount
                && AreBoundTokens(alignedTokens)
                && CanAttachToLastPhrase(phrases))
            {
                AppendMoraeToLastPhrase(phrases, cleanMorae);
            }
            else
            {
                var clampedAccent = accent is int pos && pos >= 0 && pos <= cleanMorae.Count ? pos : 0;
                phrases.Add(BuildPhrase(cleanMorae, clampedAccent));
            }
        }

        return phrases.Count > startPhraseCount;
    }

    private static void AppendFromSourceTokens(List<SpeechAccentPhrase> phrases, GroupedWord word)
    {
        if (word.SourceTokens.Count == 0)
        {
            AddPhrase(phrases, word.Reading, 0, isParticleOnly: false);
            return;
        }

        var isSingleParticle = IsSingleParticle(word);
        var startPhraseCount = phrases.Count;

        foreach (var token in word.SourceTokens)
        {
            var reading = ResolveTokenReading(token);
            var cleanMorae = ExtractCleanKatakanaMorae(reading, isParticleOnly: isSingleParticle);
            if (cleanMorae.Count == 0)
            {
                ApplyPunctuation(phrases, ClassifyPunctuation(token.Surface));
                continue;
            }

            var accent = token.PitchAccentPosition;
            if (accent is null
                && phrases.Count > startPhraseCount
                && IsBoundToken(token)
                && CanAttachToLastPhrase(phrases))
            {
                AppendMoraeToLastPhrase(phrases, cleanMorae);
            }
            else
            {
                var clampedAccent = accent is int pos && pos >= 0 && pos <= cleanMorae.Count ? pos : 0;
                phrases.Add(BuildPhrase(cleanMorae, clampedAccent));
            }
        }
    }

    private static IReadOnlyList<string> ResolvePhraseSliceMorae(GroupedWord word, AccentualPhrasePitch phrasePitch)
    {
        var baseMorae = PitchAccent.SplitMorae(ToKatakana(phrasePitch.Reading));
        if (!word.HasOverriddenReading && TryResolveSpanPronunciation(word.SourceTokens, phrasePitch.Reading, out var pron))
        {
            var pronMorae = PitchAccent.SplitMorae(pron);
            if (pronMorae.Count == baseMorae.Count)
                return pronMorae;
        }

        if (IsSingleParticle(word))
            return NormalizeSingleParticleKatakana(word.Surface, baseMorae);

        return baseMorae;
    }

    private static IReadOnlyList<string> ResolveSegmentCleanMorae(
        GroupedWord word,
        AccentualPhraseSegment segment,
        IReadOnlyList<Token> alignedTokens)
    {
        var reading = segment.Pitch?.Reading ?? segment.Reading;
        if (!word.HasOverriddenReading && alignedTokens.Count > 0)
        {
            if (TryResolveSpanPronunciation(alignedTokens, reading, out var pron))
                reading = pron;
            else if (alignedTokens.Count == 1 && alignedTokens[0].PartsOfSpeech.Pos1 == "助詞")
                reading = NormalizeSingleParticleString(alignedTokens[0].Surface, reading);
        }
        else if (alignedTokens.Count == 1
            && alignedTokens[0].PartsOfSpeech.Pos1 == "助詞"
            && string.Equals(Kana.ToHiragana(reading), Kana.ToHiragana(alignedTokens[0].Reading), StringComparison.Ordinal))
        {
            reading = NormalizeSingleParticleString(alignedTokens[0].Surface, reading);
        }

        return ExtractCleanKatakanaMorae(reading, isParticleOnly: IsSingleParticle(word));
    }

    private static int? ResolveStandaloneSegmentAccent(
        GroupedWord word,
        AccentualPhraseSegment segment,
        IReadOnlyList<Token> alignedTokens)
    {
        if (word.HasOverriddenReading)
        {
            foreach (var corrected in word.CorrectedPitchAccents)
            {
                if (corrected.SurfaceOffset == segment.SurfaceOffset
                    && string.Equals(corrected.Surface, segment.Surface, StringComparison.Ordinal)
                    && string.Equals(Kana.ToHiragana(corrected.Reading), Kana.ToHiragana(segment.Reading), StringComparison.Ordinal))
                {
                    if (corrected.AccentPosition is not null
                        && word.WordPitch is { Positions.Count: > 0 } wordPitch
                        && string.Equals(wordPitch.Surface, corrected.Surface, StringComparison.Ordinal)
                        && string.Equals(Kana.ToHiragana(wordPitch.Reading), Kana.ToHiragana(corrected.Reading), StringComparison.Ordinal))
                    {
                        return wordPitch.Positions[0];
                    }

                    return corrected.AccentPosition;
                }
            }

            return null;
        }

        return alignedTokens.Count == 1 ? alignedTokens[0].PitchAccentPosition : null;
    }

    private static IReadOnlyList<Token> FindAlignedTokens(GroupedWord word, int surfaceOffset, string surface)
    {
        if (surfaceOffset < 0 || string.IsNullOrEmpty(surface) || word.SourceTokens.Count == 0)
            return [];

        var offset = 0;
        var matched = new List<Token>();
        var targetEnd = surfaceOffset + surface.Length;

        foreach (var token in word.SourceTokens)
        {
            var tokenEnd = offset + token.Surface.Length;
            if (offset >= surfaceOffset && tokenEnd <= targetEnd)
                matched.Add(token);
            else if (matched.Count > 0)
                break;

            offset = tokenEnd;
            if (offset >= targetEnd)
                break;
        }

        return matched.Count > 0
            && string.Equals(string.Concat(matched.Select(t => t.Surface)), surface, StringComparison.Ordinal)
            ? matched
            : [];
    }

    private static string ResolveTokenReading(Token token)
    {
        if (TryGetMatchingPronunciation(token.Pronunciation, token.Reading, out var tokenPron))
            return tokenPron;
        if (token.PartsOfSpeech.Pos1 == "助詞")
            return NormalizeSingleParticleString(token.Surface, token.Reading);
        return token.Reading;
    }

    private static bool TryResolveSpanPronunciation(
        IReadOnlyList<Token> tokens,
        string targetReading,
        out string pronunciation)
    {
        pronunciation = string.Empty;
        if (tokens.Count == 0)
            return false;

        var sourceReading = string.Concat(tokens.Select(t => t.Reading));
        if (!string.Equals(Kana.ToHiragana(sourceReading), Kana.ToHiragana(targetReading), StringComparison.Ordinal))
            return false;

        var sb = new StringBuilder();
        foreach (var token in tokens)
            sb.Append(ResolveTokenReading(token));

        return TryGetMatchingPronunciation(sb.ToString(), targetReading, out pronunciation);
    }

    private static string ResolveWordReading(GroupedWord word)
    {
        if (!word.HasOverriddenReading && TryResolveSpanPronunciation(word.SourceTokens, word.Reading, out var pron))
            return pron;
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

    private static bool IsBoundToken(Token token)
        => token.PartsOfSpeech.Pos1 is "助詞" or "助動詞";

    private static bool AreBoundTokens(IReadOnlyList<Token> tokens)
        => tokens.Count > 0 && tokens.All(IsBoundToken);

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

    private static bool CanAttachToLastPhrase(List<SpeechAccentPhrase> phrases)
        => phrases.Count > 0 && !phrases[^1].HasPauseAfter && !phrases[^1].IsInterrogative;

    private static void AppendMoraeToLastPhrase(List<SpeechAccentPhrase> phrases, IReadOnlyList<string> additionalMorae)
    {
        var last = phrases[^1];
        var combined = new List<string>(last.Morae.Count + additionalMorae.Count);
        foreach (var mora in last.Morae)
            combined.Add(mora.Katakana);
        combined.AddRange(additionalMorae);
        phrases[^1] = BuildPhrase(combined, last.AccentPosition, last.HasPauseAfter, last.IsInterrogative);
    }

    private static void AddPhrase(List<SpeechAccentPhrase> phrases, string? reading, int accentPosition, bool isParticleOnly)
    {
        var cleanMorae = ExtractCleanKatakanaMorae(reading, isParticleOnly);
        if (cleanMorae.Count == 0)
            return;

        var clampedAccent = accentPosition >= 0 && accentPosition <= cleanMorae.Count ? accentPosition : 0;
        phrases.Add(BuildPhrase(cleanMorae, clampedAccent));
    }

    private static List<string> ExtractCleanKatakanaMorae(string? reading, bool isParticleOnly)
    {
        if (string.IsNullOrWhiteSpace(reading))
            return [];

        var morae = PitchAccent.SplitMorae(ToKatakana(reading));
        if (morae.Count == 0)
            return [];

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

        return cleanMorae;
    }

    private static bool CoversReadingExact(IEnumerable<string?> partReadings, string? targetReading)
    {
        var targetMorae = ExtractCleanKatakanaMorae(targetReading, isParticleOnly: false);
        if (targetMorae.Count == 0)
            return true;

        var combined = new List<string>(targetMorae.Count);
        foreach (var part in partReadings)
            combined.AddRange(ExtractCleanKatakanaMorae(part, isParticleOnly: false));

        if (combined.Count != targetMorae.Count)
            return false;

        for (var i = 0; i < combined.Count; i++)
        {
            if (!string.Equals(combined[i], targetMorae[i], StringComparison.Ordinal))
                return false;
        }

        return true;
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

    private static bool IsPurePunctuationOrWhitespace(string text)
    {
        if (string.IsNullOrEmpty(text))
            return false;

        foreach (var ch in text)
        {
            if (!char.IsWhiteSpace(ch)
                && !char.IsPunctuation(ch)
                && !PausePunctuation.Contains(ch)
                && !QuestionPunctuation.Contains(ch))
            {
                return false;
            }
        }

        return true;
    }

    private static PunctuationKind ClassifyLeadingPunctuation(string text)
    {
        var result = PunctuationKind.None;
        foreach (var ch in text)
        {
            if (QuestionPunctuation.Contains(ch))
                result = PunctuationKind.Question;
            else if (PausePunctuation.Contains(ch) && result == PunctuationKind.None)
                result = PunctuationKind.Pause;
            else if (!char.IsWhiteSpace(ch) && !char.IsPunctuation(ch))
                break;
        }
        return result;
    }

    private static PunctuationKind ClassifyTrailingPunctuation(string text)
    {
        var result = PunctuationKind.None;
        for (var i = text.Length - 1; i >= 0; i--)
        {
            var ch = text[i];
            if (QuestionPunctuation.Contains(ch))
                return PunctuationKind.Question;
            if (PausePunctuation.Contains(ch))
                result = PunctuationKind.Pause;
            else if (!char.IsWhiteSpace(ch) && !char.IsPunctuation(ch))
                break;
        }
        return result;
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
