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
}
