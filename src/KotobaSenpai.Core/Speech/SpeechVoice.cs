namespace KotobaSenpai.Core.Speech;

public enum SpeechVoiceGender
{
    Female,
    Male,
}

/// <summary>One bundled VOICEVOX Nemo voice style.</summary>
public sealed record SpeechVoice(
    int StyleId,
    string Code,
    string SpeakerName,
    string VoiceActorName,
    SpeechVoiceGender Gender)
{
    /// <summary>Required VOICEVOX Nemo attribution string for this voice.</summary>
    public string Attribution => $"VOICEVOX Nemo:{VoiceActorName}";
}

/// <summary>Complete catalog of the 9 VOICEVOX Nemo voices in official metas.json order.</summary>
public static class SpeechVoiceCatalog
{
    public const int DefaultStyleId = 10005;

    public static IReadOnlyList<SpeechVoice> All { get; } =
    [
        new(10005, "female1", "女声1", "亜咲比 凛", SpeechVoiceGender.Female),
        new(10007, "female2", "女声2", "透川ナナ", SpeechVoiceGender.Female),
        new(10004, "female3", "女声3", "ゆう", SpeechVoiceGender.Female),
        new(10003, "female4", "女声4", "ぬっぴぃ", SpeechVoiceGender.Female),
        new(10008, "female5", "女声5", "たけだまり", SpeechVoiceGender.Female),
        new(10006, "female6", "女声6", "藤田昌代", SpeechVoiceGender.Female),
        new(10001, "male1", "男声1", "レナード・ジン", SpeechVoiceGender.Male),
        new(10000, "male2", "男声2", "かちょゴリラ", SpeechVoiceGender.Male),
        new(10002, "male3", "男声3", "待ち人", SpeechVoiceGender.Male),
    ];

    public static bool IsSupportedStyleId(int styleId)
        => FindByStyleId(styleId) is not null;

    public static SpeechVoice? FindByStyleId(int styleId)
    {
        for (var i = 0; i < All.Count; i++)
        {
            if (All[i].StyleId == styleId)
                return All[i];
        }
        return null;
    }

    public static SpeechVoice ResolveOrDefault(int styleId)
        => FindByStyleId(styleId) ?? All[0];
}
