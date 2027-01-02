using KotobaSenpai.Core.Japanese;
using KotobaSenpai.Core.Localization;
using KotobaSenpai.Core.PhraseAnalysis;
using KotobaSenpai.Core.Tokenization;
using KotobaSenpai.Presentation.Wpf.Overlay;

namespace KotobaSenpai.Presentation.Wpf.Tests;

public sealed class PhrasePopupViewModelTests
{
    [Fact]
    public void Corrected_idiom_lists_each_component_word_pitch_under_words_section_without_header_pitch()
    {
        var word = new WordMeaningView("頭を垂れる", "こうべをたれる", "Idiom", "To bow", "")
        {
            HasOverriddenReading = true,
            LexicalPitch = new LexicalPitch(
            [
                new("頭", "こうべ", [0, 3]),
                new("垂れる", "たれる", [2]),
            ], ShowComponentsWhenDistinct: true),
        };
        var localizer = new TestLocalizer();
        var popup = PhrasePopupViewModel.ForWord(word, localizer);
        var fallback = PhrasePopupViewModel.ForWord(word, localizer, showMeaning: false);
        var phrase = PhrasePopupViewModel.ForPhrase("Phrase", "", "", [word], localizer);

        Assert.Empty(popup.PitchMarker);
        Assert.Empty(popup.Pitch);
        Assert.Equal("Localized:Llm.WordsLabel", popup.WordsLabel);
        Assert.Collection(popup.Words,
            noun =>
            {
                Assert.Equal("頭", noun.Headword);
                Assert.Equal("⓪", noun.PitchMarker);
                Assert.Equal("こうべ  |  koube", noun.Pronunciation);
                Assert.Equal("Localized:Llm.WordPitchLabel LHH / LHH↓", noun.Pitch);
            },
            verb =>
            {
                Assert.Equal("垂れる", verb.Headword);
                Assert.Equal("②", verb.PitchMarker);
                Assert.Equal("たれる  |  tareru", verb.Pronunciation);
                Assert.Equal("Localized:Llm.WordPitchLabel LH↓L", verb.Pitch);
            });
        Assert.Equal(popup.Words.Select(item => (item.Headword, item.PitchMarker, item.Pitch)),
            fallback.Words.Select(item => (item.Headword, item.PitchMarker, item.Pitch)));
        Assert.Equal("⓪②", Assert.Single(phrase.Words).PitchMarker);
        Assert.Equal("Localized:Llm.WordPitchLabel LHH / LHH↓ | LH↓L", Assert.Single(phrase.Words).Pitch);
    }

    [Fact]
    public void Single_token_corrected_word_without_span_pitch_shows_pitch_directly_on_header()
    {
        var word = new WordMeaningView("額", "ひたい", "Noun", "Forehead", "")
        {
            HasOverriddenReading = true,
            LexicalPitch = new LexicalPitch([new("額", "ひたい", [0])], ShowComponentsWhenDistinct: true),
        };
        var popup = PhrasePopupViewModel.ForWord(word, new TestLocalizer());

        Assert.Equal("⓪", popup.PitchMarker);
        Assert.Equal("Localized:Llm.WordPitchLabel LHH", popup.Pitch);
        Assert.Empty(popup.Words);
    }

    [Fact]
    public void Phrase_members_preserve_order_and_detach_from_mutable_input()
    {
        var pitches = new List<PitchAccentSummary> { new("学校", "ガッコウ", 0, 0, "[0] LHHH") };
        var members = new[]
        {
            new WordMeaningView("学校", "ガッコウ", "Noun", "School", "", pitches),
            new WordMeaningView("Second", "", "", "", ""),
        };

        var model = PhrasePopupViewModel.ForPhrase("Phrase", "Group meaning", "Group grammar", members);
        pitches.Clear();
        members[0] = members[1];

        Assert.Equal("Phrase", model.Heading);
        Assert.Equal("Group meaning", model.Meaning);
        Assert.Equal("Group grammar", model.Grammar);
        Assert.Empty(model.Pos);
        Assert.Empty(model.Pitch);
        Assert.Empty(model.NoMeaningHint);
        Assert.Equal("Words", model.WordsLabel);
        Assert.Equal(["学校", "Second"], model.Words.Select(word => word.Headword));
        Assert.Equal("がっこう", model.Words[0].Reading);
        Assert.Equal("⓪", model.Words[0].PitchMarker);
        Assert.Equal("gakkou", model.Words[0].Romanization);
        Assert.Equal("がっこう  |  gakkou", model.Words[0].Pronunciation);
        Assert.Equal("Pitch LHHH", model.Words[0].Pitch);
        Assert.Equal("Noun", model.Words[0].Pos);
        Assert.Equal("School", model.Words[0].Meaning);
        Assert.Empty(model.Words[1].Reading);
        Assert.Empty(model.Words[1].Pos);
        Assert.Equal("pitch unknown", model.Words[1].Pitch);
        Assert.Throws<NotSupportedException>(() => ((IList<PhrasePopupWordViewModel>)model.Words).Clear());
    }

