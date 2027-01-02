using KotobaSenpai.Core.Dictionary;
using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.Japanese;
using KotobaSenpai.Core.PhraseAnalysis;
using KotobaSenpai.Core.Speech;
using KotobaSenpai.Core.Tokenization;
using KotobaSenpai.Core.WordGrouping;

namespace KotobaSenpai.Core.Tests.Speech;

public sealed class SpeechProsodyBuilderTests
{
    private static readonly ScreenRect DefaultRect = new(0, 0, 40, 20);

    private static Token MakeToken(
        string surface,
        string reading,
        string pronunciation,
        string pos1,
        string aType,
        int startOffset)
        => new(surface, surface, surface, reading, reading, pronunciation,
            new PartsOfSpeech(pos1, "", "", ""), "", "", aType, startOffset);

    [Fact]
    public void Connected_accentual_phrase_distinguishes_heiban_from_odaka()
    {
        var hashiHeiban = new GroupedWord(
            MakeToken("橋", "ハシ", "ハシ", "名詞", "0", 0), DefaultRect)
        {
            PhrasePitch = new AccentualPhrasePitch("はし", [false, true], PhraseAccentPosition: 0, PhraseMoraOffset: 0, PhraseMoraCount: 3),
        }.WithSegment("s1", 0);
        var gaHeiban = new GroupedWord(
            MakeToken("が", "ガ", "ガ", "助詞", "*", 1), DefaultRect)
        {
            PhrasePitch = new AccentualPhrasePitch("が", [true], PhraseAccentPosition: 0, PhraseMoraOffset: 2, PhraseMoraCount: 3),
        }.WithSegment("s1", 1);

        var hashiOdaka = new GroupedWord(
            MakeToken("橋", "ハシ", "ハシ", "名詞", "2", 0), DefaultRect)
        {
            PhrasePitch = new AccentualPhrasePitch("はし", [false, true], PhraseAccentPosition: 2, PhraseMoraOffset: 0, PhraseMoraCount: 3),
        }.WithSegment("s2", 0);
        var gaOdaka = new GroupedWord(
            MakeToken("が", "ガ", "ガ", "助詞", "*", 1), DefaultRect)
        {
            PhrasePitch = new AccentualPhrasePitch("が", [false], PhraseAccentPosition: 2, PhraseMoraOffset: 2, PhraseMoraCount: 3),
        }.WithSegment("s2", 1);

        var heibanUtterance = SpeechProsodyBuilder.FromSentence([hashiHeiban, gaHeiban]);
        var odakaUtterance = SpeechProsodyBuilder.FromSentence([hashiOdaka, gaOdaka]);

        Assert.Single(heibanUtterance.Phrases);
        Assert.Equal("ハシガ'", VoicevoxKanaSerializer.Serialize(heibanUtterance));

        Assert.Single(odakaUtterance.Phrases);
        Assert.Equal("ハシ'ガ", VoicevoxKanaSerializer.Serialize(odakaUtterance));
    }

    [Fact]
    public void Single_particle_uses_spoken_pronunciation()
    {
        var wa = new GroupedWord(MakeToken("は", "ハ", "ワ", "助詞", "*", 0), DefaultRect);
        var he = new GroupedWord(MakeToken("へ", "ヘ", "エ", "助詞", "*", 1), DefaultRect);
        var wo = new GroupedWord(MakeToken("を", "ヲ", "オ", "助詞", "*", 2), DefaultRect);

        Assert.Equal("ワ'", VoicevoxKanaSerializer.Serialize(SpeechProsodyBuilder.FromWord(wa)));
        Assert.Equal("エ'", VoicevoxKanaSerializer.Serialize(SpeechProsodyBuilder.FromWord(he)));
        Assert.Equal("オ'", VoicevoxKanaSerializer.Serialize(SpeechProsodyBuilder.FromWord(wo)));
    }

    [Fact]
    public void Overridden_reading_uses_llm_reading_instead_of_stale_unidic_pronunciation()
    {
        var baseWord = new GroupedWord(MakeToken("人気", "ニンキ", "ニンキ", "名詞", "0", 0), DefaultRect);
        var overridden = baseWord.WithOverriddenReading("ひとけ");

        var utterance = SpeechProsodyBuilder.FromWord(overridden);
        Assert.Equal("_ヒトケ'", VoicevoxKanaSerializer.Serialize(utterance));
    }

    [Fact]
    public void Sentence_applies_pause_for_comma_and_interrogative_for_question_mark()
    {
        var hello = new GroupedWord(MakeToken("こんにちは", "コンニチワ", "コンニチワ", "感動詞", "5", 0), DefaultRect)
            .WithSegment("s1", 0);
        var comma = new GroupedWord(MakeToken("、", "、", "", "補助記号", "*", 5), DefaultRect)
            .WithSegment("s1", 1);
        var really = new GroupedWord(MakeToken("本当", "ホントウ", "ホントー", "名詞", "0", 6), DefaultRect)
            .WithSegment("s1", 2);

        var utterance = SpeechProsodyBuilder.FromSentence([hello, comma, really], "こんにちは、本当？");

        Assert.Equal(2, utterance.Phrases.Count);
        Assert.True(utterance.Phrases[0].HasPauseAfter);
        Assert.True(utterance.Phrases[1].IsInterrogative);
        var kana = VoicevoxKanaSerializer.Serialize(utterance);
        Assert.Equal("コンニチワ'、ホントオ'？", kana);
    }

