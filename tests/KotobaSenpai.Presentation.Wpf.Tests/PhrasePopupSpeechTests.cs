using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using KotobaSenpai.Core.Assets;
using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.Logging;
using KotobaSenpai.Core.Overlay;
using KotobaSenpai.Core.PhraseAnalysis;
using KotobaSenpai.Core.Settings;
using KotobaSenpai.Core.Speech;
using KotobaSenpai.Core.TargetWindow;
using KotobaSenpai.Platform.Windows.Overlay;
using KotobaSenpai.Presentation.Wpf.Overlay;

namespace KotobaSenpai.Presentation.Wpf.Tests;

public sealed class PhrasePopupSpeechTests
{
    [Fact]
    public Task Unavailable_speech_keeps_muted_speaker_buttons_clickable_to_open_settings() => RunSta(() =>
    {
        var synth = new StubSynthesizer { IsAvailable = false };
        var player = new StubPlayer();
        var navigator = new RecordingNavigator();
        using var coordinator = new SpeechPlaybackCoordinator(synth, player, new SpeechPreferences(new MemorySettings()), new SilentLogger());
        var popup = new PhrasePopup(
            windowRegistry: new OverlayWindowRegistry(),
            nativeHost: Win32OverlayNativeHost.Instance,
            speech: coordinator,
            settingsNavigator: navigator);
        try
        {
            var members = new[]
            {
                new WordMeaningView("頭", "あたま", "名詞", "head", ""),
                new WordMeaningView("垂れる", "たれる", "動詞", "droop", ""),
            };
            var sentence = new SentenceTranslation("s1", "頭を垂れた。", "English", true, "Bowed their head.");
            popup.ShowResult("頭を垂れる", "bow one's head", "", new ScreenRect(100, 100, 120, 30), members, "こうべを たれる", sentence);

            var headingButton = Assert.IsType<Button>(popup.FindName("HeadingSpeakButton"));
            var sentenceButton = Assert.IsType<Button>(popup.FindName("SentenceSpeakButton"));
            var quickSentenceButton = Assert.IsType<Button>(popup.FindName("QuickSentenceSpeakButton"));
            var ankiButton = Assert.IsType<Button>(popup.FindName("AnkiAddButton"));
            Assert.True(headingButton.IsEnabled);
            Assert.True(sentenceButton.IsEnabled);
            Assert.True(quickSentenceButton.IsEnabled);
            Assert.InRange(headingButton.Opacity, 0.4, 0.6);
            Assert.InRange(sentenceButton.Opacity, 0.4, 0.6);
            Assert.InRange(quickSentenceButton.Opacity, 0.4, 0.6);
            Assert.True(ToolTipService.GetShowOnDisabled(headingButton));
            Assert.True(ToolTipService.GetShowOnDisabled(sentenceButton));
            Assert.True(ToolTipService.GetShowOnDisabled(quickSentenceButton));
            Assert.Contains("Settings", Assert.IsType<string>(headingButton.ToolTip));
            Assert.Contains("Settings", Assert.IsType<string>(sentenceButton.ToolTip));
            Assert.Contains("Settings", Assert.IsType<string>(quickSentenceButton.ToolTip));

            var memberButtons = FindButtons(popup).Where(b => !ReferenceEquals(b, headingButton) && !ReferenceEquals(b, sentenceButton) && !ReferenceEquals(b, quickSentenceButton) && !ReferenceEquals(b, ankiButton)).ToArray();
            Assert.Equal(2, memberButtons.Length);
            Assert.All(memberButtons, button =>
            {
                Assert.True(button.IsEnabled);
                Assert.InRange(button.Opacity, 0.4, 0.6);
                Assert.True(ToolTipService.GetShowOnDisabled(button));
                Assert.Contains("Settings", Assert.IsType<string>(button.ToolTip));
            });

            Assert.True(popup.HandleButtonMouseInput(PopupMouseEventKind.LeftButtonDown, true, headingButton));
            Assert.True(popup.HandleButtonMouseInput(PopupMouseEventKind.LeftButtonUp, true, headingButton));
            Pump();
            Assert.Equal([SettingsSection.SpeechVoicePack], navigator.Navigated);
            Assert.False(popup.IsVisible);
            Assert.Empty(synth.SynthesizedKana);
        }
        finally { popup.Close(); }
    });

    [Fact]
    public Task Available_speech_with_empty_utterance_keeps_button_disabled() => RunSta(() =>
    {
        var synth = new StubSynthesizer { IsAvailable = true };
        var player = new StubPlayer();
        var navigator = new RecordingNavigator();
        using var coordinator = new SpeechPlaybackCoordinator(synth, player, new SpeechPreferences(new MemorySettings()), new SilentLogger());
        var popup = new PhrasePopup(
            windowRegistry: new OverlayWindowRegistry(),
            nativeHost: Win32OverlayNativeHost.Instance,
            speech: coordinator,
            settingsNavigator: navigator);
        try
        {
            popup.ShowWordMeaning(new WordMeaningView("", "", "", "empty", ""), new ScreenRect(100, 100, 80, 30));
            var headingButton = Assert.IsType<Button>(popup.FindName("HeadingSpeakButton"));
            Assert.False(headingButton.IsEnabled);
            Assert.Empty(navigator.Navigated);
        }
        finally { popup.Close(); }
    });