    [Fact]
    public void Word_details_keep_hiragana_and_ordered_pitch_notation()
    {
        var word = new WordMeaningView("学校へ", "ガッコウヘ", "Expression", "To school", "Direction",
        [
            new("学校", "ガッコウ", 0, 0, "[0] LHHH"),
            new("へ", "ヘ", 2, null, null),
            new("へ", "ヘ", 2, 1, "[1] H"),
        ]);

        var model = PhrasePopupViewModel.ForWord(word);

        Assert.Equal("学校へ", model.Heading);
        Assert.Equal("がっこうへ", model.Reading);
        Assert.Equal("Expression", model.Pos);
        Assert.Equal("⓪①", model.PitchMarker);
        Assert.Equal("Pitch LHHH | H↓", model.Pitch);
        Assert.Equal("gakkouhe", model.Romanization);
        Assert.Equal("がっこうへ  |  gakkouhe", model.Pronunciation);
        Assert.Equal("To school", model.Meaning);
        Assert.Equal("Direction", model.Grammar);
        Assert.Equal("Meaning", model.MeaningLabel);
        Assert.Equal("Grammar", model.GrammarLabel);
        Assert.Empty(model.Words);
        Assert.Empty(model.NoMeaningHint);
    }

    [Fact]
    public void Missing_meaning_mode_suppresses_provider_fields()
    {
        var word = new WordMeaningView("Word", "", "Noun", "Unused meaning", "Unused grammar");

        var model = PhrasePopupViewModel.ForWord(word, showMeaning: false);

        Assert.Equal("Word", model.Heading);
        Assert.Empty(model.Reading);
        Assert.Equal("pitch unknown", model.Pitch);
        Assert.Equal("no meaning", model.NoMeaningHint);
        Assert.Empty(model.Pos);
        Assert.Empty(model.Meaning);
        Assert.Empty(model.Grammar);
        Assert.Empty(model.Words);
    }

    [Fact]
    public void Absent_optional_sections_remain_empty()
    {
        var phrase = PhrasePopupViewModel.ForPhrase("Phrase", "", "");
        var word = PhrasePopupViewModel.ForWord(new WordMeaningView("Word", "", "", "", ""));

        Assert.Empty(phrase.Meaning);
        Assert.Empty(phrase.Grammar);
        Assert.Empty(phrase.Words);
        Assert.Empty(word.Pos);
        Assert.Empty(word.Meaning);
        Assert.Empty(word.Grammar);
        Assert.Empty(word.NoMeaningHint);
        Assert.Equal("pitch unknown", word.Pitch);
    }