    [Fact]
    public void Devoicing_suppresses_accent_nucleus_mora()
    {
        // "あした" with accent on mora 2 (シ): シ carries the nucleus and must stay voiced.
        var meaning = new WordMeaningView("明日", "あした", "名詞", "tomorrow", "", [
            new PitchAccentSummary("明日", "あした", 0, 2, null),
        ]);

        var utterance = SpeechProsodyBuilder.FromWordMeaning(meaning);
        var phrase = Assert.Single(utterance.Phrases);
        Assert.False(phrase.Morae[1].Devoiced);
        Assert.Equal("アシ'タ", VoicevoxKanaSerializer.Serialize(utterance));
    }

    [Fact]
    public void Preview_sample_produces_valid_non_empty_kana()
    {
        var preview = SpeechProsodyBuilder.FromPreviewSample();
        Assert.True(preview.HasContent);
        var kana = VoicevoxKanaSerializer.Serialize(preview);
        Assert.False(string.IsNullOrWhiteSpace(kana));
        Assert.Contains("、", kana);
        Assert.Contains("'", kana);
    }

    private static GroupedWord MakeSpanWord(IReadOnlyList<Token> tokens, string? overrideReading = null)
    {
        var span = new LookupSpan(tokens, tokens[0].Lemma, [], overrideReading);
        return new GroupedWord(span, DefaultRect);
    }

    private static string FlattenMorae(SpeechUtterance utterance)
        => string.Concat(utterance.Phrases.SelectMany(p => p.Morae).Select(m => m.Katakana));

    [Fact]
    public void Multi_token_word_with_particles_and_auxiliaries_preserves_all_morae_and_attaches_bound_tokens()
    {
        // 心を開いた: 心(2) + を(*) + 開い(2) + た(*)
        var kokoroWoHiraita = MakeSpanWord([
            MakeToken("心", "ココロ", "ココロ", "名詞", "2", 0),
            MakeToken("を", "ヲ", "オ", "助詞", "*", 1),
            MakeToken("開い", "ヒライ", "ヒライ", "動詞", "2", 2),
            MakeToken("た", "タ", "タ", "助動詞", "*", 4),
        ]);

        var utterance = SpeechProsodyBuilder.FromWord(kokoroWoHiraita);

        Assert.Equal("ココロオヒライタ", FlattenMorae(utterance));
        Assert.Equal(2, utterance.Phrases.Count);
        Assert.Equal("ココ'ロオ/ヒラ'イタ", VoicevoxKanaSerializer.Serialize(utterance));
    }

    [Fact]
    public void Multi_token_words_tabetemiru_and_iwareteita_preserve_all_morae()
    {
        // 食べてみる: 食べ(2) + て(*) + みる(1)
        var tabetemiru = MakeSpanWord([
            MakeToken("食べ", "タベ", "タベ", "動詞", "2", 0),
            MakeToken("て", "テ", "テ", "助詞", "*", 2),
            MakeToken("みる", "ミル", "ミル", "動詞", "1", 3),
        ]);

        var tabeteUtterance = SpeechProsodyBuilder.FromWord(tabetemiru);
        Assert.Equal("タベテミル", FlattenMorae(tabeteUtterance));
        Assert.Equal("タベ'テ/ミ'ル", VoicevoxKanaSerializer.Serialize(tabeteUtterance));

        // 言われていた: 言わ(0) + れ(*) + て(*) + い(*) + た(*)
        var iwareteita = MakeSpanWord([
            MakeToken("言わ", "イワ", "イワ", "動詞", "0", 0),
            MakeToken("れ", "レ", "レ", "助動詞", "*", 2),
            MakeToken("て", "テ", "テ", "助詞", "*", 3),
            MakeToken("い", "イ", "イ", "動詞", "*", 4),
            MakeToken("た", "タ", "タ", "助動詞", "*", 5),
        ]);

        var iwareteUtterance = SpeechProsodyBuilder.FromWord(iwareteita);
        Assert.Equal("イワレテイタ", FlattenMorae(iwareteUtterance));
        Assert.Equal("イワレテ'/イタ'", VoicevoxKanaSerializer.Serialize(iwareteUtterance));
    }