    [Fact]
    public Task Available_speech_plays_heading_member_and_expanded_sentence_without_activating() => RunSta(() =>
    {
        var synth = new StubSynthesizer { IsAvailable = true };
        var player = new StubPlayer();
        using var coordinator = new SpeechPlaybackCoordinator(synth, player, new SpeechPreferences(new MemorySettings()), new SilentLogger());
        var popup = new PhrasePopup(windowRegistry: new OverlayWindowRegistry(), nativeHost: Win32OverlayNativeHost.Instance, speech: coordinator);
        try
        {
            var members = new[]
            {
                new WordMeaningView("頭", "こうべ", "名詞", "head", ""),
                new WordMeaningView("垂れる", "たれる", "動詞", "bow", ""),
            };
            var sentence = new SentenceTranslation("s1", "頭を垂れた。", "English", true, "Bowed their head.");
            var sentenceUtterance = new SpeechUtterance("頭を垂れた。", [
                new([new("コ"), new("ー"), new("ベ"), new("オ")], 0),
                new([new("タ"), new("レ"), new("タ")], 1),
            ]);
            popup.ShowResult("頭を垂れる", "bow", "", new ScreenRect(100, 100, 120, 30), members, "こうべを たれる", sentence,
                sentenceUtterance: sentenceUtterance);

            var toggle = Assert.IsType<ToggleButton>(popup.FindName("TranslationButton"));
            Assert.True(popup.HandleButtonMouseInput(PopupMouseEventKind.LeftButtonDown, true, toggle));
            Assert.True(popup.HandleButtonMouseInput(PopupMouseEventKind.LeftButtonUp, true, toggle));
            Pump();
            Assert.True(toggle.IsChecked);

            var headingButton = Assert.IsType<Button>(popup.FindName("HeadingSpeakButton"));
            var sentenceButton = Assert.IsType<Button>(popup.FindName("SentenceSpeakButton"));
            var quickSentenceButton = Assert.IsType<Button>(popup.FindName("QuickSentenceSpeakButton"));
            var ankiButton = Assert.IsType<Button>(popup.FindName("AnkiAddButton"));
            var memberButtons = FindButtons(popup).Where(b => !ReferenceEquals(b, headingButton) && !ReferenceEquals(b, sentenceButton) && !ReferenceEquals(b, quickSentenceButton) && !ReferenceEquals(b, ankiButton)).ToArray();

            Assert.True(headingButton.IsEnabled);
            Assert.True(sentenceButton.IsEnabled);
            Assert.Equal(2, memberButtons.Length);

            Assert.True(popup.HandleButtonMouseInput(PopupMouseEventKind.LeftButtonDown, true, sentenceButton));
            Assert.True(popup.HandleButtonMouseInput(PopupMouseEventKind.LeftButtonUp, true, sentenceButton));
            Pump();
            Assert.Contains("コオベオ'/タ'レタ", synth.SynthesizedKana);

            Assert.True(popup.HandleButtonMouseInput(PopupMouseEventKind.LeftButtonDown, true, memberButtons[0]));
            Assert.True(popup.HandleButtonMouseInput(PopupMouseEventKind.LeftButtonUp, true, memberButtons[0]));
            Pump();
            Assert.Contains("コウベ'", synth.SynthesizedKana);
        }
        finally { popup.Close(); }
    });

    [Fact]
    public Task Availability_change_updates_open_popup_speaker_buttons() => RunSta(() =>
    {
        var synth = new StubSynthesizer { IsAvailable = false };
        var player = new StubPlayer();
        using var coordinator = new SpeechPlaybackCoordinator(synth, player, new SpeechPreferences(new MemorySettings()), new SilentLogger());
        var popup = new PhrasePopup(windowRegistry: new OverlayWindowRegistry(), nativeHost: Win32OverlayNativeHost.Instance, speech: coordinator);
        try
        {
            popup.ShowWordMeaning(new WordMeaningView("橋", "はし", "名詞", "bridge", ""), new ScreenRect(100, 100, 60, 25));
            var headingButton = Assert.IsType<Button>(popup.FindName("HeadingSpeakButton"));
            Assert.True(headingButton.IsEnabled);
            Assert.InRange(headingButton.Opacity, 0.4, 0.6);

            synth.SetAvailable(true);
            Pump();
            Assert.True(headingButton.IsEnabled);
            Assert.Equal(1.0, headingButton.Opacity);
        }
        finally { popup.Close(); }
    });