    [Fact]
    public void Each_snapshot_resolves_current_labels_without_mutating_previous_content()
    {
        var localizer = new TestLocalizer();
        var word = new WordMeaningView("Word", "", "Noun", "Meaning text", "Grammar text");
        var phrase = PhrasePopupViewModel.ForPhrase("Phrase", "Meaning text", "Grammar text", [word], localizer);
        var rich = PhrasePopupViewModel.ForWord(word, localizer);
        localizer.Prefix = "Updated";
        var fallback = PhrasePopupViewModel.ForWord(word, localizer, showMeaning: false);

        Assert.Equal("Localized:Llm.WordsLabel", phrase.WordsLabel);
        Assert.Equal("Localized:Llm.WordMeaningLabel", phrase.MeaningLabel);
        Assert.Equal("Localized:Llm.GrammarLabel", phrase.GrammarLabel);
        Assert.Equal("Localized:Llm.GrammarLabel", rich.GrammarLabel);
        Assert.Equal("Localized:Llm.WordMeaningLabel", rich.MeaningLabel);
        Assert.Equal("Localized:Llm.WordPitchUnknown", rich.Pitch);
        Assert.Equal("Updated:Llm.WordPitchUnknown", fallback.Pitch);
        Assert.Equal("Updated:Llm.WordNoMeaning", fallback.NoMeaningHint);
        Assert.Empty(fallback.Meaning);
        Assert.Equal("Meaning text", rich.Meaning);
        Assert.Single(phrase.Words);
    }

    [Fact]
    public void Phrase_pronunciation_uses_source_reading_and_never_shows_word_metadata()
    {
        var model = PhrasePopupViewModel.ForPhrase("飲み込んでいく", "Meaning", "Grammar",
            reading: "ノミコンデイク");

        Assert.Equal("のみこんでいく", model.Reading);
        Assert.Equal("nomikondeiku", model.Romanization);
        Assert.Equal("のみこんでいく  |  nomikondeiku", model.Pronunciation);
        Assert.Empty(model.PitchMarker);
        Assert.Empty(model.Pos);
        Assert.Empty(model.Pitch);
    }

    [Fact]
    public void Known_word_pitch_has_a_header_marker_and_a_localized_contour_without_bracketed_numbers()
    {
        var word = new WordMeaningView("突き刺さって", "ツキササッテ", "Verb", "Pierce", "",
            [new("突き刺さって", "ツキササッテ", 0, 4, "[4] LHHH↓LL")]);
        var model = PhrasePopupViewModel.ForWord(word, new TestLocalizer());

        Assert.Equal("④", model.PitchMarker);
        Assert.Equal("つきささって  |  tsukisasatte", model.Pronunciation);
        Assert.Equal("Localized:Llm.WordPitchLabel LHHH↓LL", model.Pitch);
        Assert.DoesNotContain("[4]", model.Pitch);
    }

    [Fact]
    public void Unknown_pitch_and_absent_readings_never_create_a_badge_or_separator()
    {
        var model = PhrasePopupViewModel.ForWord(new WordMeaningView("Word", "", "", "", ""));

        Assert.Empty(model.PitchMarker);
        Assert.Empty(model.Romanization);
        Assert.Empty(model.Pronunciation);
    }

    [Fact]
    public void SpanPitchShowsOnlyThePrimaryMarkerAndAllContoursInSourceOrder()
    {
        var word = new WordMeaningView("頭", "こうべ", "Noun", "Head", "")
        {
            HasOverriddenReading = true,
            LexicalPitch = new LexicalPitch([new("頭", "こうべ", [0, 3])]),
        };
        var localizer = new TestLocalizer();
        var model = PhrasePopupViewModel.ForWord(word, localizer);
        Assert.Equal("⓪", model.PitchMarker);
        Assert.Equal("Localized:Llm.WordPitchLabel LHH / LHH↓", model.Pitch);
        var member = Assert.Single(PhrasePopupViewModel.ForPhrase("Phrase", "", "", [word], localizer).Words);
        Assert.Equal(model.PitchMarker, member.PitchMarker);
        Assert.Equal(model.Pitch, member.Pitch);
    }

    [Fact]
    public void MorphologicalSpanPitchDisplaysSingleConjugatedMarkerAndContour()
    {
        var word = new WordMeaningView("食べて", "たべて", "Verb", "Eat", "")
        {
            LexicalPitch = new LexicalPitch([new("食べて", "たべて", [1])]),
        };
        var model = PhrasePopupViewModel.ForWord(word, new TestLocalizer());
        Assert.Equal("①", model.PitchMarker);
        Assert.Equal("Localized:Llm.WordPitchLabel H↓LL", model.Pitch);
    }

