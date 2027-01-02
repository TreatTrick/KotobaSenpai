namespace KotobaSenpai.Core.Anki;

/// <summary>Setting keys persisted through <see cref="KotobaSenpai.Core.Settings.ISettingsService"/> for AnkiConnect.</summary>
public static class AnkiConnectSettingsKeys
{
    public const string Enabled = "AnkiConnect.Enabled";
    public const string EndpointUrl = "AnkiConnect.EndpointUrl";
    public const string ApiKey = "AnkiConnect.ApiKey";
    public const string DeckName = "AnkiConnect.DeckName";
    public const string ModelName = "AnkiConnect.ModelName";
    public const string WordField = "AnkiConnect.WordField";
    public const string ReadingField = "AnkiConnect.ReadingField";
    public const string PitchField = "AnkiConnect.PitchField";
    public const string SentenceField = "AnkiConnect.SentenceField";
    public const string MeaningField = "AnkiConnect.MeaningField";
    public const string ScreenshotField = "AnkiConnect.ScreenshotField";
    public const string IncludeScreenshot = "AnkiConnect.IncludeScreenshot";
    public const string ScreenshotQuality = "AnkiConnect.ScreenshotQuality";
    public const string WordAudioField = "AnkiConnect.WordAudioField";
    public const string SentenceAudioField = "AnkiConnect.SentenceAudioField";
    public const string Tags = "AnkiConnect.Tags";

    public static readonly IReadOnlyList<string> All =
    [
        Enabled,
        EndpointUrl,
        ApiKey,
        DeckName,
        ModelName,
        WordField,
        ReadingField,
        PitchField,
        SentenceField,
        MeaningField,
        ScreenshotField,
        IncludeScreenshot,
        ScreenshotQuality,
        WordAudioField,
        SentenceAudioField,
        Tags,
    ];
}