    [Fact]
    public Task Pending_and_llm_unavailable_sentences_play_speech_immediately() => RunSta(() =>
    {
        var synth = new StubSynthesizer { IsAvailable = true };
        var player = new StubPlayer();
        using var coordinator = new SpeechPlaybackCoordinator(synth, player, new SpeechPreferences(new MemorySettings()), new SilentLogger());
        var popup = new PhrasePopup(windowRegistry: new OverlayWindowRegistry(), nativeHost: Win32OverlayNativeHost.Instance, speech: coordinator);
        try
        {
            var word = new WordMeaningView("友達", "ともだち", "名詞", "friend", "");
            var sentenceUtterance = new SpeechUtterance("友達は学校へ行く。", [
                new([new("ト"), new("モ"), new("ダ"), new("チ"), new("ワ")], 0),
                new([new("ガ"), new("ッ"), new("コ"), new("ー"), new("エ")], 0),
            ]);
            var pendingSentence = new SentenceTranslation("s1", "友達は学校へ行く。", "English", Requested: true, Translation: null)
            {
                State = SentenceTranslationState.Pending,
            };
            popup.ShowWordMeaning(word, new ScreenRect(100, 100, 80, 30), pendingSentence, sentenceUtterance: sentenceUtterance);

            var toggle = Assert.IsType<ToggleButton>(popup.FindName("TranslationButton"));
            Assert.True(popup.HandleButtonMouseInput(PopupMouseEventKind.LeftButtonDown, true, toggle));
            Assert.True(popup.HandleButtonMouseInput(PopupMouseEventKind.LeftButtonUp, true, toggle));
            Pump();

            var sentenceButton = Assert.IsType<Button>(popup.FindName("SentenceSpeakButton"));
            var translationSection = Assert.IsType<ContentControl>(popup.FindName("TranslationSection"));
            Assert.Equal(Visibility.Collapsed, translationSection.Visibility);
            Assert.True(sentenceButton.IsEnabled);

            Assert.True(popup.HandleButtonMouseInput(PopupMouseEventKind.LeftButtonDown, true, sentenceButton));
            Assert.True(popup.HandleButtonMouseInput(PopupMouseEventKind.LeftButtonUp, true, sentenceButton));
            Pump();
            Assert.Single(synth.SynthesizedKana);
            Assert.Equal(1, player.PlayCount);

            var localSentence = new SentenceTranslation("s1", "友達は学校へ行く。", "English", Requested: false, Translation: null)
            {
                State = SentenceTranslationState.LlmUnavailable,
            };
            Assert.True(popup.RefreshWordContent(word, localSentence, hasMeaning: true, sentenceUtterance: sentenceUtterance));
            Pump();
            Assert.Equal(Visibility.Visible, translationSection.Visibility);
            Assert.True(sentenceButton.IsEnabled);
            Assert.True(popup.HandleButtonMouseInput(PopupMouseEventKind.LeftButtonDown, true, sentenceButton));
            Assert.True(popup.HandleButtonMouseInput(PopupMouseEventKind.LeftButtonUp, true, sentenceButton));
            Pump();
            // Second click reuses cached synthesized WAV and still plays immediately.
            Assert.Single(synth.SynthesizedKana);
            Assert.Equal(2, player.PlayCount);
        }
        finally { popup.Close(); }
    });

    [Fact]
    public Task Uncached_click_shows_spinner_until_playback_starts_and_cached_click_does_not_flash() => RunSta(() =>
    {
        var synth = new StubSynthesizer { IsAvailable = true };
        var player = new StubPlayer();
        using var coordinator = new SpeechPlaybackCoordinator(synth, player, new SpeechPreferences(new MemorySettings()), new SilentLogger());
        var popup = new PhrasePopup(windowRegistry: new OverlayWindowRegistry(), nativeHost: Win32OverlayNativeHost.Instance, speech: coordinator);
        try
        {
            var word = new WordMeaningView("友達", "ともだち", "名詞", "friend", "");
            var sentence = new SentenceTranslation("s1", "友達は学校へ行く。", "English", true, "A friend goes to school.");
            popup.ShowWordMeaning(word, new ScreenRect(100, 100, 80, 30), sentence);

            var headingButton = Assert.IsType<Button>(popup.FindName("HeadingSpeakButton"));
            var synthGate = synth.QueuePendingSynthesis();
            var firstPlayback = player.QueuePendingPlayback();

            Assert.False(SpeakerButtonState.GetIsLoading(headingButton));

            ClickButton(popup, headingButton);
            Assert.True(SpeakerButtonState.GetIsLoading(headingButton));
            AssertSpinnerVisibility(headingButton, expectLoading: true);

            synthGate.SetResult([1, 2, 3, 4]);
            PumpUntil(firstPlayback.Started.Task);
            // Loading clears as soon as synthesis completes and playback starts, even while audio is still playing.
            Assert.False(SpeakerButtonState.GetIsLoading(headingButton));
            AssertSpinnerVisibility(headingButton, expectLoading: false);

            firstPlayback.Release.SetResult();
            PumpUntil(firstPlayback.Completed.Task);

            // Second click hits the cache and must never flip IsLoading to true.
            var sawLoading = false;
            var secondPlayback = player.QueuePendingPlayback();
            var descriptor = System.ComponentModel.DependencyPropertyDescriptor.FromProperty(SpeakerButtonState.IsLoadingProperty, typeof(Button));
            EventHandler onLoadingChanged = (_, _) =>
            {
                if (SpeakerButtonState.GetIsLoading(headingButton))
                    sawLoading = true;
            };
            descriptor.AddValueChanged(headingButton, onLoadingChanged);
            try
            {
                ClickButton(popup, headingButton);
                PumpUntil(secondPlayback.Started.Task);
                Assert.False(sawLoading);
                Assert.False(SpeakerButtonState.GetIsLoading(headingButton));
                Assert.Single(synth.SynthesizedKana);

                secondPlayback.Release.SetResult();
                PumpUntil(secondPlayback.Completed.Task);
            }
            finally
            {
                descriptor.RemoveValueChanged(headingButton, onLoadingChanged);
            }
        }
        finally { popup.Close(); }
    });

