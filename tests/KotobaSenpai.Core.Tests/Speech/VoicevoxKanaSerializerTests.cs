using KotobaSenpai.Core.Speech;

namespace KotobaSenpai.Core.Tests.Speech;

public sealed class VoicevoxKanaSerializerTests
{
    [Fact]
    public void Serializes_heiban_accent_at_end_and_downstep_after_target_mora()
    {
        var heiban = new SpeechUtterance("さくら", [new([new("サ"), new("ク"), new("ラ")], 0)]);
        var atamadaka = new SpeechUtterance("あめ", [new([new("ア"), new("メ")], 1)]);
        var nakadaka = new SpeechUtterance("たまご", [new([new("タ"), new("マ"), new("ゴ")], 2)]);

        Assert.Equal("サクラ'", VoicevoxKanaSerializer.Serialize(heiban));
        Assert.Equal("ア'メ", VoicevoxKanaSerializer.Serialize(atamadaka));
        Assert.Equal("タマ'ゴ", VoicevoxKanaSerializer.Serialize(nakadaka));
    }

    [Fact]
    public void Expands_prolonged_mark_and_normalizes_legacy_kana()
    {
        var utterance = new SpeechUtterance("とうきょう", [
            new([new("ト"), new("ー"), new("キョ"), new("ー"), new("ヲ"), new("ヂ"), new("ヅ")], 0),
        ]);

        Assert.Equal("トオキョオオジズ'", VoicevoxKanaSerializer.Serialize(utterance));
    }

    [Fact]
    public void Never_emits_unvoice_marker_before_geminate_or_nasal()
    {
        var utterance = new SpeechUtterance("test", [
            new([new("テ", true), new("ッ", true), new("ン", true), new("ス", true)], 1),
        ]);

        Assert.Equal("_テ'ッン_ス", VoicevoxKanaSerializer.Serialize(utterance));
    }

    [Fact]
    public void Places_interrogative_mark_after_accent_at_phrase_end_and_uses_fullwidth_pause()
    {
        var utterance = new SpeechUtterance("え、ほんとう？", [
            new([new("エ")], 1, HasPauseAfter: true),
            new([new("ホ"), new("ン"), new("ト"), new("ー")], 0, IsInterrogative: true),
        ]);

        Assert.Equal("エ'、ホントオ'？", VoicevoxKanaSerializer.Serialize(utterance));
    }

    [Fact]
    public void Empty_and_leading_prolonged_mark_only_serialize_to_empty()
    {
        Assert.Equal(string.Empty, VoicevoxKanaSerializer.Serialize(SpeechUtterance.Empty));
        var onlyDash = new SpeechUtterance("ー", [new([new("ー")], 0)]);
        Assert.Equal(string.Empty, VoicevoxKanaSerializer.Serialize(onlyDash));
    }
}