    [Fact]
    public void Multi_token_span_normalizes_particle_pronunciations_even_when_unidic_pronunciation_is_missing()
    {
        var waWord = MakeSpanWord([
            MakeToken("私", "ワタシ", "ワタシ", "名詞", "0", 0),
            MakeToken("は", "ハ", "*", "助詞", "*", 1),
        ]);
        var heWord = MakeSpanWord([
            MakeToken("ここ", "ココ", "ココ", "名詞", "0", 0),
            MakeToken("へ", "ヘ", "", "助詞", "*", 2),
        ]);
        var woWord = MakeSpanWord([
            MakeToken("水", "ミズ", "ミズ", "名詞", "0", 0),
            MakeToken("を", "ヲ", "*", "助詞", "*", 1),
        ]);

        Assert.Equal("ワタシワ", FlattenMorae(SpeechProsodyBuilder.FromWord(waWord)));
        Assert.Equal("ワタシワ'", VoicevoxKanaSerializer.Serialize(SpeechProsodyBuilder.FromWord(waWord)));
        Assert.Equal("ココエ", FlattenMorae(SpeechProsodyBuilder.FromWord(heWord)));
        Assert.Equal("ココエ'", VoicevoxKanaSerializer.Serialize(SpeechProsodyBuilder.FromWord(heWord)));
        Assert.Equal("ミズオ", FlattenMorae(SpeechProsodyBuilder.FromWord(woWord)));
        Assert.Equal("ミズオ'", VoicevoxKanaSerializer.Serialize(SpeechProsodyBuilder.FromWord(woWord)));
    }

    [Fact]
    public void FromWord_respects_span_pitch_and_resolves_particle_pronunciation()
    {
        var word = MakeSpanWord([
            MakeToken("心", "ココロ", "ココロ", "名詞", "2", 0),
            MakeToken("を", "ヲ", "オ", "助詞", "*", 1),
            MakeToken("開い", "ヒライ", "ヒライ", "動詞", "2", 2),
            MakeToken("た", "タ", "タ", "助動詞", "*", 4),
        ]) with
        {
            SpanPitch = new SpanPitch("こころをひらいた", [2], SpanPitchSource.Dictionary),
        };

        var utterance = SpeechProsodyBuilder.FromWord(word);
        Assert.Single(utterance.Phrases);
        Assert.Equal("ココロオヒライタ", FlattenMorae(utterance));
        Assert.Equal("ココ'ロオヒライタ", VoicevoxKanaSerializer.Serialize(utterance));
    }

    [Fact]
    public void FromWord_merges_complete_intra_span_phrase_segments_and_ignores_partial_cross_word_pitch()
    {
        // Intra-span merged APs: (心+を accent 2) and (開い+た accent 2)
        var intraSpan = MakeSpanWord([
            MakeToken("心", "ココロ", "ココロ", "名詞", "2", 0),
            MakeToken("を", "ヲ", "オ", "助詞", "*", 1),
            MakeToken("開い", "ヒライ", "ヒライ", "動詞", "2", 2),
            MakeToken("た", "タ", "タ", "助動詞", "*", 4),
        ]) with
        {
            PhraseSegments =
            [
                new AccentualPhraseSegment("心", 0, "こころ",
                    new AccentualPhrasePitch("こころ", [false, true, false], PhraseAccentPosition: 2, PhraseMoraOffset: 0, PhraseMoraCount: 4)),
                new AccentualPhraseSegment("を", 1, "を",
                    new AccentualPhrasePitch("を", [false], PhraseAccentPosition: 2, PhraseMoraOffset: 3, PhraseMoraCount: 4)),
                new AccentualPhraseSegment("開い", 2, "ひらい",
                    new AccentualPhrasePitch("ひらい", [false, true, false], PhraseAccentPosition: 2, PhraseMoraOffset: 0, PhraseMoraCount: 4)),
                new AccentualPhraseSegment("た", 4, "た",
                    new AccentualPhrasePitch("た", [false], PhraseAccentPosition: 2, PhraseMoraOffset: 3, PhraseMoraCount: 4)),
            ],
        };

        var intraUtterance = SpeechProsodyBuilder.FromWord(intraSpan);
        Assert.Equal(2, intraUtterance.Phrases.Count);
        Assert.Equal("ココ'ロオ/ヒラ'イタ", VoicevoxKanaSerializer.Serialize(intraUtterance));

        // Standalone full-word PhrasePitch is honored.
        var fullPhraseWord = MakeSpanWord([
            MakeToken("橋", "ハシ", "ハシ", "名詞", "0", 0),
            MakeToken("が", "ガ", "ガ", "助詞", "*", 1),
        ]) with
        {
            PhrasePitch = new AccentualPhrasePitch("はしが", [false, true, false], PhraseAccentPosition: 2, PhraseMoraOffset: 0, PhraseMoraCount: 3),
        };
        var fullPhraseUtterance = SpeechProsodyBuilder.FromWord(fullPhraseWord);
        Assert.Single(fullPhraseUtterance.Phrases);
        Assert.Equal("ハシ'ガ", VoicevoxKanaSerializer.Serialize(fullPhraseUtterance));

        // Partial cross-word PhrasePitch must NOT leak sentence AP accent (e.g. offset 2 of a 6-mora phrase).
        var partialWord = new GroupedWord(MakeToken("花", "ハナ", "ハナ", "名詞", "0", 2), DefaultRect)
        {
            PhrasePitch = new AccentualPhrasePitch("はな", [false, false], PhraseAccentPosition: 2, PhraseMoraOffset: 2, PhraseMoraCount: 6),
        };
        var partialUtterance = SpeechProsodyBuilder.FromWord(partialWord);
        Assert.Single(partialUtterance.Phrases);
        Assert.Equal("ハナ'", VoicevoxKanaSerializer.Serialize(partialUtterance));
    }