    [Fact]
    public Task Clicking_another_button_transfers_or_clears_loading_state_without_stale_reset() => RunSta(() =>
    {
        var synth = new StubSynthesizer { IsAvailable = true };
        var player = new StubPlayer();
        using var coordinator = new SpeechPlaybackCoordinator(synth, player, new SpeechPreferences(new MemorySettings()), new SilentLogger());
        var popup = new PhrasePopup(windowRegistry: new OverlayWindowRegistry(), nativeHost: Win32OverlayNativeHost.Instance, speech: coordinator);
        try
        {
            var members = new[]
            {
                new WordMeaningView("頭", "こうべ", "名詞", "head", ""),
                new WordMeaningView("垂れる", "たれる", "動詞", "bow", ""),
            };
            popup.ShowResult("頭を垂れる", "bow", "", new ScreenRect(100, 100, 120, 30), members, "こうべを たれる");

            var headingButton = Assert.IsType<Button>(popup.FindName("HeadingSpeakButton"));
            var sentenceButton = Assert.IsType<Button>(popup.FindName("SentenceSpeakButton"));
            var quickSentenceButton = Assert.IsType<Button>(popup.FindName("QuickSentenceSpeakButton"));
            var ankiButton = Assert.IsType<Button>(popup.FindName("AnkiAddButton"));
            var memberButtons = FindButtons(popup).Where(b => !ReferenceEquals(b, headingButton) && !ReferenceEquals(b, sentenceButton) && !ReferenceEquals(b, quickSentenceButton) && !ReferenceEquals(b, ankiButton)).ToArray();
            var firstMember = memberButtons[0];
            var secondMember = memberButtons[1];

            // Pre-warm secondMember so it is cached.
            var warmupPlayback = player.QueueImmediatePlayback();
            ClickButton(popup, secondMember);
            PumpUntil(warmupPlayback.Completed.Task);
            Assert.Single(synth.SynthesizedKana);

            // Click heading (uncached), then click firstMember (uncached): spinner moves from heading to firstMember.
            var headingSynth = synth.QueuePendingSynthesis();
            ClickButton(popup, headingButton);
            Assert.True(SpeakerButtonState.GetIsLoading(headingButton));

            var firstMemberSynth = synth.QueuePendingSynthesis();
            ClickButton(popup, firstMember);
            Assert.False(SpeakerButtonState.GetIsLoading(headingButton));
            Assert.True(SpeakerButtonState.GetIsLoading(firstMember));

            // Completing the superseded heading request must not clear firstMember.
            headingSynth.SetResult([1, 2, 3, 4]);
            Pump();
            Assert.True(SpeakerButtonState.GetIsLoading(firstMember));

            // Clicking cached secondMember immediately clears firstMember without spinning secondMember.
            var cachedPlayback = player.QueueImmediatePlayback();
            ClickButton(popup, secondMember);
            Assert.False(SpeakerButtonState.GetIsLoading(firstMember));
            Assert.False(SpeakerButtonState.GetIsLoading(secondMember));
            PumpUntil(cachedPlayback.Completed.Task);

            firstMemberSynth.SetResult([1, 2, 3, 4]);
            Pump();
            Assert.False(SpeakerButtonState.GetIsLoading(firstMember));
            Assert.False(SpeakerButtonState.GetIsLoading(secondMember));
        }
        finally { popup.Close(); }
    });

