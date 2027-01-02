using KotobaSenpai.Core.Anki;
using KotobaSenpai.Core.Japanese;
using KotobaSenpai.Core.Localization;
using KotobaSenpai.Core.PhraseAnalysis;
using KotobaSenpai.Core.Speech;

namespace KotobaSenpai.Presentation.Wpf.Overlay;

/// <summary>A complete, read-only presentation snapshot for one popup display.</summary>
internal sealed class PhrasePopupViewModel
{
    private PhrasePopupViewModel() { }
    private IStringLocalizer? Localizer { get; init; }

    public SentenceTranslation? Sentence { get; private init; }
    public SpeechUtterance? SentenceUtterance { get; private init; }
    public SpeechUtterance? HeadingUtterance { get; private init; }
    public bool IsSpeechAvailable { get; private init; }
    public bool CanNavigateToSpeechSettings => !IsSpeechAvailable;
    public string SpeakTooltip => IsSpeechAvailable
        ? Localizer?.Get("Speech_SpeakTooltip") ?? "Play pronunciation"
        : Localizer?.Get("Speech_UnavailableTooltip") ?? "Voice pack not installed. Click to download in Settings.";
    public bool CanSpeakSentence => IsSpeechAvailable && SentenceUtterance is { HasContent: true };
    public bool CanSpeakHeading => IsSpeechAvailable && HeadingUtterance is { HasContent: true };
    public bool IsSentenceSpeakerInteractive => CanSpeakSentence || CanNavigateToSpeechSettings;
    public bool IsHeadingSpeakerInteractive => CanSpeakHeading || CanNavigateToSpeechSettings;
    public bool IsAnkiEnabled { get; private init; }
    public bool CanAddToAnki => IsAnkiEnabled && !string.IsNullOrWhiteSpace(Heading);
    public string AddToAnkiLabel => BuildAddToAnkiLabel(Localizer);
    public string AddToAnkiTooltip => BuildAddToAnkiTooltip(Localizer, IsAnkiEnabled);

    public string OriginalText => Sentence?.SourceText ?? "";
    public string TranslationText => Sentence?.Translation ?? (Sentence?.State == SentenceTranslationState.Pending
        ? string.Empty
        : Sentence?.State == SentenceTranslationState.LlmUnavailable
            ? Localizer?.Get("SentenceTranslation_LlmUnavailable") ?? "Enable cloud AI in Settings to translate full sentences."
            : Sentence is { Requested: false }
                ? Localizer?.Get("SentenceTranslation_NextRecognition") ?? "A sentence translation will be generated on the next recognition."
                : Localizer?.Get("SentenceTranslation_Unavailable") ?? "No sentence translation is available. Run recognition again to retry.");
    public string TranslationShowLabel => Localizer?.Get("SentenceTranslation_Show") ?? "Show sentence translation";
    public string TranslationHideLabel => Localizer?.Get("SentenceTranslation_Hide") ?? "Hide sentence translation";
    public string ReadSentenceLabel => Localizer?.Get("Speech_ReadSentence") ?? "Read sentence";
    public string OriginalLabel => Localizer?.Get("SentenceTranslation_Original") ?? "Original";
    public string TranslationLabel => Localizer?.Get("SentenceTranslation_Reference") ?? "AI reference translation";