    [Fact]
    public void FromWord_ignores_out_of_context_partial_cross_word_slice_inside_phrase_segments()
    {
        // First segment belongs to a larger preceding cross-word phrase (offset 2 of 5, accent 1).
        var word = MakeSpanWord([
            MakeToken("心", "ココロ", "ココロ", "名詞", "2", 2),
            MakeToken("を", "ヲ", "オ", "助詞", "*", 3),
        ]) with
        {
            PhraseSegments =
            [
                new AccentualPhraseSegment("心", 0, "こころ",
                    new AccentualPhrasePitch("こころ", [false, false, false], PhraseAccentPosition: 1, PhraseMoraOffset: 2, PhraseMoraCount: 5)),
                new AccentualPhraseSegment("を", 1, "を", null),
            ],
        };

        var utterance = SpeechProsodyBuilder.FromWord(word);
        Assert.Equal("ココロオ", FlattenMorae(utterance));
        // Uses 心's own lexical accent (2) instead of the cross-word AP accent (1), with を attached.
        Assert.Equal("ココ'ロオ", VoicevoxKanaSerializer.Serialize(utterance));
    }

    [Fact]
    public void Overridden_reading_with_corrected_pitch_accents_preserves_null_accent_particles()
    {
        var baseWord = MakeSpanWord([
            MakeToken("心", "ココロ", "ココロ", "名詞", "2", 0),
            MakeToken("を", "ヲ", "オ", "助詞", "*", 1),
            MakeToken("開い", "アケ", "アケ", "動詞", "0", 2),
            MakeToken("た", "タ", "タ", "助動詞", "*", 4),
        ]).WithOverriddenReading("こころをひらいた");

        var withCorrected = baseWord.WithCorrectedWordPitch(
            new WordPitchReference("心", "こころ", [2]),
            [
                new PitchAccentSummary("心", "こころ", 0, 2, null),
                new PitchAccentSummary("を", "を", 1, null, null),
                new PitchAccentSummary("開い", "ひらい", 2, 2, null),
                new PitchAccentSummary("た", "た", 4, null, null),
            ]);

        var utterance = SpeechProsodyBuilder.FromWord(withCorrected);
        Assert.Equal("ココロオヒライタ", FlattenMorae(utterance));
        Assert.Equal("ココ'ロオ/ヒラ'イタ", VoicevoxKanaSerializer.Serialize(utterance));
    }

    [Fact]
    public void Overridden_reading_with_stem_only_word_pitch_falls_back_to_full_reading()
    {
        var baseWord = MakeSpanWord([
            MakeToken("心", "ココロ", "ココロ", "名詞", "2", 0),
            MakeToken("を", "ヲ", "オ", "助詞", "*", 1),
            MakeToken("開い", "ヒライ", "ヒライ", "動詞", "2", 2),
            MakeToken("た", "タ", "タ", "助動詞", "*", 4),
        ]).WithOverriddenReading("こころをひらいた");

        var stemOnly = baseWord.WithCorrectedWordPitch(new WordPitchReference("心", "こころ", [2]), []);

        var utterance = SpeechProsodyBuilder.FromWord(stemOnly);
        Assert.Equal("ココロヲヒライタ", FlattenMorae(utterance));
        Assert.Equal("ココロオヒライタ'", VoicevoxKanaSerializer.Serialize(utterance));
    }

    [Fact]
    public void Overridden_reading_with_matching_full_word_pitch_uses_word_pitch_accent()
    {
        var baseWord = new GroupedWord(MakeToken("人気", "ニンキ", "ニンキ", "名詞", "0", 0), DefaultRect)
            .WithOverriddenReading("ひとけ");
        var withWordPitch = baseWord.WithCorrectedWordPitch(new WordPitchReference("人気", "ひとけ", [2]), []);

        var utterance = SpeechProsodyBuilder.FromWord(withWordPitch);
        Assert.Equal("_ヒト'ケ", VoicevoxKanaSerializer.Serialize(utterance));
    }