    [Fact]
    public Task Hide_popup_and_refresh_content_clear_loading_state_cleanly() => RunSta(() =>
    {
        var synth = new StubSynthesizer { IsAvailable = true };
        var player = new StubPlayer();
        using var coordinator = new SpeechPlaybackCoordinator(synth, player, new SpeechPreferences(new MemorySettings()), new SilentLogger());
        var popup = new PhrasePopup(windowRegistry: new OverlayWindowRegistry(), nativeHost: Win32OverlayNativeHost.Instance, speech: coordinator);
        try
        {
            var members = new[]
            {
                new WordMeaningView("頭", "こうべ", "名詞", "head", ""),
                new WordMeaningView("垂れる", "たれる", "動詞", "bow", ""),
            };
            popup.ShowResult("頭を垂れる", "bow", "", new ScreenRect(100, 100, 120, 30), members, "こうべを たれる");

            var headingButton = Assert.IsType<Button>(popup.FindName("HeadingSpeakButton"));
            var firstSynth = synth.QueuePendingSynthesis();
            ClickButton(popup, headingButton);
            Assert.True(SpeakerButtonState.GetIsLoading(headingButton));

            popup.HidePopup();
            Assert.False(SpeakerButtonState.GetIsLoading(headingButton));
            firstSynth.SetResult([1, 2, 3, 4]);
            Pump();
            Assert.False(SpeakerButtonState.GetIsLoading(headingButton));

            // Reopen and click a member word button, then replace DataContext via RefreshGroupContent.
            popup.ShowResult("頭を垂れる", "bow", "", new ScreenRect(100, 100, 120, 30), members, "こうべを たれる");
            var sentenceButton = Assert.IsType<Button>(popup.FindName("SentenceSpeakButton"));
            var quickSentenceButton = Assert.IsType<Button>(popup.FindName("QuickSentenceSpeakButton"));
            var ankiButton = Assert.IsType<Button>(popup.FindName("AnkiAddButton"));
            var oldMemberButton = FindButtons(popup).First(b => !ReferenceEquals(b, headingButton) && !ReferenceEquals(b, sentenceButton) && !ReferenceEquals(b, quickSentenceButton) && !ReferenceEquals(b, ankiButton));

            var memberSynth = synth.QueuePendingSynthesis();
            ClickButton(popup, oldMemberButton);
            Assert.True(SpeakerButtonState.GetIsLoading(oldMemberButton));

            var updatedMembers = new[]
            {
                new WordMeaningView("頭", "こうべ", "名詞", "head (updated)", ""),
            };
            Assert.True(popup.RefreshGroupContent("頭を垂れる", "bow (updated)", "", updatedMembers, "こうべを たれる", null));
            Pump();

            Assert.False(SpeakerButtonState.GetIsLoading(oldMemberButton));
            memberSynth.SetResult([1, 2, 3, 4]);
            Pump();
        }
        finally { popup.Close(); }
    });

    [Fact]
    public Task Quick_read_sentence_button_plays_without_expanding_translation_and_spins_only_its_icon() => RunSta(() =>
    {
        var synth = new StubSynthesizer { IsAvailable = true };
        var player = new StubPlayer();
        using var coordinator = new SpeechPlaybackCoordinator(synth, player, new SpeechPreferences(new MemorySettings()), new SilentLogger());
        var popup = new PhrasePopup(windowRegistry: new OverlayWindowRegistry(), nativeHost: Win32OverlayNativeHost.Instance, speech: coordinator);
        try
        {
            var word = new WordMeaningView("友達", "ともだち", "名詞", "friend", "");
            var sentence = new SentenceTranslation("s1", "友達は学校へ行く。", "English", true, "A friend goes to school.");
            var sentenceUtterance = new SpeechUtterance("友達は学校へ行く。", [
                new([new("ト"), new("モ"), new("ダ"), new("チ"), new("ワ")], 0),
                new([new("ガ"), new("ッ"), new("コ"), new("ー"), new("エ")], 0),
            ]);
            popup.ShowWordMeaning(word, new ScreenRect(100, 100, 80, 30), sentence, sentenceUtterance: sentenceUtterance);

            var toggle = Assert.IsType<ToggleButton>(popup.FindName("TranslationButton"));
            var translationContent = Assert.IsType<StackPanel>(popup.FindName("SentenceTranslationContent"));
            var quickButton = Assert.IsType<Button>(popup.FindName("QuickSentenceSpeakButton"));
            var headingButton = Assert.IsType<Button>(popup.FindName("HeadingSpeakButton"));
            var innerSentenceButton = Assert.IsType<Button>(popup.FindName("SentenceSpeakButton"));

            var synthGate = synth.QueuePendingSynthesis();
            var firstPlayback = player.QueuePendingPlayback();

            ClickButton(popup, quickButton);
            Assert.False(toggle.IsChecked);
            Assert.Equal(Visibility.Collapsed, translationContent.Visibility);
            Assert.True(SpeakerButtonState.GetIsLoading(quickButton));
            Assert.False(SpeakerButtonState.GetIsLoading(headingButton));
            Assert.False(SpeakerButtonState.GetIsLoading(innerSentenceButton));
            AssertSpinnerVisibility(quickButton, expectLoading: true);

            synthGate.SetResult([1, 2, 3, 4]);
            PumpUntil(firstPlayback.Started.Task);
            Assert.False(SpeakerButtonState.GetIsLoading(quickButton));
            AssertSpinnerVisibility(quickButton, expectLoading: false);
            Assert.Contains("トモダチワ'/ガッコオエ'", synth.SynthesizedKana);

            firstPlayback.Release.SetResult();
            PumpUntil(firstPlayback.Completed.Task);

            // Second click hits the cache and must never flash the spinner.
            var sawLoading = false;
            var secondPlayback = player.QueuePendingPlayback();
            var descriptor = System.ComponentModel.DependencyPropertyDescriptor.FromProperty(SpeakerButtonState.IsLoadingProperty, typeof(Button));
            EventHandler onLoadingChanged = (_, _) =>
            {
                if (SpeakerButtonState.GetIsLoading(quickButton))
                    sawLoading = true;
            };
            descriptor.AddValueChanged(quickButton, onLoadingChanged);
            try
            {
                ClickButton(popup, quickButton);
                PumpUntil(secondPlayback.Started.Task);
                Assert.False(sawLoading);
                Assert.False(SpeakerButtonState.GetIsLoading(quickButton));
                Assert.Single(synth.SynthesizedKana);

                secondPlayback.Release.SetResult();
                PumpUntil(secondPlayback.Completed.Task);
            }
            finally
            {
                descriptor.RemoveValueChanged(quickButton, onLoadingChanged);
            }

            // Inner speaker button inside the expanded translation remains functional.
            ClickButton(popup, toggle);
            Assert.True(toggle.IsChecked);
            Assert.Equal(Visibility.Visible, translationContent.Visibility);
            var thirdPlayback = player.QueueImmediatePlayback();
            ClickButton(popup, innerSentenceButton);
            PumpUntil(thirdPlayback.Completed.Task);
            Assert.Equal(3, player.PlayCount);
        }
        finally { popup.Close(); }
    });

