using KotobaSenpai.Core.Settings;

namespace KotobaSenpai.Core.Anki;

/// <summary>AnkiConnect endpoint target used for health checks, schema queries, and note creation.</summary>
public sealed record AnkiConnectEndpoint(string Url, string ApiKey = "")
{
    public static AnkiConnectEndpoint Default { get; } = new(AnkiConnectConfiguration.DefaultEndpointUrl);
}

/// <summary>Immutable snapshot of user AnkiConnect configuration and field mappings.</summary>
public sealed record AnkiConnectConfiguration
{
    public const string DefaultEndpointUrl = "http://127.0.0.1:8765";
    public const string DefaultTags = "KotobaSenpai";
    public const string AddOnCode = "2055492159";
    public const string OfficialDownloadUrl = "https://apps.ankiweb.net/";
    public const int ProtocolVersion = 6;

    public bool Enabled { get; init; }
    public string EndpointUrl { get; init; } = DefaultEndpointUrl;
    public string ApiKey { get; init; } = string.Empty;
    public string DeckName { get; init; } = string.Empty;
    public string ModelName { get; init; } = string.Empty;
    public string WordField { get; init; } = string.Empty;
    public string ReadingField { get; init; } = string.Empty;
    public string PitchField { get; init; } = string.Empty;
    public string SentenceField { get; init; } = string.Empty;
    public string MeaningField { get; init; } = string.Empty;
    public string ScreenshotField { get; init; } = string.Empty;
    public bool IncludeScreenshot { get; init; } = true;
    public AnkiScreenshotQuality ScreenshotQuality { get; init; } = AnkiScreenshotQuality.Balanced720p;
    public string WordAudioField { get; init; } = string.Empty;
    public string SentenceAudioField { get; init; } = string.Empty;
    public string Tags { get; init; } = DefaultTags;

    public AnkiConnectEndpoint Endpoint => new(
        string.IsNullOrWhiteSpace(EndpointUrl) ? DefaultEndpointUrl : EndpointUrl.Trim(),
        ApiKey.Trim());

    public bool HasAnyFieldMapping =>
        !string.IsNullOrWhiteSpace(WordField)
        || !string.IsNullOrWhiteSpace(ReadingField)
        || !string.IsNullOrWhiteSpace(PitchField)
        || !string.IsNullOrWhiteSpace(SentenceField)
        || !string.IsNullOrWhiteSpace(MeaningField)
        || !string.IsNullOrWhiteSpace(ScreenshotField)
        || !string.IsNullOrWhiteSpace(WordAudioField)
        || !string.IsNullOrWhiteSpace(SentenceAudioField);

    public IReadOnlyList<string> ParsedTags => ParseTags(Tags);

    public static IReadOnlyList<string> ParseTags(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return [];

        return raw
            .Split([',', ';', ' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public static bool TryValidateEndpointUrl(string? raw, out string normalizedUrl)
    {
        normalizedUrl = string.Empty;
        var candidate = string.IsNullOrWhiteSpace(raw) ? DefaultEndpointUrl : raw.Trim();
        if (!Uri.TryCreate(candidate, UriKind.Absolute, out var uri))
            return false;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            return false;

        normalizedUrl = candidate;
        return true;
    }

    public static AnkiConnectConfiguration Read(ISettingsService settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var snapshot = settings.GetSnapshot(AnkiConnectSettingsKeys.All);

        string Get(string key) => snapshot.TryGetValue(key, out var value) && value is not null ? value : string.Empty;

        var enabled = bool.TryParse(Get(AnkiConnectSettingsKeys.Enabled), out var parsedEnabled) && parsedEnabled;
        var includeScreenshot = !bool.TryParse(Get(AnkiConnectSettingsKeys.IncludeScreenshot), out var parsedInclude)
            || parsedInclude;
        var endpointUrl = Get(AnkiConnectSettingsKeys.EndpointUrl);
        var tags = snapshot.TryGetValue(AnkiConnectSettingsKeys.Tags, out var rawTags) && rawTags is not null
            ? rawTags
            : DefaultTags;

        return new AnkiConnectConfiguration
        {
            Enabled = enabled,
            EndpointUrl = string.IsNullOrWhiteSpace(endpointUrl) ? DefaultEndpointUrl : endpointUrl.Trim(),
            ApiKey = Get(AnkiConnectSettingsKeys.ApiKey),
            DeckName = Get(AnkiConnectSettingsKeys.DeckName).Trim(),
            ModelName = Get(AnkiConnectSettingsKeys.ModelName).Trim(),
            WordField = Get(AnkiConnectSettingsKeys.WordField).Trim(),
            ReadingField = Get(AnkiConnectSettingsKeys.ReadingField).Trim(),
            PitchField = Get(AnkiConnectSettingsKeys.PitchField).Trim(),
            SentenceField = Get(AnkiConnectSettingsKeys.SentenceField).Trim(),
            MeaningField = Get(AnkiConnectSettingsKeys.MeaningField).Trim(),
            ScreenshotField = Get(AnkiConnectSettingsKeys.ScreenshotField).Trim(),
            IncludeScreenshot = includeScreenshot,
            ScreenshotQuality = AnkiScreenshotQualityProfile.Parse(Get(AnkiConnectSettingsKeys.ScreenshotQuality)),
            WordAudioField = Get(AnkiConnectSettingsKeys.WordAudioField).Trim(),
            SentenceAudioField = Get(AnkiConnectSettingsKeys.SentenceAudioField).Trim(),
            Tags = tags.Trim(),
        };
    }

    public void Save(ISettingsService settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var changes = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            [AnkiConnectSettingsKeys.Enabled] = Enabled ? "true" : "false",
            [AnkiConnectSettingsKeys.EndpointUrl] = string.IsNullOrWhiteSpace(EndpointUrl) ? DefaultEndpointUrl : EndpointUrl.Trim(),
            [AnkiConnectSettingsKeys.ApiKey] = string.IsNullOrWhiteSpace(ApiKey) ? null : ApiKey.Trim(),
            [AnkiConnectSettingsKeys.DeckName] = DeckName.Trim(),
            [AnkiConnectSettingsKeys.ModelName] = ModelName.Trim(),
            [AnkiConnectSettingsKeys.WordField] = WordField.Trim(),
            [AnkiConnectSettingsKeys.ReadingField] = ReadingField.Trim(),
            [AnkiConnectSettingsKeys.PitchField] = PitchField.Trim(),
            [AnkiConnectSettingsKeys.SentenceField] = SentenceField.Trim(),
            [AnkiConnectSettingsKeys.MeaningField] = MeaningField.Trim(),
            [AnkiConnectSettingsKeys.ScreenshotField] = ScreenshotField.Trim(),
            [AnkiConnectSettingsKeys.IncludeScreenshot] = IncludeScreenshot ? "true" : "false",
            [AnkiConnectSettingsKeys.ScreenshotQuality] = AnkiScreenshotQualityProfile.ToSettingValue(ScreenshotQuality),
            [AnkiConnectSettingsKeys.WordAudioField] = WordAudioField.Trim(),
            [AnkiConnectSettingsKeys.SentenceAudioField] = SentenceAudioField.Trim(),
            [AnkiConnectSettingsKeys.Tags] = Tags.Trim(),
        };

        settings.TryUpdate(new Dictionary<string, string?>(), changes);
    }
}
