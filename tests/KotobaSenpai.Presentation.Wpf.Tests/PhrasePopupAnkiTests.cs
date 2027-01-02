using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using KotobaSenpai.Core.Anki;
using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.Japanese;
using KotobaSenpai.Core.Localization;
using KotobaSenpai.Core.Overlay;
using KotobaSenpai.Core.PhraseAnalysis;
using KotobaSenpai.Core.Settings;
using KotobaSenpai.Core.TargetWindow;
using KotobaSenpai.Platform.Windows.Overlay;
using KotobaSenpai.Presentation.Wpf.Overlay;

namespace KotobaSenpai.Presentation.Wpf.Tests;

public sealed class PhrasePopupAnkiTests
{
    [Fact]
    public Task Anki_button_stays_synced_with_availability_after_export_and_shows_disabled_tooltip() => RunSta(() =>
    {
        var settings = new MemorySettings();
        var prefs = new AnkiConnectPreferences(settings);
        prefs.Save(new AnkiConnectConfiguration
        {
            Enabled = true,
            DeckName = "Mining",
            ModelName = "Basic",
            WordField = "Word",
        });
        var client = new ControlledAnkiClient();
        var coordinator = new AnkiExportCoordinator(prefs, client);
        var popup = new PhrasePopup(windowRegistry: new OverlayWindowRegistry(), nativeHost: Win32OverlayNativeHost.Instance, anki: coordinator);
        try
        {
            popup.ShowWordMeaning(new WordMeaningView("橋", "はし", "Noun", "bridge", ""), new ScreenRect(100, 100, 60, 25));
            var addButton = Assert.IsType<Button>(popup.FindName("AnkiAddButton"));
            Assert.True(addButton.IsEnabled);
            Assert.True(ToolTipService.GetShowOnDisabled(addButton));

            addButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump();
            Assert.True(addButton.IsEnabled);
            Assert.Equal("Added to Anki", Assert.IsType<TextBlock>(popup.FindName("AnkiStatusText")).Text);

            // Toggling AnkiConnect off must still disable the button even after a prior export.
            prefs.Update(c => c with { Enabled = false });
            Pump();
            Assert.False(addButton.IsEnabled);
            Assert.Contains("Settings → AnkiConnect", Assert.IsType<string>(addButton.ToolTip), StringComparison.Ordinal);

            prefs.Update(c => c with { Enabled = true });
            Pump();
            Assert.True(addButton.IsEnabled);
        }
        finally { popup.Close(); }
    });

    [Fact]
    public Task ShowWordMeaning_exports_known_pitch_sentence_meaning_grammar_and_screenshot() => RunSta(() =>
    {
        var prefs = CreateConfiguredPreferences(screenshotField: "Image");
        var client = new ControlledAnkiClient();
        var screenshotProvider = new StubScreenshotProvider(new AnkiScreenshotData("bridge.png", "AQID"));
        var coordinator = new AnkiExportCoordinator(prefs, client, screenshotProvider);
        var popup = new PhrasePopup(windowRegistry: new OverlayWindowRegistry(), nativeHost: Win32OverlayNativeHost.Instance, anki: coordinator);
        try
        {
            var knownWord = new WordMeaningView("橋", "はし", "Noun", "Bridge", "Used for crossing")
            {
                LexicalPitch = new LexicalPitch([new("橋", "はし", [2])]),
            };
            var sentence = new SentenceTranslation("s1", "橋を渡る。", "English", true, "Cross the bridge.");
            popup.ShowWordMeaning(knownWord, new ScreenRect(100, 100, 60, 25), sentence: sentence);

            var addButton = Assert.IsType<Button>(popup.FindName("AnkiAddButton"));
            Assert.True(addButton.IsEnabled);
            Assert.Equal("Add this word to Anki", addButton.ToolTip);

            addButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            PumpUntil(() => addButton.IsEnabled);

            var note = Assert.IsType<AnkiNotePayload>(client.LastAddedNote);
            Assert.Equal("橋", note.Fields["Word"]);
            Assert.Equal("はし", note.Fields["Reading"]);
            Assert.Equal("[2] LH↓", note.Fields["Pitch"]);
            Assert.Equal("橋を渡る。", note.Fields["Sentence"]);
            Assert.Equal("Bridge<br><br>Used for crossing", note.Fields["Meaning"]);
            Assert.Equal("<img src=\"bridge.png\">", note.Fields["Image"]);
            Assert.Equal("Added to Anki", Assert.IsType<TextBlock>(popup.FindName("AnkiStatusText")).Text);
        }
        finally { popup.Close(); }
    });