    [Fact]
    public Task Quick_read_sentence_button_when_unavailable_navigates_to_speech_settings_and_hides_popup() => RunSta(() =>
    {
        var synth = new StubSynthesizer { IsAvailable = false };
        var player = new StubPlayer();
        var navigator = new RecordingNavigator();
        using var coordinator = new SpeechPlaybackCoordinator(synth, player, new SpeechPreferences(new MemorySettings()), new SilentLogger());
        var popup = new PhrasePopup(
            windowRegistry: new OverlayWindowRegistry(),
            nativeHost: Win32OverlayNativeHost.Instance,
            speech: coordinator,
            settingsNavigator: navigator);
        try
        {
            var word = new WordMeaningView("友達", "ともだち", "名詞", "friend", "");
            var sentence = new SentenceTranslation("s1", "友達は学校へ行く。", "English", true, "A friend goes to school.");
            popup.ShowWordMeaning(word, new ScreenRect(100, 100, 80, 30), sentence);

            var quickButton = Assert.IsType<Button>(popup.FindName("QuickSentenceSpeakButton"));
            ClickButton(popup, quickButton);

            Assert.Equal([SettingsSection.SpeechVoicePack], navigator.Navigated);
            Assert.False(popup.IsVisible);
            Assert.Empty(synth.SynthesizedKana);
        }
        finally { popup.Close(); }
    });

    [Fact]
    public Task Quick_read_sentence_button_stays_visible_left_aligned_and_plays_when_translation_disabled() => RunSta(() =>
    {
        var synth = new StubSynthesizer { IsAvailable = true };
        var player = new StubPlayer();
        using var coordinator = new SpeechPlaybackCoordinator(synth, player, new SpeechPreferences(new MemorySettings()), new SilentLogger());
        var popup = new PhrasePopup(windowRegistry: new OverlayWindowRegistry(), nativeHost: Win32OverlayNativeHost.Instance, speech: coordinator);
        try
        {
            var word = new WordMeaningView("友達", "ともだち", "名詞", "friend", "");
            var sentence = new SentenceTranslation("s1", "友達は学校へ行く。", "English", true, "A friend goes to school.");
            var sentenceUtterance = new SpeechUtterance("友達は学校へ行く。", [
                new([new("ト"), new("モ"), new("ダ"), new("チ"), new("ワ")], 0),
                new([new("ガ"), new("ッ"), new("コ"), new("ー"), new("エ")], 0),
            ]);
            popup.ShowWordMeaning(word, new ScreenRect(100, 100, 80, 30), sentence, sentenceUtterance: sentenceUtterance);

            var actionRow = Assert.IsType<Grid>(popup.FindName("SentenceActionRow"));
            var toggle = Assert.IsType<ToggleButton>(popup.FindName("TranslationButton"));
            var translationContent = Assert.IsType<StackPanel>(popup.FindName("SentenceTranslationContent"));
            var quickButton = Assert.IsType<Button>(popup.FindName("QuickSentenceSpeakButton"));

            popup.UpdateLayout();
            Assert.Equal(toggle.ActualHeight, quickButton.ActualHeight, precision: 1);
            Assert.True(quickButton.TranslatePoint(new Point(), actionRow).X > toggle.TranslatePoint(new Point(), actionRow).X);

            popup.SetSentenceTranslationEnabled(false);
            popup.UpdateLayout();

            Assert.Equal(Visibility.Collapsed, toggle.Visibility);
            Assert.Equal(Visibility.Collapsed, translationContent.Visibility);
            Assert.Equal(Visibility.Visible, quickButton.Visibility);
            Assert.Equal(0, Grid.GetColumn(quickButton));
            Assert.InRange(quickButton.TranslatePoint(new Point(), actionRow).X, 0, 1);

            var playback = player.QueueImmediatePlayback();
            ClickButton(popup, quickButton);
            PumpUntil(playback.Completed.Task);
            Assert.Contains("トモダチワ'/ガッコオエ'", synth.SynthesizedKana);
            Assert.Equal(1, player.PlayCount);

            // Re-enabling places the quick button back to the right of TranslationButton at the same height.
            popup.SetSentenceTranslationEnabled(true);
            popup.UpdateLayout();
            Assert.Equal(Visibility.Visible, toggle.Visibility);
            Assert.Equal(1, Grid.GetColumn(quickButton));
            Assert.True(quickButton.TranslatePoint(new Point(), actionRow).X > toggle.TranslatePoint(new Point(), actionRow).X);
            Assert.Equal(toggle.ActualHeight, quickButton.ActualHeight, precision: 1);
        }
        finally { popup.Close(); }
    });