    public string Heading { get; private init; } = "";
    public string Reading { get; private init; } = "";
    public string Romanization { get; private init; } = "";
    public string Pronunciation => PronunciationText(Reading, Romanization);
    public string PitchMarker { get; private init; } = "";
    public string Pos { get; private init; } = "";
    public string Pitch { get; private init; } = "";
    public bool HasKnownPitch { get; private init; }
    public string ExportPitchAccent { get; private init; } = "";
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
        SentenceTranslation? sentence = null,
        SpeechUtterance? headingUtterance = null,
        SpeechUtterance? sentenceUtterance = null,
        IReadOnlyList<SpeechUtterance?>? memberUtterances = null,
        bool isSpeechAvailable = false,
        bool isAnkiEnabled = false)
    {
        var hiragana = Kana.ToHiragana(reading);
        var speakTooltip = BuildSpeakTooltip(localizer, isSpeechAvailable);
        var addToAnkiLabel = BuildAddToAnkiLabel(localizer);
        var addToAnkiTooltip = BuildAddToAnkiTooltip(localizer, isAnkiEnabled);
        var members = memberMeanings ?? Array.Empty<WordMeaningView>();
        var wordModels = new PhrasePopupWordViewModel[members.Count];
        for (var i = 0; i < members.Count; i++)
        {
            var utterance = memberUtterances is not null && i < memberUtterances.Count && memberUtterances[i] is { HasContent: true } supplied
                ? supplied
                : SpeechProsodyBuilder.FromWordMeaning(members[i]);
            wordModels[i] = CreateWord(members[i], localizer, utterance, isSpeechAvailable, speakTooltip, isAnkiEnabled, addToAnkiLabel, addToAnkiTooltip);
        }

        var resolvedHeadingUtterance = headingUtterance is { HasContent: true }
            ? headingUtterance
            : SpeechProsodyBuilder.FromPhrase([], memberMeanings, reading, label);
        var exportPitch = string.Join(" | ", members
            .Select(member => member.EffectiveLexicalPitch.FormatNotation())
            .Where(text => text.Length > 0));

        return new()
        {
            Heading = label,
            Sentence = sentence,
            SentenceUtterance = sentenceUtterance,
            HeadingUtterance = resolvedHeadingUtterance,
            IsSpeechAvailable = isSpeechAvailable,
            IsAnkiEnabled = isAnkiEnabled,
            Localizer = localizer,
            Reading = hiragana,
            Romanization = Kana.ToRomaji(hiragana),
            ExportPitchAccent = exportPitch,
            Meaning = meaning,
            Grammar = grammar,
            MeaningLabel = localizer?.Get("Llm.WordMeaningLabel") ?? "Meaning",
            GrammarLabel = localizer?.Get("Llm.GrammarLabel") ?? "Grammar",
            WordsLabel = localizer?.Get("Llm.WordsLabel") ?? "Words",
            Words = Array.AsReadOnly(wordModels),
        };
    }

    public static PhrasePopupViewModel ForWord(
        WordMeaningView word, IStringLocalizer? localizer = null, bool showMeaning = true, SentenceTranslation? sentence = null,
        SpeechUtterance? headingUtterance = null,
        SpeechUtterance? sentenceUtterance = null,
        bool isSpeechAvailable = false,
        bool isAnkiEnabled = false)
    {
        var speakTooltip = BuildSpeakTooltip(localizer, isSpeechAvailable);
        var addToAnkiLabel = BuildAddToAnkiLabel(localizer);
        var addToAnkiTooltip = BuildAddToAnkiTooltip(localizer, isAnkiEnabled);
        var memberWords = BuildCorrectedMemberWords(word, localizer, isSpeechAvailable, speakTooltip, isAnkiEnabled, addToAnkiLabel, addToAnkiTooltip);
        var showAsComponentWords = memberWords.Length > 1
            || (memberWords.Length == 1 && !string.Equals(memberWords[0].Headword, word.Headword, StringComparison.Ordinal));
        var resolvedHeadingUtterance = headingUtterance is { HasContent: true }
            ? headingUtterance
            : SpeechProsodyBuilder.FromWordMeaning(word);
        var entry = CreateWord(word, localizer, resolvedHeadingUtterance, isSpeechAvailable, speakTooltip, isAnkiEnabled, addToAnkiLabel, addToAnkiTooltip);
        var exportPitch = word.EffectiveLexicalPitch.FormatNotation();
        return new()
        {
            Heading = entry.Headword,
            Sentence = sentence,
            SentenceUtterance = sentenceUtterance,
            HeadingUtterance = resolvedHeadingUtterance,
            IsSpeechAvailable = isSpeechAvailable,
            IsAnkiEnabled = isAnkiEnabled,
            Localizer = localizer,
            Reading = entry.Reading,
            Romanization = entry.Romanization,
            PitchMarker = showAsComponentWords ? "" : entry.PitchMarker,
            Pos = showMeaning ? entry.Pos : "",
            Pitch = showAsComponentWords ? "" : entry.Pitch,
            HasKnownPitch = !showAsComponentWords && entry.HasKnownPitch,
            ExportPitchAccent = exportPitch,
            Meaning = showMeaning ? word.Meaning : "",
            Grammar = showMeaning ? word.Grammar : "",
            MeaningLabel = localizer?.Get("Llm.WordMeaningLabel") ?? "Meaning",
            GrammarLabel = localizer?.Get("Llm.GrammarLabel") ?? "Grammar",
            WordsLabel = localizer?.Get("Llm.WordsLabel") ?? "Words",
            Words = showAsComponentWords ? Array.AsReadOnly(memberWords) : Array.Empty<PhrasePopupWordViewModel>(),
            NoMeaningHint = showMeaning ? "" : localizer?.Get("Llm.WordNoMeaning") ?? "no meaning",
        };
    }

    public PhrasePopupViewModel WithSpeechAvailability(bool isAvailable)
    {
        if (IsSpeechAvailable == isAvailable)
            return this;

        var speakTooltip = BuildSpeakTooltip(Localizer, isAvailable);
        return new()
        {
            Localizer = Localizer,
            Sentence = Sentence,
            SentenceUtterance = SentenceUtterance,
            HeadingUtterance = HeadingUtterance,
            IsSpeechAvailable = isAvailable,
            IsAnkiEnabled = IsAnkiEnabled,
            Heading = Heading,
            Reading = Reading,
            Romanization = Romanization,
            PitchMarker = PitchMarker,
            Pos = Pos,
            Pitch = Pitch,
            HasKnownPitch = HasKnownPitch,
            ExportPitchAccent = ExportPitchAccent,
            Meaning = Meaning,
            Grammar = Grammar,
            NoMeaningHint = NoMeaningHint,
            MeaningLabel = MeaningLabel,
            GrammarLabel = GrammarLabel,
            WordsLabel = WordsLabel,
            Words = Array.AsReadOnly(Words
                .Select(word => word with
                {
                    CanSpeak = isAvailable && word.Utterance is { HasContent: true },
                    CanNavigateToSpeechSettings = !isAvailable,
                    SpeakTooltip = speakTooltip,
                })
                .ToArray()),
        };
    }

    public PhrasePopupViewModel WithAnkiEnabled(bool isEnabled)
    {
        if (IsAnkiEnabled == isEnabled)
            return this;

        var addToAnkiTooltip = BuildAddToAnkiTooltip(Localizer, isEnabled);
        return new()
        {
            Localizer = Localizer,
            Sentence = Sentence,
            SentenceUtterance = SentenceUtterance,
            HeadingUtterance = HeadingUtterance,
            IsSpeechAvailable = IsSpeechAvailable,
            IsAnkiEnabled = isEnabled,
            Heading = Heading,
            Reading = Reading,
            Romanization = Romanization,
            PitchMarker = PitchMarker,
            Pos = Pos,
            Pitch = Pitch,
            HasKnownPitch = HasKnownPitch,
            ExportPitchAccent = ExportPitchAccent,
            Meaning = Meaning,
            Grammar = Grammar,
            NoMeaningHint = NoMeaningHint,
            MeaningLabel = MeaningLabel,
            GrammarLabel = GrammarLabel,
            WordsLabel = WordsLabel,
            Words = Array.AsReadOnly(Words
                .Select(word => word with
                {
                    IsAnkiEnabled = isEnabled,
                    AddToAnkiTooltip = addToAnkiTooltip,
                })
                .ToArray()),
        };
    }

    public AnkiCardDraft BuildAnkiCardDraft()
        => new(
            Word: Heading,
            Reading: Reading,
            PitchAccent: ExportPitchAccent,
            Sentence: OriginalText,
            Meaning: FormatAnkiExplanation(Meaning, Grammar),
            WordUtterance: HeadingUtterance,
            SentenceUtterance: SentenceUtterance);

    public AnkiCardDraft BuildAnkiCardDraft(PhrasePopupWordViewModel word)
    {
        ArgumentNullException.ThrowIfNull(word);
        return new AnkiCardDraft(
            Word: word.Headword,
            Reading: word.Reading,
            PitchAccent: word.ExportPitchAccent,
            Sentence: OriginalText,
            Meaning: FormatAnkiExplanation(word.Meaning, word.Grammar),
            WordUtterance: word.Utterance,
            SentenceUtterance: SentenceUtterance);
    }

    internal static string PronunciationText(string reading, string romanization)
        => string.IsNullOrEmpty(reading) || reading.Equals(romanization, StringComparison.Ordinal)
            ? reading : $"{reading}  |  {romanization}";

    private static string FormatAnkiExplanation(string meaning, string grammar)
    {
        var explanationParts = new List<string>(2);
        if (!string.IsNullOrWhiteSpace(meaning))
            explanationParts.Add(meaning.Trim());
        if (!string.IsNullOrWhiteSpace(grammar))
            explanationParts.Add(grammar.Trim());
        return string.Join("\n\n", explanationParts);
    }

    private static string BuildAddToAnkiLabel(IStringLocalizer? localizer)
        => localizer?.Get("Anki_AddButton") ?? "Add to Anki";

    private static string BuildAddToAnkiTooltip(IStringLocalizer? localizer, bool isAnkiEnabled)
        => isAnkiEnabled
            ? localizer?.Get("Anki_AddTooltip") ?? "Add this word to Anki"
            : localizer?.Get("Anki_DisabledTooltip") ?? "Enable AnkiConnect in Settings → AnkiConnect to export cards.";

    private static string BuildSpeakTooltip(IStringLocalizer? localizer, bool isSpeechAvailable)
        => isSpeechAvailable
            ? localizer?.Get("Speech_SpeakTooltip") ?? "Play pronunciation"
            : localizer?.Get("Speech_UnavailableTooltip") ?? "Voice pack not installed. Click to download in Settings.";

    private static PhrasePopupWordViewModel CreateWord(
        WordMeaningView word,
        IStringLocalizer? localizer,
        SpeechUtterance? utterance,
        bool isSpeechAvailable,
        string speakTooltip,
        bool isAnkiEnabled,
        string addToAnkiLabel,
        string addToAnkiTooltip)
    {
        var reading = Kana.ToHiragana(word.Reading);
        var pitchLabel = localizer?.Get("Llm.WordPitchLabel") ?? "Pitch";
        var lexicalPitch = word.EffectiveLexicalPitch;
        var exportPitch = lexicalPitch.FormatNotation();
        var canSpeak = isSpeechAvailable && utterance is { HasContent: true };
        if (lexicalPitch.IsEmpty)
        {
            return new(
                word.Headword,
                reading,
                Kana.ToRomaji(reading),
                string.Empty,
                localizer?.Get("Llm.WordPitchUnknown") ?? "pitch unknown",
                word.Pos,
                word.Meaning,
                utterance,
                canSpeak,
                speakTooltip,
                HasKnownPitch: false,
                CanNavigateToSpeechSettings: !isSpeechAvailable,
                Grammar: word.Grammar,
                ExportPitchAccent: exportPitch,
                IsAnkiEnabled: isAnkiEnabled,
                AddToAnkiLabel: addToAnkiLabel,
                AddToAnkiTooltip: addToAnkiTooltip);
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

        var hasKnownPitch = contours.Count > 0;
        var pitchText = !hasKnownPitch
            ? localizer?.Get("Llm.WordPitchUnknown") ?? "pitch unknown"
            : $"{pitchLabel} {string.Join(" | ", contours)}";
        return new(
            word.Headword,
            reading,
            Kana.ToRomaji(reading),
            string.Concat(markers),
            pitchText,
            word.Pos,
            word.Meaning,
            utterance,
            canSpeak,
            speakTooltip,
            hasKnownPitch,
            CanNavigateToSpeechSettings: !isSpeechAvailable,
            Grammar: word.Grammar,
            ExportPitchAccent: exportPitch,
            IsAnkiEnabled: isAnkiEnabled,
            AddToAnkiLabel: addToAnkiLabel,
            AddToAnkiTooltip: addToAnkiTooltip);
    }

    private static PhrasePopupWordViewModel[] BuildCorrectedMemberWords(
        WordMeaningView word,
        IStringLocalizer? localizer,
        bool isSpeechAvailable,
        string speakTooltip,
        bool isAnkiEnabled,
        string addToAnkiLabel,
        string addToAnkiTooltip)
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
            var memberMeaning = new WordMeaningView(entry.Surface, entryReading, "", "", "")
            {
                LexicalPitch = new LexicalPitch([entry]),
            };
            var memberUtterance = SpeechProsodyBuilder.FromWordMeaning(memberMeaning);
            members.Add(new PhrasePopupWordViewModel(
                entry.Surface,
                entryReading,
                Kana.ToRomaji(entryReading),
                CircledNumber(patterns[0].AccentPosition),
                $"{pitchLabel} {string.Join(" / ", patterns.Select(ContourText))}",
                "",
                "",
                memberUtterance,
                isSpeechAvailable && memberUtterance.HasContent,
                speakTooltip,
                HasKnownPitch: true,
                CanNavigateToSpeechSettings: !isSpeechAvailable,
                Grammar: "",
                ExportPitchAccent: memberMeaning.EffectiveLexicalPitch.FormatNotation(),
                IsAnkiEnabled: isAnkiEnabled,
                AddToAnkiLabel: addToAnkiLabel,
                AddToAnkiTooltip: addToAnkiTooltip));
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
    string Headword,
    string Reading,
    string Romanization,
    string PitchMarker,
    string Pitch,
    string Pos,
    string Meaning,
    SpeechUtterance? Utterance = null,
    bool CanSpeak = false,
    string SpeakTooltip = "",
    bool HasKnownPitch = false,
    bool CanNavigateToSpeechSettings = false,
    string Grammar = "",
    string ExportPitchAccent = "",
    bool IsAnkiEnabled = false,
    string AddToAnkiLabel = "Add to Anki",
    string AddToAnkiTooltip = "")
{
    public bool IsSpeakerInteractive => CanSpeak || CanNavigateToSpeechSettings;
    public bool CanAddToAnki => IsAnkiEnabled && !string.IsNullOrWhiteSpace(Headword);
    public string AddToAnkiAutomationName => string.IsNullOrWhiteSpace(Headword) ? AddToAnkiLabel : $"{AddToAnkiLabel} {Headword}";
    public string Pronunciation => PhrasePopupViewModel.PronunciationText(Reading, Romanization);
}
