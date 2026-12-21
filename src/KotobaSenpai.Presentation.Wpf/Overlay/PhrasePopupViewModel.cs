using KotobaSenpai.Core.Japanese;
using KotobaSenpai.Core.Localization;
using KotobaSenpai.Core.PhraseAnalysis;

namespace KotobaSenpai.Presentation.Wpf.Overlay;

/// <summary>A complete, read-only presentation snapshot for one popup display.</summary>
internal sealed class PhrasePopupViewModel
{
    private PhrasePopupViewModel() { }
    private IStringLocalizer? Localizer { get; init; }

    public SentenceTranslation? Sentence { get; private init; }
    public string OriginalText => Sentence?.SourceText ?? "";
    public string TranslationText => Sentence?.Translation ?? (Sentence is { Requested: false }
        ? Localizer?.Get("SentenceTranslation_NextRecognition") ?? "A sentence translation will be generated on the next recognition."
        : Localizer?.Get("SentenceTranslation_Unavailable") ?? "No sentence translation is available. Run recognition again to retry.");
    public string TranslationShowLabel => Localizer?.Get("SentenceTranslation_Show") ?? "Show sentence translation";
    public string TranslationHideLabel => Localizer?.Get("SentenceTranslation_Hide") ?? "Hide sentence translation";
    public string OriginalLabel => Localizer?.Get("SentenceTranslation_Original") ?? "Original";
    public string TranslationLabel => Localizer?.Get("SentenceTranslation_Reference") ?? "AI reference translation";

    public string Heading { get; private init; } = "";
    public string Reading { get; private init; } = "";
    public string Romanization { get; private init; } = "";
    public string Pronunciation => PronunciationText(Reading, Romanization);
    public string PitchMarker { get; private init; } = "";
    public string Pos { get; private init; } = "";
    public string Pitch { get; private init; } = "";
    public string Meaning { get; private init; } = "";
    public string Grammar { get; private init; } = "";
    public string NoMeaningHint { get; private init; } = "";
    public string MeaningLabel { get; private init; } = "Meaning";
    public string GrammarLabel { get; private init; } = "Grammar";
    public string WordsLabel { get; private init; } = "Words";
    public IReadOnlyList<PhrasePopupWordViewModel> Words { get; private init; } = Array.Empty<PhrasePopupWordViewModel>();

    public static PhrasePopupViewModel ForPhrase(
        string label, string meaning, string grammar,
        IReadOnlyList<WordMeaningView>? memberMeanings = null, IStringLocalizer? localizer = null, string reading = "",
        SentenceTranslation? sentence = null)
    {
        var hiragana = Kana.ToHiragana(reading);
        return new()
        {
            Heading = label,
            Sentence = sentence,
            Localizer = localizer,
            Reading = hiragana,
            Romanization = Kana.ToRomaji(hiragana),
            Meaning = meaning,
            Grammar = grammar,
            MeaningLabel = localizer?.Get("Llm.WordMeaningLabel") ?? "Meaning",
            GrammarLabel = localizer?.Get("Llm.GrammarLabel") ?? "Grammar",
            WordsLabel = localizer?.Get("Llm.WordsLabel") ?? "Words",
            Words = Array.AsReadOnly((memberMeanings ?? Array.Empty<WordMeaningView>())
                .Select(word => CreateWord(word, localizer)).ToArray()),
        };
    }

    public static PhrasePopupViewModel ForWord(
        WordMeaningView word, IStringLocalizer? localizer = null, bool showMeaning = true, SentenceTranslation? sentence = null)
    {
        var memberWords = BuildCorrectedMemberWords(word, localizer);
        var showAsComponentWords = memberWords.Length > 1
            || (memberWords.Length == 1 && !string.Equals(memberWords[0].Headword, word.Headword, StringComparison.Ordinal));
        var entry = CreateWord(word, localizer);
        return new()
        {
            Heading = entry.Headword,
            Sentence = sentence,
            Localizer = localizer,
            Reading = entry.Reading,
            Romanization = entry.Romanization,
            PitchMarker = showAsComponentWords ? "" : entry.PitchMarker,
            Pos = showMeaning ? entry.Pos : "",
            Pitch = showAsComponentWords ? "" : entry.Pitch,
            Meaning = showMeaning ? word.Meaning : "",
            Grammar = showMeaning ? word.Grammar : "",
            MeaningLabel = localizer?.Get("Llm.WordMeaningLabel") ?? "Meaning",
            GrammarLabel = localizer?.Get("Llm.GrammarLabel") ?? "Grammar",
            WordsLabel = localizer?.Get("Llm.WordsLabel") ?? "Words",
            Words = showAsComponentWords ? Array.AsReadOnly(memberWords) : Array.Empty<PhrasePopupWordViewModel>(),
            NoMeaningHint = showMeaning ? "" : localizer?.Get("Llm.WordNoMeaning") ?? "no meaning",
        };
    }