    [Fact]
    public Task Quick_read_sentence_button_is_disabled_without_utterance_and_hit_tests_icon_and_text() => RunSta(() =>
    {
        var synth = new StubSynthesizer { IsAvailable = true };
        var player = new StubPlayer();
        using var coordinator = new SpeechPlaybackCoordinator(synth, player, new SpeechPreferences(new MemorySettings()), new SilentLogger());
        var popup = new PhrasePopup(windowRegistry: new OverlayWindowRegistry(), nativeHost: Win32OverlayNativeHost.Instance, speech: coordinator);
        try
        {
            var word = new WordMeaningView("友達", "ともだち", "名詞", "friend", "");
            var sentenceUtterance = new SpeechUtterance("友達。", [new([new("ト"), new("モ"), new("ダ"), new("チ")], 0)]);
            popup.ShowWordMeaning(word, new ScreenRect(100, 100, 80, 30), sentenceUtterance: null);
            var quickButton = Assert.IsType<Button>(popup.FindName("QuickSentenceSpeakButton"));
            Assert.False(quickButton.IsEnabled);
            Assert.InRange(quickButton.Opacity, 0.35, 0.41);
            Assert.Same(System.Windows.Input.Cursors.Arrow, quickButton.Cursor);

            popup.ShowWordMeaning(word, new ScreenRect(100, 100, 80, 30), sentenceUtterance: sentenceUtterance);
            popup.UpdateLayout();
            Assert.True(quickButton.IsEnabled);
            Assert.Equal(1.0, quickButton.Opacity);
            Assert.Same(System.Windows.Input.Cursors.Hand, quickButton.Cursor);

            var layout = Assert.IsType<Grid>(popup.FindName("PopupLayout"));
            var icon = FindNamedElement<FrameworkElement>(quickButton, "SpeakerGlyph");
            var label = FindDescendantTextBlock(quickButton, "Read sentence");
            Assert.NotNull(icon);
            Assert.NotNull(label);

            var iconCenter = icon.TranslatePoint(new Point(icon.ActualWidth / 2, icon.ActualHeight / 2), layout);
            var labelCenter = label.TranslatePoint(new Point(label.ActualWidth / 2, label.ActualHeight / 2), layout);
            Assert.Same(quickButton, FindAncestorButtonBase(VisualTreeHelper.HitTest(layout, iconCenter)?.VisualHit));
            Assert.Same(quickButton, FindAncestorButtonBase(VisualTreeHelper.HitTest(layout, labelCenter)?.VisualHit));
        }
        finally { popup.Close(); }
    });