    [Fact]
    public void Sentence_with_llm_unavailable_state_displays_local_mode_notice_and_keeps_original_text()
    {
        var localizer = new TestLocalizer();
        var sentence = new SentenceTranslation("seg-0", "友達は学校へ行く。", "English", Requested: false, Translation: null)
        {
            State = SentenceTranslationState.LlmUnavailable,
        };
        var model = PhrasePopupViewModel.ForWord(
            new WordMeaningView("友達", "ともだち", "名詞", "friend", ""),
            localizer,
            sentence: sentence,
            isSpeechAvailable: false);

        Assert.Equal("友達は学校へ行く。", model.OriginalText);
        Assert.Equal("Localized:SentenceTranslation_LlmUnavailable", model.TranslationText);
    }

    [Fact]
    public void Sentence_with_pending_state_keeps_original_text_and_returns_empty_translation_text()
    {
        var localizer = new TestLocalizer();
        var sentence = new SentenceTranslation("seg-0", "友達は学校へ行く。", "English", Requested: true, Translation: null)
        {
            State = SentenceTranslationState.Pending,
        };
        var model = PhrasePopupViewModel.ForWord(
            new WordMeaningView("友達", "ともだち", "名詞", "friend", ""),
            localizer,
            sentence: sentence,
            isSpeechAvailable: true);

        Assert.Equal("友達は学校へ行く。", model.OriginalText);
        Assert.Equal(string.Empty, model.TranslationText);
        Assert.Equal("Localized:Speech_ReadSentence", model.ReadSentenceLabel);
        Assert.Equal("Read sentence", PhrasePopupViewModel.ForWord(
            new WordMeaningView("友達", "ともだち", "名詞", "friend", ""),
            localizer: null,
            sentence: sentence,
            isSpeechAvailable: true).ReadSentenceLabel);
    }

    [Fact]
    public void ExportPitchAccent_and_draft_utterances_use_canonical_notation_for_words_compounds_and_phrases()
    {
        var localizer = new TestLocalizer();

        // Single word heiban.
        var heiban = new WordMeaningView("学校", "がっこう", "Noun", "School", "")
        {
            LexicalPitch = new LexicalPitch([new("学校", "がっこう", [0])]),
        };
        var heibanModel = PhrasePopupViewModel.ForWord(heiban, localizer);
        Assert.Equal("[0] LHHH", heibanModel.ExportPitchAccent);
        Assert.Equal("Localized:Llm.WordPitchLabel LHHH", heibanModel.Pitch);
        Assert.Equal("[0] LHHH", heibanModel.BuildAnkiCardDraft().PitchAccent);
        Assert.Same(heibanModel.HeadingUtterance, heibanModel.BuildAnkiCardDraft().WordUtterance);

        // Compound / corrected idiom rendered as components still exports full canonical pitch.
        var idiom = new WordMeaningView("頭を垂れる", "こうべをたれる", "Idiom", "To bow", "")
        {
            HasOverriddenReading = true,
            LexicalPitch = new LexicalPitch(
            [
                new("頭", "こうべ", [0, 3]),
                new("垂れる", "たれる", [2]),
            ], ShowComponentsWhenDistinct: true),
        };
        var idiomModel = PhrasePopupViewModel.ForWord(idiom, localizer);
        Assert.Empty(idiomModel.Pitch);
        Assert.Equal("[0] LHH / [3] LHH↓ | [2] LH↓L", idiomModel.ExportPitchAccent);
        Assert.Equal("[0] LHH / [3] LHH↓ | [2] LH↓L", idiomModel.WithAnkiEnabled(true).WithSpeechAvailability(true).BuildAnkiCardDraft().PitchAccent);

        // Phrase group joins member canonical notations with " | ".
        var member2 = new WordMeaningView("へ", "へ", "Particle", "to", "")
        {
            LexicalPitch = new LexicalPitch([new("へ", "へ", [1])]),
        };
        var unknown = new WordMeaningView("?", "", "", "", "");
        var phraseModel = PhrasePopupViewModel.ForPhrase("学校へ", "To school", "", [heiban, unknown, member2], localizer);
        Assert.Equal("[0] LHHH | [1] H↓", phraseModel.BuildAnkiCardDraft().PitchAccent);

        // Phrase without known pitches exports empty string.
        Assert.Equal(string.Empty, PhrasePopupViewModel.ForPhrase("？", "", "", [unknown], localizer).BuildAnkiCardDraft().PitchAccent);
    }