    [Fact]
    public void FromWordMeaning_preserves_particles_and_auxiliaries_dropped_by_lexical_pitch_projection()
    {
        var meaning = new WordMeaningView("心を開いた", "こころをひらいた", "動詞", "opened one's heart", "", [
            new PitchAccentSummary("心", "こころ", 0, 2, "[2] LHL↓"),
            new PitchAccentSummary("を", "を", 1, null, null),
            new PitchAccentSummary("開い", "ひらい", 2, 2, "[2] LH↓L"),
            new PitchAccentSummary("た", "た", 4, null, null),
        ]);

        // EffectiveLexicalPitch drops を and た, so FromWordMeaning must use PitchAccents instead.
        Assert.Equal(2, meaning.EffectiveLexicalPitch.Entries.Count);

        var utterance = SpeechProsodyBuilder.FromWordMeaning(meaning);
        Assert.Equal("ココロオヒライタ", FlattenMorae(utterance));
        Assert.Equal("ココ'ロオ/ヒラ'イタ", VoicevoxKanaSerializer.Serialize(utterance));
    }

    [Fact]
    public void FromWordMeaning_normalizes_wa_and_he_particles_inside_multi_token_pitch_accents()
    {
        var waMeaning = new WordMeaningView("私には", "わたしには", "連語", "to me", "", [
            new PitchAccentSummary("私", "わたし", 0, 0, "[0] LHH"),
            new PitchAccentSummary("に", "に", 1, null, null),
            new PitchAccentSummary("は", "は", 2, null, null),
        ]);

        var waUtterance = SpeechProsodyBuilder.FromWordMeaning(waMeaning);
        Assert.Equal("ワタシニワ", FlattenMorae(waUtterance));
        Assert.Equal("ワタシニワ'", VoicevoxKanaSerializer.Serialize(waUtterance));

        var heMeaning = new WordMeaningView("学校へ行く", "がっこうへいく", "連語", "go to school", "", [
            new PitchAccentSummary("学校", "がっこう", 0, 0, "[0] LHHH"),
            new PitchAccentSummary("へ", "へ", 2, null, null),
            new PitchAccentSummary("行く", "いく", 3, 0, "[0] LH"),
        ]);

        var heUtterance = SpeechProsodyBuilder.FromWordMeaning(heMeaning);
        Assert.Equal("ガッコウエイク", FlattenMorae(heUtterance));
        Assert.Equal("ガッコウエ'/イク'", VoicevoxKanaSerializer.Serialize(heUtterance));
    }

    [Fact]
    public void FromWordMeaning_ignores_same_mora_count_stale_lexical_pitch()
    {
        var meaning = new WordMeaningView("人気", "ひとけ", "名詞", "signs of life", "")
        {
            HasOverriddenReading = true,
            LexicalPitch = new LexicalPitch([new LexicalPitchEntry("人気", "にんき", [0])]),
        };

        var utterance = SpeechProsodyBuilder.FromWordMeaning(meaning);
        Assert.Equal("ヒトケ", FlattenMorae(utterance));
        Assert.Equal("_ヒトケ'", VoicevoxKanaSerializer.Serialize(utterance));
    }

    [Fact]
    public void FromWordMeaning_does_not_attach_null_accent_kanji_or_cross_punctuation_pause()
    {
        var kanjiMeaning = new WordMeaningView("心開く", "こころひらく", "連語", "open one's heart", "", [
            new PitchAccentSummary("心", "こころ", 0, 2, "[2] LHL"),
            new PitchAccentSummary("開く", "ひらく", 1, null, null),
        ]);

        var kanjiUtterance = SpeechProsodyBuilder.FromWordMeaning(kanjiMeaning);
        Assert.Equal(2, kanjiUtterance.Phrases.Count);
        Assert.Equal("ココ'ロ/ヒラク'", VoicevoxKanaSerializer.Serialize(kanjiUtterance));

        var pausedMeaning = new WordMeaningView("心、を", "こころ、を", "連語", "heart, object", "", [
            new PitchAccentSummary("心", "こころ", 0, 2, "[2] LHL"),
            new PitchAccentSummary("、", "、", 1, null, null),
            new PitchAccentSummary("を", "を", 2, null, null),
        ]);

        var pausedUtterance = SpeechProsodyBuilder.FromWordMeaning(pausedMeaning);
        Assert.Equal(2, pausedUtterance.Phrases.Count);
        Assert.True(pausedUtterance.Phrases[0].HasPauseAfter);
        Assert.Equal("ココ'ロ、オ'", VoicevoxKanaSerializer.Serialize(pausedUtterance));
    }

    [Fact]
    public void FromWord_does_not_attach_bound_token_across_pause_and_ignores_mismatched_span_pitch()
    {
        var pausedWord = MakeSpanWord([
            MakeToken("心", "ココロ", "ココロ", "名詞", "2", 0),
            MakeToken("、", "、", "", "補助記号", "*", 1),
            MakeToken("を", "ヲ", "オ", "助詞", "*", 2),
        ]);

        var pausedUtterance = SpeechProsodyBuilder.FromWord(pausedWord);
        Assert.Equal(2, pausedUtterance.Phrases.Count);
        Assert.True(pausedUtterance.Phrases[0].HasPauseAfter);
        Assert.Equal("ココ'ロ、オ'", VoicevoxKanaSerializer.Serialize(pausedUtterance));

        var mismatchedSpan = new GroupedWord(MakeToken("人気", "ヒトケ", "ヒトケ", "名詞", "0", 0), DefaultRect)
        {
            SpanPitch = new SpanPitch("にんき", [0], SpanPitchSource.Dictionary),
        };

        var mismatchedUtterance = SpeechProsodyBuilder.FromWord(mismatchedSpan);
        Assert.Equal("ヒトケ", FlattenMorae(mismatchedUtterance));
        Assert.Equal("_ヒトケ'", VoicevoxKanaSerializer.Serialize(mismatchedUtterance));
    }