    [Fact]
    public Task Unknown_pitch_ShowWordWithoutMeaning_and_ShowResult_export_expected_payloads() => RunSta(() =>
    {
        var prefs = CreateConfiguredPreferences();
        var client = new ControlledAnkiClient();
        var coordinator = new AnkiExportCoordinator(prefs, client);
        var popup = new PhrasePopup(windowRegistry: new OverlayWindowRegistry(), nativeHost: Win32OverlayNativeHost.Instance, anki: coordinator);
        try
        {
            var addButton = Assert.IsType<Button>(popup.FindName("AnkiAddButton"));
            var sentence = new SentenceTranslation("s1", "猫がいる。", "English", true, "There is a cat.");

            // Unknown pitch must export empty string (omitted field), never "pitch unknown".
            popup.ShowWordMeaning(new WordMeaningView("猫", "ねこ", "Noun", "Cat", ""), new ScreenRect(100, 100, 60, 25), sentence: sentence);
            addButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump();
            var unknownNote = Assert.IsType<AnkiNotePayload>(client.LastAddedNote);
            Assert.Equal("猫", unknownNote.Fields["Word"]);
            Assert.Equal("ねこ", unknownNote.Fields["Reading"]);
            Assert.False(unknownNote.Fields.ContainsKey("Pitch"));
            Assert.Equal("猫がいる。", unknownNote.Fields["Sentence"]);
            Assert.Equal("Cat", unknownNote.Fields["Meaning"]);

            // ShowWordWithoutMeaning omits LLM meaning and grammar.
            popup.ShowWordWithoutMeaning(new WordMeaningView("犬", "いぬ", "Noun", "Unused", "Unused grammar"), new ScreenRect(100, 100, 60, 25), sentence: sentence);
            addButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump();
            var noMeaningNote = Assert.IsType<AnkiNotePayload>(client.LastAddedNote);
            Assert.Equal("犬", noMeaningNote.Fields["Word"]);
            Assert.Equal("いぬ", noMeaningNote.Fields["Reading"]);
            Assert.False(noMeaningNote.Fields.ContainsKey("Meaning"));
            Assert.False(noMeaningNote.Fields.ContainsKey("Pitch"));

            // ShowResult (phrase group) exports heading, reading, sentence, and meaning/grammar.
            popup.ShowResult("食べてみる", "Try eating", "Te-form + miru", new ScreenRect(100, 100, 80, 25), reading: "タベテミル", sentence: sentence);
            addButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump();
            var phraseNote = Assert.IsType<AnkiNotePayload>(client.LastAddedNote);
            Assert.Equal("食べてみる", phraseNote.Fields["Word"]);
            Assert.Equal("たべてみる", phraseNote.Fields["Reading"]);
            Assert.Equal("Try eating<br><br>Te-form + miru", phraseNote.Fields["Meaning"]);
            Assert.Equal("猫がいる。", phraseNote.Fields["Sentence"]);
            Assert.False(phraseNote.Fields.ContainsKey("Pitch"));
        }
        finally { popup.Close(); }
    });