    [Fact]
    public void Member_word_drafts_export_individual_fields_and_sync_with_WithAnkiEnabled()
    {
        var localizer = new TestLocalizer();
        var sentence = new SentenceTranslation("s1", "自分に言いつけている。", "English", true, "Telling myself.");
        var member1 = new WordMeaningView("言いつけて", "イイツケテ", "動詞", "To warn", "Verb te-form")
        {
            LexicalPitch = new LexicalPitch([new("言いつけて", "いいつけて", [4])]),
        };
        var member2 = new WordMeaningView("いる", "いる", "動詞", "Be doing", "");

        var phraseModel = PhrasePopupViewModel.ForPhrase(
            "〜ている", "Continuous state", "V-te + iru", [member1, member2], localizer,
            reading: "いいつけている", sentence: sentence, isAnkiEnabled: false);

        Assert.All(phraseModel.Words, word =>
        {
            Assert.False(word.CanAddToAnki);
            Assert.Equal("Localized:Anki_AddButton", word.AddToAnkiLabel);
            Assert.Equal("Localized:Anki_DisabledTooltip", word.AddToAnkiTooltip);
        });

        var enabledModel = phraseModel.WithAnkiEnabled(true);
        Assert.All(enabledModel.Words, word =>
        {
            Assert.True(word.CanAddToAnki);
            Assert.Equal("Localized:Anki_AddTooltip", word.AddToAnkiTooltip);
        });
        Assert.Equal("Localized:Anki_AddButton 言いつけて", enabledModel.Words[0].AddToAnkiAutomationName);

        var draft1 = enabledModel.BuildAnkiCardDraft(enabledModel.Words[0]);
        Assert.Equal("言いつけて", draft1.Word);
        Assert.Equal("いいつけて", draft1.Reading);
        Assert.Equal("[4] LHHH↓L", draft1.PitchAccent);
        Assert.Equal("自分に言いつけている。", draft1.Sentence);
        Assert.Equal("To warn\n\nVerb te-form", draft1.Meaning);
        Assert.Same(enabledModel.Words[0].Utterance, draft1.WordUtterance);
        Assert.Same(enabledModel.SentenceUtterance, draft1.SentenceUtterance);

        var draft2 = enabledModel.BuildAnkiCardDraft(enabledModel.Words[1]);
        Assert.Equal("いる", draft2.Word);
        Assert.Equal("いる", draft2.Reading);
        Assert.Equal(string.Empty, draft2.PitchAccent);
        Assert.Equal("自分に言いつけている。", draft2.Sentence);
        Assert.Equal("Be doing", draft2.Meaning);
        Assert.Same(enabledModel.Words[1].Utterance, draft2.WordUtterance);

        // Corrected multi-component word exposes individual component drafts too.
        var idiom = new WordMeaningView("頭を垂れる", "こうべをたれる", "Idiom", "To bow", "")
        {
            HasOverriddenReading = true,
            LexicalPitch = new LexicalPitch(
            [
                new("頭", "こうべ", [0]),
                new("垂れる", "たれる", [2]),
            ], ShowComponentsWhenDistinct: true),
        };
        var idiomModel = PhrasePopupViewModel.ForWord(idiom, localizer, sentence: sentence, isAnkiEnabled: true);
        Assert.Equal(2, idiomModel.Words.Count);
        var compDraft = idiomModel.BuildAnkiCardDraft(idiomModel.Words[0]);
        Assert.Equal("頭", compDraft.Word);
        Assert.Equal("こうべ", compDraft.Reading);
        Assert.Equal("[0] LHH", compDraft.PitchAccent);
        Assert.Equal("自分に言いつけている。", compDraft.Sentence);
        Assert.Equal(string.Empty, compDraft.Meaning);
        Assert.Same(idiomModel.Words[0].Utterance, compDraft.WordUtterance);
    }

    private sealed class TestLocalizer : IStringLocalizer
    {
        public string Prefix { get; set; } = "Localized";
        public string Get(string key, params object[] args) => $"{Prefix}:{key}";
        public event EventHandler? CultureChanged { add { } remove { } }
    }
}