    [Fact]
    public void FromWordMeaning_falls_back_to_reading_when_lexical_pitch_is_partial_and_pitch_accents_missing()
    {
        var meaning = new WordMeaningView("食べてみる", "たべてみる", "動詞", "try eating", "")
        {
            LexicalPitch = new LexicalPitch([new LexicalPitchEntry("食べ", "たべ", [2])]),
        };

        var utterance = SpeechProsodyBuilder.FromWordMeaning(meaning);
        Assert.Equal("タベテミル", FlattenMorae(utterance));
        Assert.Equal("タベテミル'", VoicevoxKanaSerializer.Serialize(utterance));
    }

    [Fact]
    public void FromWordMeaning_ignores_stale_pitch_accents_when_reading_is_overridden()
    {
        var meaning = new WordMeaningView("人気", "ひとけ", "名詞", "signs of life", "", [
            new PitchAccentSummary("人気", "にんき", 0, 0, "[0] LHH"),
        ])
        {
            HasOverriddenReading = true,
        };

        var utterance = SpeechProsodyBuilder.FromWordMeaning(meaning);
        Assert.Equal("_ヒトケ'", VoicevoxKanaSerializer.Serialize(utterance));
    }

    [Fact]
    public void FromPhrase_merges_intra_span_segments_and_avoids_leaking_partial_cross_word_accent()
    {
        // Multi-token word with intra-span PhraseSegments inside FromPhrase must merge instead of splitting.
        var intraSpan = MakeSpanWord([
            MakeToken("心", "ココロ", "ココロ", "名詞", "2", 0),
            MakeToken("を", "ヲ", "オ", "助詞", "*", 1),
        ]) with
        {
            PhraseSegments =
            [
                new AccentualPhraseSegment("心", 0, "こころ",
                    new AccentualPhrasePitch("こころ", [false, true, false], PhraseAccentPosition: 2, PhraseMoraOffset: 0, PhraseMoraCount: 4)),
                new AccentualPhraseSegment("を", 1, "を",
                    new AccentualPhrasePitch("を", [false], PhraseAccentPosition: 2, PhraseMoraOffset: 3, PhraseMoraCount: 4)),
            ],
        };

        var intraPhrase = SpeechProsodyBuilder.FromPhrase([intraSpan], null, null, "心を");
        Assert.Single(intraPhrase.Phrases);
        Assert.Equal("ココ'ロオ", VoicevoxKanaSerializer.Serialize(intraPhrase));

        // Partial slice of a cross-word AP passed to FromPhrase must not leak the larger AP's accent position.
        var secondHalf = new GroupedWord(MakeToken("花", "ハナ", "ハナ", "名詞", "0", 3), DefaultRect)
        {
            PhrasePitch = new AccentualPhrasePitch("はな", [false, false], PhraseAccentPosition: 2, PhraseMoraOffset: 3, PhraseMoraCount: 6),
        }.WithSegment("s1", 1);
        var particle = new GroupedWord(MakeToken("が", "ガ", "ガ", "助詞", "*", 4), DefaultRect)
        {
            PhrasePitch = new AccentualPhrasePitch("が", [false], PhraseAccentPosition: 2, PhraseMoraOffset: 5, PhraseMoraCount: 6),
        }.WithSegment("s1", 2);

        var slicedPhrase = SpeechProsodyBuilder.FromPhrase([secondHalf, particle], null, null, "花が");
        Assert.Equal("ハナガ", FlattenMorae(slicedPhrase));
        Assert.Equal("ハナ'/ガ'", VoicevoxKanaSerializer.Serialize(slicedPhrase));
    }

    [Fact]
    public void FromPhrase_does_not_attach_leading_unaccented_particle_to_previous_word()
    {
        var previousWord = new GroupedWord(MakeToken("山", "ヤマ", "ヤマ", "名詞", "2", 0), DefaultRect);
        var leadingParticleWord = MakeSpanWord([
            MakeToken("は", "ハ", "ワ", "助詞", "*", 1),
            MakeToken("高", "タカ", "タカ", "形容詞", "2", 2),
        ]);

        var utterance = SpeechProsodyBuilder.FromPhrase([previousWord, leadingParticleWord], null, null, "山は高");
        Assert.Equal(3, utterance.Phrases.Count);
        Assert.Equal("ヤマ'/ワ'/タカ'", VoicevoxKanaSerializer.Serialize(utterance));
    }