    internal static string PronunciationText(string reading, string romanization)
        => string.IsNullOrEmpty(reading) || reading.Equals(romanization, StringComparison.Ordinal)
            ? reading : $"{reading}  |  {romanization}";

    private static PhrasePopupWordViewModel CreateWord(WordMeaningView word, IStringLocalizer? localizer)
    {
        var reading = Kana.ToHiragana(word.Reading);
        var pitchLabel = localizer?.Get("Llm.WordPitchLabel") ?? "Pitch";
        var lexicalPitch = word.EffectiveLexicalPitch;
        if (lexicalPitch.IsEmpty)
        {
            return new(
                word.Headword,
                reading,
                Kana.ToRomaji(reading),
                string.Empty,
                localizer?.Get("Llm.WordPitchUnknown") ?? "pitch unknown",
                word.Pos,
                word.Meaning);
        }

        var markers = new List<string>(lexicalPitch.Entries.Count);
        var contours = new List<string>(lexicalPitch.Entries.Count);
        foreach (var entry in lexicalPitch.Entries)
        {
            var patterns = entry.CreatePatterns();
            if (patterns.Count == 0)
                continue;
            markers.Add(CircledNumber(patterns[0].AccentPosition));
            contours.Add(string.Join(" / ", patterns.Select(ContourText)));
        }

        var pitchText = contours.Count == 0
            ? localizer?.Get("Llm.WordPitchUnknown") ?? "pitch unknown"
            : $"{pitchLabel} {string.Join(" | ", contours)}";
        return new(word.Headword, reading, Kana.ToRomaji(reading), string.Concat(markers), pitchText, word.Pos, word.Meaning);
    }

    private static PhrasePopupWordViewModel[] BuildCorrectedMemberWords(WordMeaningView word, IStringLocalizer? localizer)
    {
        var lexicalPitch = word.EffectiveLexicalPitch;
        if (!lexicalPitch.ShowComponentsWhenDistinct || lexicalPitch.IsEmpty)
            return [];

        var pitchLabel = localizer?.Get("Llm.WordPitchLabel") ?? "Pitch";
        var members = new List<PhrasePopupWordViewModel>(lexicalPitch.Entries.Count);
        foreach (var entry in lexicalPitch.Entries)
        {
            var patterns = entry.CreatePatterns();
            if (patterns.Count == 0)
                continue;
            var entryReading = Kana.ToHiragana(entry.Reading);
            members.Add(new PhrasePopupWordViewModel(
                entry.Surface,
                entryReading,
                Kana.ToRomaji(entryReading),
                CircledNumber(patterns[0].AccentPosition),
                $"{pitchLabel} {string.Join(" / ", patterns.Select(ContourText))}",
                "",
                ""));
        }
        return members.ToArray();
    }

    private static string ContourText(PitchAccentPattern pattern)
        => pattern.Notation[(pattern.Notation.IndexOf(']') + 2)..];

    private static string CircledNumber(int position) => position switch
    {
        0 => "⓪",
        >= 1 and <= 20 => char.ConvertFromUtf32(0x2460 + position - 1),
        >= 21 and <= 35 => char.ConvertFromUtf32(0x3251 + position - 21),
        >= 36 and <= 50 => char.ConvertFromUtf32(0x32B1 + position - 36),
        _ => $"({position})",
    };
}

internal sealed record PhrasePopupWordViewModel(
    string Headword, string Reading, string Romanization, string PitchMarker, string Pitch, string Pos, string Meaning)
{
    public string Pronunciation => PhrasePopupViewModel.PronunciationText(Reading, Romanization);
}