    private static TextBlock? FindDescendantTextBlock(DependencyObject root, string text)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is TextBlock block && string.Equals(block.Text, text, StringComparison.Ordinal))
                return block;
            if (FindDescendantTextBlock(child, text) is { } nested)
                return nested;
        }
        return null;
    }

    private static ButtonBase? FindAncestorButtonBase(DependencyObject? hit)
    {
        while (hit is not null)
        {
            if (hit is ButtonBase button)
                return button;
            hit = VisualTreeHelper.GetParent(hit);
        }
        return null;
    }

    private static void ClickButton(PhrasePopup popup, ButtonBase button)
    {
        Assert.True(popup.HandleButtonMouseInput(PopupMouseEventKind.LeftButtonDown, true, button));
        Assert.True(popup.HandleButtonMouseInput(PopupMouseEventKind.LeftButtonUp, true, button));
        Pump();
    }

    private static void AssertSpinnerVisibility(Button button, bool expectLoading)
    {
        button.ApplyTemplate();
        Pump();
        var speakerGlyph = FindNamedElement<FrameworkElement>(button, "SpeakerGlyph");
        var spinnerGlyph = FindNamedElement<FrameworkElement>(button, "SpinnerGlyph");
        Assert.NotNull(speakerGlyph);
        Assert.NotNull(spinnerGlyph);
        Assert.Equal(expectLoading ? Visibility.Collapsed : Visibility.Visible, speakerGlyph.Visibility);
        Assert.Equal(expectLoading ? Visibility.Visible : Visibility.Collapsed, spinnerGlyph.Visibility);
    }

    private static T? FindNamedElement<T>(DependencyObject root, string name) where T : FrameworkElement
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T typed && string.Equals(typed.Name, name, StringComparison.Ordinal))
                return typed;
            if (FindNamedElement<T>(child, name) is { } nested)
                return nested;
        }
        return null;
    }

    private static IEnumerable<Button> FindButtons(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is Button button)
                yield return button;
            foreach (var nested in FindButtons(child))
                yield return nested;
        }
    }

    private static void Pump()
        => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);

    private static void PumpUntil(Task target)
    {
        if (target.IsCompleted)
        {
            Pump();
            return;
        }

        var frame = new DispatcherFrame();
        var dispatcher = Dispatcher.CurrentDispatcher;
        _ = target.ContinueWith(
            _ => dispatcher.BeginInvoke(() => frame.Continue = false),
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
        Dispatcher.PushFrame(frame);
        Pump();
    }

    private static Task RunSta(Action action)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { action(); completion.SetResult(); }
            catch (Exception ex) { completion.SetException(ex); }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    private sealed class StubSynthesizer : ISpeechSynthesizer
    {
        private readonly Queue<TaskCompletionSource<byte[]>> _pending = new();
        public bool IsAvailable { get; set; }
        public List<string> SynthesizedKana { get; } = [];
        public event EventHandler? AvailabilityChanged;

        public TaskCompletionSource<byte[]> QueuePendingSynthesis()
        {
            var tcs = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pending.Enqueue(tcs);
            return tcs;
        }

        public void SetAvailable(bool value)
        {
            IsAvailable = value;
            AvailabilityChanged?.Invoke(this, EventArgs.Empty);
        }

        public Task<byte[]> SynthesizeWavAsync(SpeechUtterance utterance, int styleId, CancellationToken cancellationToken = default)
        {
            SynthesizedKana.Add(VoicevoxKanaSerializer.Serialize(utterance));
            if (_pending.Count > 0)
                return _pending.Dequeue().Task.WaitAsync(cancellationToken);
            return Task.FromResult<byte[]>([1, 2, 3, 4]);
        }
    }

    private sealed class PendingPlayback(bool autoRelease)
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Completed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool AutoRelease { get; } = autoRelease;
    }

    private sealed class StubPlayer : IAudioPlayer
    {
        private readonly Queue<PendingPlayback> _pending = new();
        public int PlayCount { get; private set; }

        public PendingPlayback QueuePendingPlayback()
        {
            var entry = new PendingPlayback(autoRelease: false);
            _pending.Enqueue(entry);
            return entry;
        }

        public PendingPlayback QueueImmediatePlayback()
        {
            var entry = new PendingPlayback(autoRelease: true);
            _pending.Enqueue(entry);
            return entry;
        }

        public async Task PlayWavAsync(byte[] wavBytes, CancellationToken cancellationToken = default)
        {
            PlayCount++;
            var entry = _pending.Count > 0 ? _pending.Dequeue() : new PendingPlayback(autoRelease: true);
            entry.Started.TrySetResult();
            try
            {
                if (!entry.AutoRelease)
                    await entry.Release.Task.WaitAsync(cancellationToken);
            }
            finally
            {
                entry.Completed.TrySetResult();
            }
        }

        public void Stop() { }
    }

    private sealed class MemorySettings : ISettingsService
    {
        private readonly Dictionary<string, string?> _values = [];
        public string? GetValue(string key) => _values.GetValueOrDefault(key);
        public void SetValue(string key, string? value) => _values[key] = value;
        public IReadOnlyDictionary<string, string?> GetSnapshot(IEnumerable<string> keys)
            => keys.ToDictionary(key => key, key => _values.GetValueOrDefault(key));
        public bool TryUpdate(IReadOnlyDictionary<string, string?> expected, IReadOnlyDictionary<string, string?> changes)
        {
            foreach (var (key, value) in changes)
                _values[key] = value;
            return true;
        }
    }

    private sealed class SilentLogger : ILogger
    {
        public void Log(LogLevel level, Exception? exception, string message, params object[] args) { }
    }

    private sealed class RecordingNavigator : IAssetSettingsNavigator
    {
        public List<SettingsSection> Navigated { get; } = [];
        public void NavigateTo(SettingsSection section) => Navigated.Add(section);
    }
}