    [Fact]
    public void Merged_accentual_phrase_preserves_stripped_comma_gap_pause()
    {
        var raw = "読書していたけど、それも";
        var dokusho = new GroupedWord(MakeToken("読書", "ドクショ", "ドクショ", "名詞", "1", 0), DefaultRect)
        {
            PhrasePitch = new AccentualPhrasePitch("どくしょ", [true, false, false], PhraseAccentPosition: 1, PhraseMoraOffset: 0, PhraseMoraCount: 9),
        }.WithSegment("s1", 0);
        var shite = new GroupedWord(MakeToken("して", "シテ", "シテ", "動詞", "0", 2), DefaultRect)
        {
            PhrasePitch = new AccentualPhrasePitch("して", [false, false], PhraseAccentPosition: 1, PhraseMoraOffset: 3, PhraseMoraCount: 9),
        }.WithSegment("s1", 1);
        var itakedo = new GroupedWord(MakeToken("いたけど", "イタケド", "イタケド", "助動詞", "*", 4), DefaultRect)
        {
            PhrasePitch = new AccentualPhrasePitch("いたけど", [false, false, false, false], PhraseAccentPosition: 1, PhraseMoraOffset: 5, PhraseMoraCount: 9),
        }.WithSegment("s1", 2);

        var sore = new GroupedWord(MakeToken("それ", "ソレ", "ソレ", "代名詞", "0", 9), DefaultRect)
        {
            PhrasePitch = new AccentualPhrasePitch("それ", [false, true], PhraseAccentPosition: 0, PhraseMoraOffset: 0, PhraseMoraCount: 3),
        }.WithSegment("s1", 3);
        var mo = new GroupedWord(MakeToken("も", "モ", "モ", "助詞", "*", 11), DefaultRect)
        {
            PhrasePitch = new AccentualPhrasePitch("も", [true], PhraseAccentPosition: 0, PhraseMoraOffset: 2, PhraseMoraCount: 3),
        }.WithSegment("s1", 4);

        var utterance = SpeechProsodyBuilder.FromSentence([dokusho, shite, itakedo, sore, mo], raw);

        Assert.Equal(2, utterance.Phrases.Count);
        Assert.True(utterance.Phrases[0].HasPauseAfter);
        Assert.Equal("ド'_クショ_シテイタケド、ソレモ'", VoicevoxKanaSerializer.Serialize(utterance));
    }

    [Fact]
    public void Merged_accentual_phrase_preserves_stripped_period_gap_pause()
    {
        var raw = "見ている。飯屋の";
        var mite = new GroupedWord(MakeToken("見て", "ミテ", "ミテ", "動詞", "1", 0), DefaultRect)
        {
            PhrasePitch = new AccentualPhrasePitch("みて", [true, false], PhraseAccentPosition: 1, PhraseMoraOffset: 0, PhraseMoraCount: 4),
        }.WithSegment("s1", 0);
        var iru = new GroupedWord(MakeToken("いる", "イル", "イル", "動詞", "0", 2), DefaultRect)
        {
            PhrasePitch = new AccentualPhrasePitch("いる", [false, false], PhraseAccentPosition: 1, PhraseMoraOffset: 2, PhraseMoraCount: 4),
        }.WithSegment("s1", 1);
        var meshiya = new GroupedWord(MakeToken("飯屋", "メシヤ", "メシヤ", "名詞", "2", 5), DefaultRect)
        {
            PhrasePitch = new AccentualPhrasePitch("めしや", [false, true, false], PhraseAccentPosition: 2, PhraseMoraOffset: 0, PhraseMoraCount: 4),
        }.WithSegment("s1", 2);
        var no = new GroupedWord(MakeToken("の", "ノ", "ノ", "助詞", "*", 7), DefaultRect)
        {
            PhrasePitch = new AccentualPhrasePitch("の", [false], PhraseAccentPosition: 2, PhraseMoraOffset: 3, PhraseMoraCount: 4),
        }.WithSegment("s1", 3);

        var utterance = SpeechProsodyBuilder.FromSentence([mite, iru, meshiya, no], raw);

        Assert.Equal(2, utterance.Phrases.Count);
        Assert.True(utterance.Phrases[0].HasPauseAfter);
        Assert.Equal("ミ'テイル、メシ'ヤノ", VoicevoxKanaSerializer.Serialize(utterance));
    }

