using System.Net;

namespace KotobaSenpai.Core.Anki;

/// <summary>Builds AnkiConnect note payloads from a word draft and the configured field mapping.</summary>
public static class AnkiNotePayloadBuilder
{
    public static AnkiNotePayload Build(
        AnkiCardDraft draft,
        AnkiConnectConfiguration configuration,
        string? storedScreenshotFileName = null,
        string? storedWordAudioFileName = null,
        string? storedSentenceAudioFileName = null)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentNullException.ThrowIfNull(configuration);

        var fields = new Dictionary<string, string>(StringComparer.Ordinal);

        AppendField(fields, configuration.WordField, EscapeHtml(draft.Word));
        AppendField(fields, configuration.ReadingField, EscapeHtml(draft.Reading));
        AppendField(fields, configuration.PitchField, EscapeHtml(draft.PitchAccent));
        AppendField(fields, configuration.SentenceField, FormatMultilineHtml(draft.Sentence));
        AppendField(fields, configuration.MeaningField, FormatMultilineHtml(draft.Meaning));

        if (!string.IsNullOrWhiteSpace(storedScreenshotFileName)
            && !string.IsNullOrWhiteSpace(configuration.ScreenshotField))
        {
            var imgTag = $"<img src=\"{WebUtility.HtmlEncode(storedScreenshotFileName.Trim())}\">";
            AppendField(fields, configuration.ScreenshotField, imgTag);
        }

        AppendField(fields, configuration.WordAudioField, FormatSoundTag(storedWordAudioFileName));
        AppendField(fields, configuration.SentenceAudioField, FormatSoundTag(storedSentenceAudioFileName));

        var tags = new List<string>(configuration.ParsedTags);
        if (draft.ExtraTags is not null)
        {
            foreach (var tag in draft.ExtraTags)
            {
                if (!string.IsNullOrWhiteSpace(tag)
                    && !tags.Contains(tag.Trim(), StringComparer.OrdinalIgnoreCase))
                {
                    tags.Add(tag.Trim());
                }
            }
        }

        return new AnkiNotePayload(
            configuration.DeckName.Trim(),
            configuration.ModelName.Trim(),
            fields,
            tags,
            AllowDuplicate: false);
    }

    private static string FormatSoundTag(string? storedFileName)
    {
        if (string.IsNullOrWhiteSpace(storedFileName))
            return string.Empty;

        var sanitized = storedFileName.Trim()
            .Replace("[", string.Empty, StringComparison.Ordinal)
            .Replace("]", string.Empty, StringComparison.Ordinal)
            .Replace("<", string.Empty, StringComparison.Ordinal)
            .Replace(">", string.Empty, StringComparison.Ordinal)
            .Replace("\r", string.Empty, StringComparison.Ordinal)
            .Replace("\n", string.Empty, StringComparison.Ordinal);
        return string.IsNullOrEmpty(sanitized) ? string.Empty : $"[sound:{sanitized}]";
    }

    private static void AppendField(IDictionary<string, string> fields, string fieldName, string value)
    {
        var key = fieldName.Trim();
        if (string.IsNullOrEmpty(key) || string.IsNullOrEmpty(value))
            return;

        if (fields.TryGetValue(key, out var existing))
            fields[key] = string.IsNullOrEmpty(existing) ? value : $"{existing}<br>{value}";
        else
            fields[key] = value;
    }

    private static string EscapeHtml(string? value)
        => string.IsNullOrWhiteSpace(value) ? string.Empty : WebUtility.HtmlEncode(value.Trim());

    private static string FormatMultilineHtml(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return string.Empty;

        var encoded = WebUtility.HtmlEncode(value.Trim());
        return encoded
            .Replace("\r\n", "<br>", StringComparison.Ordinal)
            .Replace("\n", "<br>", StringComparison.Ordinal)
            .Replace("\r", "<br>", StringComparison.Ordinal);
    }
}