    [Theory]
    [InlineData("duplicate", "Anki_Status_Duplicate", "Already exists in Anki")]
    [InlineData("not-configured", "Anki_Status_NotConfigured", "Select a deck and note type in Settings → AnkiConnect")]
    [InlineData("missing-field", "Anki_Status_MissingField", "Map at least one field in Settings → AnkiConnect")]
    [InlineData("connection-failed", "Anki_Status_ConnectionFailed", "Cannot reach Anki. Keep Anki Desktop open (Step 1/3).")]
    [InlineData("invalid-key", "Anki_Status_InvalidApiKey", "API key mismatch. Check AnkiConnect settings.")]
    [InlineData("addon-missing", "Anki_Status_AddOnMissing", "AnkiConnect not detected. Install add-on 2055492159 (Step 2).")]
    [InlineData("invalid-deck", "Anki_Status_InvalidDeckOrModel", "Selected deck or note type not found. Refresh in Settings.")]
    [InlineData("failed", "Anki_Status_Failed", "Failed to add card to Anki")]
    public Task Anki_status_messages_cover_all_outcomes_and_localization(string outcome, string localizerKey, string fallbackText) => RunSta(() =>
    {
        var prefs = CreateConfiguredPreferences();
        var client = new ControlledAnkiClient();
        switch (outcome)
        {
            case "duplicate":
                client.CanAddHandler = (_, _) => Task.FromResult(AnkiConnectResult<IReadOnlyList<CanAddNoteDetail>>.Success([new CanAddNoteDetail(false)]));
                break;
            case "not-configured":
                prefs.Update(c => c with { DeckName = string.Empty });
                break;
            case "missing-field":
                prefs.Update(c => c with
                {
                    WordField = string.Empty,
                    ReadingField = string.Empty,
                    PitchField = string.Empty,
                    SentenceField = string.Empty,
                    MeaningField = string.Empty,
                    ScreenshotField = string.Empty,
                    WordAudioField = string.Empty,
                    SentenceAudioField = string.Empty,
                });
                break;
            case "connection-failed":
                client.CanAddHandler = (_, _) => Task.FromResult(AnkiConnectResult<IReadOnlyList<CanAddNoteDetail>>.Failure(AnkiErrorCode.ConnectionRefused, "refused"));
                break;
            case "invalid-key":
                client.CanAddHandler = (_, _) => Task.FromResult(AnkiConnectResult<IReadOnlyList<CanAddNoteDetail>>.Failure(AnkiErrorCode.InvalidApiKey, "bad key"));
                break;
            case "addon-missing":
                client.CanAddHandler = (_, _) => Task.FromResult(AnkiConnectResult<IReadOnlyList<CanAddNoteDetail>>.Failure(AnkiErrorCode.AddOnMissing, "missing"));
                break;
            case "invalid-deck":
                client.CanAddHandler = (_, _) => Task.FromResult(AnkiConnectResult<IReadOnlyList<CanAddNoteDetail>>.Failure(AnkiErrorCode.DeckOrModelNotFound, "missing deck"));
                break;
            case "failed":
                client.CanAddHandler = (_, _) => Task.FromResult(AnkiConnectResult<IReadOnlyList<CanAddNoteDetail>>.Failure(AnkiErrorCode.ApiError, "unknown"));
                break;
        }

        // First verify default fallback text without a localizer.
        var coordinator = new AnkiExportCoordinator(prefs, client);
        var defaultPopup = new PhrasePopup(windowRegistry: new OverlayWindowRegistry(), nativeHost: Win32OverlayNativeHost.Instance, anki: coordinator);
        try
        {
            defaultPopup.ShowWordMeaning(new WordMeaningView("桜", "さくら", "Noun", "cherry blossom", ""), new ScreenRect(100, 100, 60, 25));
            Assert.IsType<Button>(defaultPopup.FindName("AnkiAddButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump();
            Assert.Equal(fallbackText, Assert.IsType<TextBlock>(defaultPopup.FindName("AnkiStatusText")).Text);
        }
        finally { defaultPopup.Close(); }

        // Then verify localized strings override the fallback.
        var localizer = new MapLocalizer();
        var localizedPopup = new PhrasePopup(localizer: localizer, windowRegistry: new OverlayWindowRegistry(), nativeHost: Win32OverlayNativeHost.Instance, anki: coordinator);
        try
        {
            localizedPopup.ShowWordMeaning(new WordMeaningView("桜", "さくら", "Noun", "cherry blossom", ""), new ScreenRect(100, 100, 60, 25));
            var button = Assert.IsType<Button>(localizedPopup.FindName("AnkiAddButton"));
            Assert.Equal("LOC:Anki_AddTooltip", button.ToolTip);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump();
            Assert.Equal($"LOC:{localizerKey}", Assert.IsType<TextBlock>(localizedPopup.FindName("AnkiStatusText")).Text);
        }
        finally { localizedPopup.Close(); }
    });

    [Fact]
    public Task SetSentenceTranslationEnabled_does_not_cancel_in_flight_export() => RunSta(() =>
    {
        var prefs = CreateConfiguredPreferences();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<AnkiConnectResult<IReadOnlyList<CanAddNoteDetail>>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var client = new ControlledAnkiClient
        {
            CanAddHandler = async (_, ct) =>
            {
                started.TrySetResult();
                using var registration = ct.Register(() => release.TrySetCanceled(ct));
                return await release.Task;
            },
        };
        var coordinator = new AnkiExportCoordinator(prefs, client);
        var popup = new PhrasePopup(windowRegistry: new OverlayWindowRegistry(), nativeHost: Win32OverlayNativeHost.Instance, anki: coordinator);
        try
        {
            popup.ShowWordMeaning(new WordMeaningView("桜", "さくら", "Noun", "cherry blossom", ""), new ScreenRect(100, 100, 60, 25));
            var addButton = Assert.IsType<Button>(popup.FindName("AnkiAddButton"));

            addButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump();
            Assert.True(started.Task.Wait(TimeSpan.FromSeconds(5)));

            popup.SetSentenceTranslationEnabled(false);
            Pump();
            Assert.False(addButton.IsEnabled);

            release.TrySetResult(AnkiConnectResult<IReadOnlyList<CanAddNoteDetail>>.Success([new CanAddNoteDetail(true)]));
            PumpUntil(() => addButton.IsEnabled);
            Assert.True(addButton.IsEnabled);
            Assert.Equal("Added to Anki", Assert.IsType<TextBlock>(popup.FindName("AnkiStatusText")).Text);
        }
        finally { popup.Close(); }
    });

    [Fact]
    public Task Cross_thread_AvailabilityChanged_updates_button_on_ui_thread() => RunSta(() =>
    {
        var prefs = CreateConfiguredPreferences();
        var coordinator = new AnkiExportCoordinator(prefs, new ControlledAnkiClient());
        var popup = new PhrasePopup(windowRegistry: new OverlayWindowRegistry(), nativeHost: Win32OverlayNativeHost.Instance, anki: coordinator);
        try
        {
            popup.ShowWordMeaning(new WordMeaningView("橋", "はし", "Noun", "bridge", ""), new ScreenRect(100, 100, 60, 25));
            var addButton = Assert.IsType<Button>(popup.FindName("AnkiAddButton"));
            Assert.True(addButton.IsEnabled);

            Task.Run(() => prefs.Update(c => c with { Enabled = false })).Wait(TimeSpan.FromSeconds(5));
            Pump();
            Assert.False(addButton.IsEnabled);
            Assert.Contains("Settings → AnkiConnect", Assert.IsType<string>(addButton.ToolTip), StringComparison.Ordinal);

            Task.Run(() => prefs.Update(c => c with { Enabled = true })).Wait(TimeSpan.FromSeconds(5));
            Pump();
            Assert.True(addButton.IsEnabled);
        }
        finally { popup.Close(); }
    });

    [Fact]
    public Task Closing_popup_cancels_in_flight_export() => RunSta(() =>
    {
        var prefs = CreateConfiguredPreferences();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var client = new ControlledAnkiClient
        {
            CanAddHandler = async (_, ct) =>
            {
                started.TrySetResult();
                try
                {
                    await Task.Delay(Timeout.Infinite, ct);
                }
                catch (OperationCanceledException)
                {
                    cancelled.TrySetResult();
                    throw;
                }
                return AnkiConnectResult<IReadOnlyList<CanAddNoteDetail>>.Success([new CanAddNoteDetail(true)]);
            },
        };
        var coordinator = new AnkiExportCoordinator(prefs, client);
        var popup = new PhrasePopup(windowRegistry: new OverlayWindowRegistry(), nativeHost: Win32OverlayNativeHost.Instance, anki: coordinator);
        popup.ShowWordMeaning(new WordMeaningView("桜", "さくら", "Noun", "cherry blossom", ""), new ScreenRect(100, 100, 60, 25));
        var addButton = Assert.IsType<Button>(popup.FindName("AnkiAddButton"));
        addButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Pump();
        Assert.True(started.Task.Wait(TimeSpan.FromSeconds(5)));

        popup.Close();
        PumpUntil(() => cancelled.Task.IsCompleted);
        Assert.True(cancelled.Task.IsCompleted);
    });

    [Fact]
    public Task HidePopup_lets_in_flight_export_finish_in_background_and_clears_busy_state() => RunSta(() =>
    {
        var settings = new MemorySettings();
        var prefs = new AnkiConnectPreferences(settings);
        prefs.Save(new AnkiConnectConfiguration
        {
            Enabled = true,
            DeckName = "Mining",
            ModelName = "Basic",
            WordField = "Word",
        });
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<AnkiConnectResult<IReadOnlyList<CanAddNoteDetail>>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = false;
        var added = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var client = new ControlledAnkiClient
        {
            CanAddHandler = async (_, ct) =>
            {
                started.TrySetResult();
                using var registration = ct.Register(() =>
                {
                    cancelled = true;
                    release.TrySetCanceled(ct);
                });
                return await release.Task;
            },
            AddNoteHandler = note =>
            {
                added.TrySetResult();
                return Task.FromResult(AnkiConnectResult<long>.Success(101));
            },
        };
        var coordinator = new AnkiExportCoordinator(prefs, client);
        var popup = new PhrasePopup(windowRegistry: new OverlayWindowRegistry(), nativeHost: Win32OverlayNativeHost.Instance, anki: coordinator);
        try
        {
            popup.ShowWordMeaning(new WordMeaningView("桜", "さくら", "Noun", "cherry blossom", ""), new ScreenRect(100, 100, 60, 25));
            var addButton = Assert.IsType<Button>(popup.FindName("AnkiAddButton"));
            Assert.True(addButton.IsEnabled);

            addButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump();
            Assert.True(started.Task.Wait(TimeSpan.FromSeconds(5)));
            Assert.False(addButton.IsEnabled);

            popup.HidePopup();
            Pump();
            Assert.False(cancelled);
            Assert.True(addButton.IsEnabled);
            Assert.Equal(Visibility.Collapsed, Assert.IsType<TextBlock>(popup.FindName("AnkiStatusText")).Visibility);

            release.TrySetResult(AnkiConnectResult<IReadOnlyList<CanAddNoteDetail>>.Success([new CanAddNoteDetail(true)]));
            PumpUntil(() => added.Task.IsCompleted);
            Assert.False(cancelled);
            Assert.Equal("桜", client.LastAddedNote!.Fields["Word"]);
            Assert.Equal(Visibility.Collapsed, Assert.IsType<TextBlock>(popup.FindName("AnkiStatusText")).Visibility);
        }
        finally { popup.Close(); }
    });

    [Fact]
    public Task Overlapping_word_exports_run_independently_and_log_detached_exceptions() => RunSta(() =>
    {
        var prefs = CreateConfiguredPreferences();
        var wordAStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseWordA = new TaskCompletionSource<AnkiConnectResult<IReadOnlyList<CanAddNoteDetail>>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var wordACancelled = false;
        var wordBAdded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var client = new ControlledAnkiClient
        {
            CanAddHandler = async (notes, ct) =>
            {
                if (notes[0].Fields["Word"] == "桜")
                {
                    wordAStarted.TrySetResult();
                    using var reg = ct.Register(() =>
                    {
                        wordACancelled = true;
                        releaseWordA.TrySetCanceled(ct);
                    });
                    return await releaseWordA.Task;
                }
                return AnkiConnectResult<IReadOnlyList<CanAddNoteDetail>>.Success([new CanAddNoteDetail(true)]);
            },
            AddNoteHandler = note =>
            {
                if (note.Fields["Word"] == "猫")
                    wordBAdded.TrySetResult();
                return Task.FromResult(AnkiConnectResult<long>.Success(102));
            },
        };
        var logger = new RecordingLogger();
        var coordinator = new AnkiExportCoordinator(prefs, client, logger: logger);
        var popup = new PhrasePopup(logger: logger, windowRegistry: new OverlayWindowRegistry(), nativeHost: Win32OverlayNativeHost.Instance, anki: coordinator);
        try
        {
            popup.ShowWordMeaning(new WordMeaningView("桜", "さくら", "Noun", "cherry blossom", ""), new ScreenRect(100, 100, 60, 25));
            var addButton = Assert.IsType<Button>(popup.FindName("AnkiAddButton"));
            addButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(wordAStarted.Task.Wait(TimeSpan.FromSeconds(5)));

            // Switching to Word B must not cancel Word A.
            popup.ShowWordMeaning(new WordMeaningView("猫", "ねこ", "Noun", "cat", ""), new ScreenRect(150, 100, 60, 25));
            Pump();
            Assert.False(wordACancelled);
            Assert.True(addButton.IsEnabled);

            addButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            PumpUntil(() => wordBAdded.Task.IsCompleted && addButton.IsEnabled);
            Assert.Equal("Added to Anki", Assert.IsType<TextBlock>(popup.FindName("AnkiStatusText")).Text);
            Assert.False(wordACancelled);

            // Fail detached Word A unexpectedly; popup must catch and log warning without unobserved exception.
            releaseWordA.TrySetException(new InvalidOperationException("detached failure"));
            PumpUntil(() => logger.Warnings.Any(w => w.Contains("detached failure", StringComparison.Ordinal)));
        }
        finally { popup.Close(); }
    });

    [Fact]
    public Task Refresh_methods_update_ExportPitchAccent_when_header_Pitch_is_unchanged_or_empty() => RunSta(() =>
    {
        var popup = new PhrasePopup(windowRegistry: new OverlayWindowRegistry(), nativeHost: Win32OverlayNativeHost.Instance);
        try
        {
            var anchor = new ScreenRect(100, 100, 60, 25);

            // Compound word rendered as component words has empty header Pitch in both snapshots.
            var initialCompound = new WordMeaningView("頭を垂れる", "こうべをたれる", "Idiom", "To bow", "");
            var updatedCompound = new WordMeaningView("頭を垂れる", "こうべをたれる", "Idiom", "To bow", "")
            {
                HasOverriddenReading = true,
                LexicalPitch = new LexicalPitch([new("頭", "こうべ", [0]), new("垂れる", "たれる", [2])], ShowComponentsWhenDistinct: true),
            };
            popup.ShowWordMeaning(initialCompound, anchor);
            Assert.Equal(string.Empty, Assert.IsType<PhrasePopupViewModel>(popup.DataContext).BuildAnkiCardDraft().PitchAccent);
            Assert.True(popup.RefreshWordContent(updatedCompound, null, hasMeaning: true));
            Assert.Equal("[0] LHH | [2] LH↓L", Assert.IsType<PhrasePopupViewModel>(popup.DataContext).BuildAnkiCardDraft().PitchAccent);

            // Phrase group header Pitch is always empty, so member pitch changes must invalidate HasSameContent.
            var memberNoPitch = new WordMeaningView("橋", "はし", "Noun", "bridge", "");
            var memberWithPitch = new WordMeaningView("橋", "はし", "Noun", "bridge", "")
            {
                LexicalPitch = new LexicalPitch([new("橋", "はし", [2])]),
            };
            popup.ShowResult("橋へ", "To the bridge", "", anchor, memberMeanings: [memberNoPitch], reading: "はしへ");
            Assert.Equal(string.Empty, Assert.IsType<PhrasePopupViewModel>(popup.DataContext).BuildAnkiCardDraft().PitchAccent);
            Assert.True(popup.RefreshGroupContent("橋へ", "To the bridge", "", [memberWithPitch], "はしへ", null));
            Assert.Equal("[2] LH↓", Assert.IsType<PhrasePopupViewModel>(popup.DataContext).BuildAnkiCardDraft().PitchAccent);
        }
        finally { popup.Close(); }
    });

    [Fact]
    public async Task Export_settling_after_Close_and_Dispatcher_shutdown_completes_without_ObjectDisposedException()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<AnkiConnectResult<IReadOnlyList<CanAddNoteDetail>>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var staExited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var logger = new RecordingLogger();

        var prefs = CreateConfiguredPreferences();
        var client = new ControlledAnkiClient
        {
            CanAddHandler = async (_, ct) =>
            {
                started.TrySetResult();
                using var registration = ct.Register(() => cancelled.TrySetResult());
                return await release.Task.ConfigureAwait(false);
            },
        };
        var coordinator = new AnkiExportCoordinator(prefs, client, logger: logger);

        var thread = new Thread(() =>
        {
            SynchronizationContext.SetSynchronizationContext(
                new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            try
            {
                var popup = new PhrasePopup(logger: logger, windowRegistry: new OverlayWindowRegistry(), nativeHost: Win32OverlayNativeHost.Instance, anki: coordinator);
                popup.ShowWordMeaning(new WordMeaningView("桜", "さくら", "Noun", "cherry blossom", ""), new ScreenRect(100, 100, 60, 25));
                Assert.IsType<Button>(popup.FindName("AnkiAddButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Pump();
                Assert.True(started.Task.Wait(TimeSpan.FromSeconds(5)));

                // Close cancels _closeCts while the export holds its ref; thread exits and shuts down Dispatcher immediately.
                popup.Close();
                Assert.True(cancelled.Task.Wait(TimeSpan.FromSeconds(5)));
            }
            finally
            {
                Dispatcher.CurrentDispatcher.InvokeShutdown();
                staExited.TrySetResult();
            }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();

        await staExited.Task.WaitAsync(TimeSpan.FromSeconds(5));
        // Now settle the export AFTER both popup.Close() and Dispatcher shutdown; must release ref without throwing ODE.
        release.TrySetResult(AnkiConnectResult<IReadOnlyList<CanAddNoteDetail>>.Success([new CanAddNoteDetail(true)]));
        await Task.Delay(50);
        Assert.DoesNotContain(logger.Warnings, w => w.Contains("ObjectDisposed", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public Task Member_word_Anki_buttons_export_individual_words_with_isolated_status_text() => RunSta(() =>
    {
        var prefs = CreateConfiguredPreferences();
        var addedNotes = new List<AnkiNotePayload>();
        var client = new ControlledAnkiClient
        {
            AddNoteHandler = note =>
            {
                addedNotes.Add(note);
                return Task.FromResult(AnkiConnectResult<long>.Success(addedNotes.Count));
            },
        };
        var coordinator = new AnkiExportCoordinator(prefs, client);
        var popup = new PhrasePopup(windowRegistry: new OverlayWindowRegistry(), nativeHost: Win32OverlayNativeHost.Instance, anki: coordinator);
        try
        {
            var members = new[]
            {
                new WordMeaningView("言いつけて", "イイツケテ", "動詞", "To warn", "Verb te-form")
                {
                    LexicalPitch = new LexicalPitch([new("言いつけて", "いいつけて", [4])]),
                },
                new WordMeaningView("いる", "いる", "動詞", "Be doing", "")
                {
                    LexicalPitch = new LexicalPitch([new("いる", "いる", [0])]),
                },
            };
            var sentence = new SentenceTranslation("s1", "自分に言いつけている。", "English", true, "Telling myself.");
            popup.ShowResult("〜ている", "Continuous state", "V-te + iru", new ScreenRect(100, 100, 120, 30), members, "いいつけている", sentence);

            var memberAddButtons = FindDescendants<Button>(popup, "MemberAnkiAddButton");
            var memberStatuses = FindDescendants<TextBlock>(popup, "MemberAnkiStatusText");
            var headingStatus = Assert.IsType<TextBlock>(popup.FindName("AnkiStatusText"));
            Assert.Equal(2, memberAddButtons.Count);
            Assert.Equal(2, memberStatuses.Count);
            Assert.All(memberAddButtons, button =>
            {
                Assert.True(button.IsEnabled);
                Assert.Equal("Add this word to Anki", button.ToolTip);
            });

            memberAddButtons[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            PumpUntil(() => addedNotes.Count == 1 && memberAddButtons[0].IsEnabled);
            Assert.Equal("言いつけて", addedNotes[0].Fields["Word"]);
            Assert.Equal("いいつけて", addedNotes[0].Fields["Reading"]);
            Assert.Equal("[4] LHHH↓L", addedNotes[0].Fields["Pitch"]);
            Assert.Equal("自分に言いつけている。", addedNotes[0].Fields["Sentence"]);
            Assert.Equal("To warn<br><br>Verb te-form", addedNotes[0].Fields["Meaning"]);
            Assert.Equal("Added to Anki", memberStatuses[0].Text);
            Assert.Equal(Visibility.Visible, memberStatuses[0].Visibility);
            Assert.Equal(Visibility.Collapsed, memberStatuses[1].Visibility);
            Assert.Equal(Visibility.Collapsed, headingStatus.Visibility);

            memberAddButtons[1].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            PumpUntil(() => addedNotes.Count == 2 && memberAddButtons[1].IsEnabled);
            Assert.Equal("いる", addedNotes[1].Fields["Word"]);
            Assert.Equal("いる", addedNotes[1].Fields["Reading"]);
            Assert.Equal("[0] LH", addedNotes[1].Fields["Pitch"]);
            Assert.Equal("Be doing", addedNotes[1].Fields["Meaning"]);
            Assert.Equal("Added to Anki", memberStatuses[1].Text);
            Assert.Equal(Visibility.Collapsed, headingStatus.Visibility);
        }
        finally { popup.Close(); }
    });

    [Fact]
    public Task Member_word_Anki_exports_run_independently_sync_availability_and_survive_HidePopup() => RunSta(() =>
    {
        var prefs = CreateConfiguredPreferences();
        var memberAStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseMemberA = new TaskCompletionSource<AnkiConnectResult<IReadOnlyList<CanAddNoteDetail>>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var memberBAdded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var memberAAdded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var memberACancelled = false;
        var client = new ControlledAnkiClient
        {
            CanAddHandler = async (notes, ct) =>
            {
                if (notes[0].Fields["Word"] == "言いつけて")
                {
                    memberAStarted.TrySetResult();
                    using var reg = ct.Register(() =>
                    {
                        memberACancelled = true;
                        releaseMemberA.TrySetCanceled(ct);
                    });
                    return await releaseMemberA.Task;
                }
                return AnkiConnectResult<IReadOnlyList<CanAddNoteDetail>>.Success([new CanAddNoteDetail(true)]);
            },
            AddNoteHandler = note =>
            {
                if (note.Fields["Word"] == "いる")
                    memberBAdded.TrySetResult();
                else if (note.Fields["Word"] == "言いつけて")
                    memberAAdded.TrySetResult();
                return Task.FromResult(AnkiConnectResult<long>.Success(201));
            },
        };
        var coordinator = new AnkiExportCoordinator(prefs, client);
        var popup = new PhrasePopup(windowRegistry: new OverlayWindowRegistry(), nativeHost: Win32OverlayNativeHost.Instance, anki: coordinator);
        try
        {
            var members = new[]
            {
                new WordMeaningView("言いつけて", "いいつけて", "動詞", "To warn", ""),
                new WordMeaningView("いる", "いる", "動詞", "Be doing", ""),
            };
            popup.ShowResult("〜ている", "Continuous", "", new ScreenRect(100, 100, 120, 30), members, "いいつけている");

            var buttons = FindDescendants<Button>(popup, "MemberAnkiAddButton");
            var statuses = FindDescendants<TextBlock>(popup, "MemberAnkiStatusText");

            // Clicking member A disables only member A; member B remains clickable and exports independently.
            buttons[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump();
            Assert.True(memberAStarted.Task.Wait(TimeSpan.FromSeconds(5)));
            Assert.False(buttons[0].IsEnabled);
            Assert.True(buttons[1].IsEnabled);

            buttons[1].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            PumpUntil(() => memberBAdded.Task.IsCompleted && buttons[1].IsEnabled);
            Assert.Equal("Added to Anki", statuses[1].Text);

            // HidePopup resets member visuals but lets member A finish in background.
            popup.HidePopup();
            Pump();
            Assert.False(memberACancelled);
            Assert.True(buttons[0].IsEnabled);
            Assert.Equal(Visibility.Collapsed, statuses[0].Visibility);
            Assert.Equal(Visibility.Collapsed, statuses[1].Visibility);

            releaseMemberA.TrySetResult(AnkiConnectResult<IReadOnlyList<CanAddNoteDetail>>.Success([new CanAddNoteDetail(true)]));
            PumpUntil(() => memberAAdded.Task.IsCompleted);
            Assert.False(memberACancelled);
            Assert.Equal(Visibility.Collapsed, statuses[0].Visibility);

            // Toggling AnkiConnect off/on updates member buttons and tooltips.
            popup.ShowResult("〜ている", "Continuous", "", new ScreenRect(100, 100, 120, 30), members, "いいつけている");
            prefs.Update(c => c with { Enabled = false });
            Pump();
            buttons = FindDescendants<Button>(popup, "MemberAnkiAddButton");
            Assert.All(buttons, button =>
            {
                Assert.False(button.IsEnabled);
                Assert.Contains("Settings → AnkiConnect", Assert.IsType<string>(button.ToolTip), StringComparison.Ordinal);
            });

            prefs.Update(c => c with { Enabled = true });
            Pump();
            buttons = FindDescendants<Button>(popup, "MemberAnkiAddButton");
            Assert.All(buttons, button => Assert.True(button.IsEnabled));
        }
        finally { popup.Close(); }
    });

    [Fact]
    public Task Closing_popup_cancels_in_flight_member_word_export() => RunSta(() =>
    {
        var prefs = CreateConfiguredPreferences();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var client = new ControlledAnkiClient
        {
            CanAddHandler = async (_, ct) =>
            {
                started.TrySetResult();
                try
                {
                    await Task.Delay(Timeout.Infinite, ct);
                }
                catch (OperationCanceledException)
                {
                    cancelled.TrySetResult();
                    throw;
                }
                return AnkiConnectResult<IReadOnlyList<CanAddNoteDetail>>.Success([new CanAddNoteDetail(true)]);
            },
        };
        var coordinator = new AnkiExportCoordinator(prefs, client);
        var popup = new PhrasePopup(windowRegistry: new OverlayWindowRegistry(), nativeHost: Win32OverlayNativeHost.Instance, anki: coordinator);
        var members = new[]
        {
            new WordMeaningView("言いつけて", "いいつけて", "動詞", "To warn", ""),
        };
        popup.ShowResult("〜ている", "Continuous", "", new ScreenRect(100, 100, 120, 30), members, "いいつけている");
        var button = Assert.Single(FindDescendants<Button>(popup, "MemberAnkiAddButton"));
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Pump();
        Assert.True(started.Task.Wait(TimeSpan.FromSeconds(5)));

        popup.Close();
        PumpUntil(() => cancelled.Task.IsCompleted);
        Assert.True(cancelled.Task.IsCompleted);
    });

    private static List<T> FindDescendants<T>(DependencyObject root, string name) where T : FrameworkElement
    {
        var matches = new List<T>();
        Collect(root, name, matches);
        return matches;

        static void Collect(DependencyObject current, string targetName, List<T> results)
        {
            var count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(current);
            for (var i = 0; i < count; i++)
            {
                var child = System.Windows.Media.VisualTreeHelper.GetChild(current, i);
                if (child is T match && string.Equals(match.Name, targetName, StringComparison.Ordinal))
                    results.Add(match);
                Collect(child, targetName, results);
            }
        }
    }

    private static void Pump()
        => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);

    private static void PumpUntil(Func<bool> condition)
    {
        var deadline = Environment.TickCount64 + 5000;
        while (!condition())
        {
            if (Environment.TickCount64 >= deadline)
                throw new TimeoutException("Timed out waiting for WPF dispatcher condition.");
            Pump();
            Thread.Yield();
        }
    }

    private static Task RunSta(Action action)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            SynchronizationContext.SetSynchronizationContext(
                new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            try { action(); completion.SetResult(); }
            catch (Exception ex) { completion.SetException(ex); }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    private static AnkiConnectPreferences CreateConfiguredPreferences(string screenshotField = "")
    {
        var settings = new MemorySettings();
        var prefs = new AnkiConnectPreferences(settings);
        prefs.Save(new AnkiConnectConfiguration
        {
            Enabled = true,
            DeckName = "Mining",
            ModelName = "Basic",
            WordField = "Word",
            ReadingField = "Reading",
            PitchField = "Pitch",
            SentenceField = "Sentence",
            MeaningField = "Meaning",
            ScreenshotField = screenshotField,
            IncludeScreenshot = !string.IsNullOrEmpty(screenshotField),
        });
        return prefs;
    }

    private sealed class MapLocalizer : IStringLocalizer
    {
        public string Get(string key, params object[] args) => $"LOC:{key}";
        public event EventHandler? CultureChanged { add { } remove { } }
    }

    private sealed class StubScreenshotProvider(AnkiScreenshotData? data) : IAnkiScreenshotProvider
    {
        public IAnkiScreenshotCapture? CaptureCurrentReference()
            => data is null ? null : new CaptureHandle(data);

        private sealed class CaptureHandle(AnkiScreenshotData data) : IAnkiScreenshotCapture
        {
            public AnkiScreenshotData? Encode(AnkiScreenshotQuality quality) => data;
        }
    }

    private sealed class RecordingLogger : KotobaSenpai.Core.Logging.ILogger
    {
        private readonly object _gate = new();
        private readonly List<string> _warnings = [];
        public IReadOnlyList<string> Warnings
        {
            get
            {
                lock (_gate)
                    return _warnings.ToArray();
            }
        }

        public void Log(KotobaSenpai.Core.Logging.LogLevel level, Exception? exception, string message, params object[] args)
        {
            if (level != KotobaSenpai.Core.Logging.LogLevel.Warning)
                return;
            var formatted = args.Length == 0 ? message : string.Format(System.Globalization.CultureInfo.InvariantCulture, message, args);
            lock (_gate)
                _warnings.Add(formatted);
        }
    }

    private sealed class ControlledAnkiClient : IAnkiConnectClient
    {
        public AnkiNotePayload? LastAddedNote { get; private set; }
        public Func<IReadOnlyList<AnkiNotePayload>, CancellationToken, Task<AnkiConnectResult<IReadOnlyList<CanAddNoteDetail>>>>? CanAddHandler { get; set; }
        public Func<AnkiNotePayload, Task<AnkiConnectResult<long>>>? AddNoteHandler { get; set; }

        public Task<AnkiConnectResult<int>> GetVersionAsync(AnkiConnectEndpoint endpoint, CancellationToken cancellationToken = default)
            => Task.FromResult(AnkiConnectResult<int>.Success(6));

        public Task<AnkiConnectResult<IReadOnlyList<string>>> GetDeckNamesAsync(AnkiConnectEndpoint endpoint, CancellationToken cancellationToken = default)
            => Task.FromResult(AnkiConnectResult<IReadOnlyList<string>>.Success(["Mining"]));

        public Task<AnkiConnectResult<IReadOnlyList<string>>> GetModelNamesAsync(AnkiConnectEndpoint endpoint, CancellationToken cancellationToken = default)
            => Task.FromResult(AnkiConnectResult<IReadOnlyList<string>>.Success(["Basic"]));

        public Task<AnkiConnectResult<IReadOnlyList<string>>> GetModelFieldNamesAsync(AnkiConnectEndpoint endpoint, string modelName, CancellationToken cancellationToken = default)
            => Task.FromResult(AnkiConnectResult<IReadOnlyList<string>>.Success(["Word"]));

        public Task<AnkiConnectResult<IReadOnlyList<string>>> GetMediaFilesNamesAsync(AnkiConnectEndpoint endpoint, string pattern, CancellationToken cancellationToken = default)
            => Task.FromResult(AnkiConnectResult<IReadOnlyList<string>>.Success([]));

        public Task<AnkiConnectResult<string>> StoreMediaFileAsync(AnkiConnectEndpoint endpoint, string filename, string base64Data, CancellationToken cancellationToken = default)
            => Task.FromResult(AnkiConnectResult<string>.Success(filename));

        public Task<AnkiConnectResult<IReadOnlyList<bool>>> CanAddNotesAsync(AnkiConnectEndpoint endpoint, IReadOnlyList<AnkiNotePayload> notes, CancellationToken cancellationToken = default)
            => Task.FromResult(AnkiConnectResult<IReadOnlyList<bool>>.Success(notes.Select(_ => true).ToArray()));

        public Task<AnkiConnectResult<IReadOnlyList<CanAddNoteDetail>>> CanAddNotesWithErrorDetailAsync(AnkiConnectEndpoint endpoint, IReadOnlyList<AnkiNotePayload> notes, CancellationToken cancellationToken = default)
            => CanAddHandler is not null
                ? CanAddHandler(notes, cancellationToken)
                : Task.FromResult(AnkiConnectResult<IReadOnlyList<CanAddNoteDetail>>.Success(notes.Select(_ => new CanAddNoteDetail(true)).ToArray()));

        public Task<AnkiConnectResult<long>> AddNoteAsync(AnkiConnectEndpoint endpoint, AnkiNotePayload note, CancellationToken cancellationToken = default)
        {
            LastAddedNote = note;
            return AddNoteHandler is not null
                ? AddNoteHandler(note)
                : Task.FromResult(AnkiConnectResult<long>.Success(99));
        }

        public Task<AnkiConnectResult<bool>> CreateModelAsync(AnkiConnectEndpoint endpoint, AnkiModelCreationPayload model, CancellationToken cancellationToken = default)
            => Task.FromResult(AnkiConnectResult<bool>.Success(true));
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
}