    [Theory]
    [InlineData("」")]
    [InlineData("「")]
    [InlineData("──")]
    [InlineData("‥")]
    [InlineData("．")]
    [InlineData("\u3000")]
    public void Merged_accentual_phrase_preserves_common_japanese_boundary_gaps(string separator)
    {
        var raw = $"橋が{separator}落ちた";
        var hashi = new GroupedWord(MakeToken("橋", "ハシ", "ハシ", "名詞", "0", 0), DefaultRect)
        {
            PhrasePitch = new AccentualPhrasePitch("はし", [false, true], PhraseAccentPosition: 0, PhraseMoraOffset: 0, PhraseMoraCount: 3),
        }.WithSegment("s1", 0);
        var ga = new GroupedWord(MakeToken("が", "ガ", "ガ", "助詞", "*", 1), DefaultRect)
        {
            PhrasePitch = new AccentualPhrasePitch("が", [true], PhraseAccentPosition: 0, PhraseMoraOffset: 2, PhraseMoraCount: 3),
        }.WithSegment("s1", 1);
        var ochita = new GroupedWord(MakeToken("落ちた", "オチタ", "オチタ", "動詞", "1", 2 + separator.Length), DefaultRect)
            .WithSegment("s1", 2);

        var utterance = SpeechProsodyBuilder.FromSentence([hashi, ga, ochita], raw);

        Assert.Equal(2, utterance.Phrases.Count);
        Assert.True(utterance.Phrases[0].HasPauseAfter, $"Expected pause after gap '{separator}'.");
        Assert.Equal("ハシガ'、オ'_チタ", VoicevoxKanaSerializer.Serialize(utterance));
    }

    [Theory]
    [InlineData("「本当?」")]
    [InlineData("「本当？」")]
    public void Quoted_question_sentence_sets_interrogative_intonation(string raw)
    {
        var hontou = new GroupedWord(MakeToken("本当", "ホントウ", "ホントー", "名詞", "0", 1), DefaultRect)
            .WithSegment("s1", 0);

        var utterance = SpeechProsodyBuilder.FromSentence([hontou], raw);

        var phrase = Assert.Single(utterance.Phrases);
        Assert.True(phrase.IsInterrogative);
        Assert.Equal("ホントオ'？", VoicevoxKanaSerializer.Serialize(utterance));
    }

    [Theory]
    [InlineData("?")]
    [InlineData("？")]
    public void Mid_sentence_question_gap_after_merged_phrase_sets_interrogative_and_pause(string questionMark)
    {
        var raw = $"橋が{questionMark}本当";
        var hashi = new GroupedWord(MakeToken("橋", "ハシ", "ハシ", "名詞", "0", 0), DefaultRect)
        {
            PhrasePitch = new AccentualPhrasePitch("はし", [false, true], PhraseAccentPosition: 0, PhraseMoraOffset: 0, PhraseMoraCount: 3),
        }.WithSegment("s1", 0);
        var ga = new GroupedWord(MakeToken("が", "ガ", "ガ", "助詞", "*", 1), DefaultRect)
        {
            PhrasePitch = new AccentualPhrasePitch("が", [true], PhraseAccentPosition: 0, PhraseMoraOffset: 2, PhraseMoraCount: 3),
        }.WithSegment("s1", 1);
        var hontou = new GroupedWord(MakeToken("本当", "ホントウ", "ホントー", "名詞", "0", 2 + questionMark.Length), DefaultRect)
            .WithSegment("s1", 2);

        var utterance = SpeechProsodyBuilder.FromSentence([hashi, ga, hontou], raw);

        Assert.Equal(2, utterance.Phrases.Count);
        Assert.True(utterance.Phrases[0].IsInterrogative);
        Assert.True(utterance.Phrases[0].HasPauseAfter);
        Assert.Equal("ハシガ'？、ホントオ'", VoicevoxKanaSerializer.Serialize(utterance));
    }

    [Fact]
    public void Word_with_attached_trailing_punctuation_keeps_spoken_morae_and_applies_pause()
    {
        var exclaim = new GroupedWord(MakeToken("あっ！", "アッ", "アッ", "感動詞", "1", 0), DefaultRect)
            .WithSegment("s1", 0);
        var matte = new GroupedWord(MakeToken("待って", "マッテ", "マッテ", "動詞", "1", 3), DefaultRect)
            .WithSegment("s1", 1);

        var utterance = SpeechProsodyBuilder.FromSentence([exclaim, matte], "あっ！待って");

        Assert.Equal(2, utterance.Phrases.Count);
        Assert.True(utterance.Phrases[0].HasPauseAfter);
        Assert.Equal("ア'ッ、マ'ッテ", VoicevoxKanaSerializer.Serialize(utterance));
    }

    [Fact]
    public void FromSentence_with_null_fallbackRawText_preserves_display_text_and_morae()
    {
        var hello = new GroupedWord(MakeToken("こんにちは", "コンニチワ", "コンニチワ", "感動詞", "5", 10), DefaultRect)
            .WithSegment("s1", 0);
        var really = new GroupedWord(MakeToken("本当", "ホントウ", "ホントー", "名詞", "0", 16), DefaultRect)
            .WithSegment("s1", 1);

        var utterance = SpeechProsodyBuilder.FromSentence([hello, really], fallbackRawText: null);

        Assert.Equal("こんにちは本当", utterance.DisplayText);
        Assert.Equal(2, utterance.Phrases.Count);
        Assert.Equal("コンニチワ'/ホントオ'", VoicevoxKanaSerializer.Serialize(utterance));
    }
}
