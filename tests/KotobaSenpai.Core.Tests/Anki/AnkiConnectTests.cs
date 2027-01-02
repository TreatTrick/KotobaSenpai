using System.Text.Json.Nodes;
using KotobaSenpai.Core.Anki;

namespace KotobaSenpai.Core.Tests.Anki;

public sealed class AnkiConnectTests
{
    [Fact]
    public void BuildRequestJson_includes_action_version_and_optional_api_key()
    {
        var withoutKey = JsonNode.Parse(AnkiConnectJsonProtocol.BuildRequestJson("version"))!.AsObject();
        Assert.Equal("version", withoutKey["action"]!.GetValue<string>());
        Assert.Equal(6, withoutKey["version"]!.GetValue<int>());
        Assert.False(withoutKey.ContainsKey("key"));

        var withKey = JsonNode.Parse(AnkiConnectJsonProtocol.BuildRequestJson("deckNames", "  secret-key  "))!.AsObject();
        Assert.Equal("secret-key", withKey["key"]!.GetValue<string>());
    }

    [Fact]
    public void BuildAddNoteRequest_and_BuildCanAddNotesRequest_serialize_expected_envelope()
    {
        var note = new AnkiNotePayload(
            DeckName: "Japanese::Mining",
            ModelName: "Kaishi 1.5k",
            Fields: new Dictionary<string, string>
            {
                ["Word"] = "食べる",
                ["Reading"] = "たべる",
            },
            Tags: ["KotobaSenpai", "anime"],
            AllowDuplicate: false);

        var addNode = JsonNode.Parse(AnkiConnectJsonProtocol.BuildAddNoteRequest(note, "k1"))!.AsObject();
        Assert.Equal("addNote", addNode["action"]!.GetValue<string>());
        Assert.Equal("k1", addNode["key"]!.GetValue<string>());
        Assert.Equal("Japanese::Mining", addNode["params"]!["note"]!["deckName"]!.GetValue<string>());
        Assert.Equal("Kaishi 1.5k", addNode["params"]!["note"]!["modelName"]!.GetValue<string>());
        Assert.Equal("食べる", addNode["params"]!["note"]!["fields"]!["Word"]!.GetValue<string>());
        Assert.False(addNode["params"]!["note"]!["options"]!["allowDuplicate"]!.GetValue<bool>());

        var canAddNode = JsonNode.Parse(AnkiConnectJsonProtocol.BuildCanAddNotesRequest([note]))!.AsObject();
        Assert.Equal("canAddNotes", canAddNode["action"]!.GetValue<string>());
        Assert.Single(canAddNode["params"]!["notes"]!.AsArray());
    }

    [Fact]
    public void Parse_responses_handle_success_and_typed_errors()
    {
        var version = AnkiConnectJsonProtocol.ParseVersionResponse("""{"result": 6, "error": null}""");
        Assert.True(version.IsSuccess);
        Assert.Equal(6, version.Value);

        var decks = AnkiConnectJsonProtocol.ParseStringArrayResponse("""{"result": ["Default", "Mining"], "error": null}""");
        Assert.True(decks.IsSuccess);
        Assert.Equal(["Default", "Mining"], decks.Value!);

        var noteId = AnkiConnectJsonProtocol.ParseNoteIdResponse("""{"result": 148959238923, "error": null}""");
        Assert.True(noteId.IsSuccess);
        Assert.Equal(148959238923L, noteId.Value);

        var flags = AnkiConnectJsonProtocol.ParseBoolArrayResponse("""{"result": [true, false], "error": null}""");
        Assert.True(flags.IsSuccess);
        Assert.Equal([true, false], flags.Value!);

        var badKey = AnkiConnectJsonProtocol.ParseVersionResponse("""{"result": null, "error": "valid api key must be provided"}""");
        Assert.False(badKey.IsSuccess);
        Assert.Equal(AnkiErrorCode.InvalidApiKey, badKey.ErrorCode);

        var duplicate = AnkiConnectJsonProtocol.ParseNoteIdResponse("""{"result": null, "error": "cannot create note because it is a duplicate"}""");
        Assert.False(duplicate.IsSuccess);
        Assert.Equal(AnkiErrorCode.DuplicateNote, duplicate.ErrorCode);

        var missingDeck = AnkiConnectJsonProtocol.ParseNoteIdResponse("""{"result": null, "error": "deck was not found: Foo"}""");
        Assert.False(missingDeck.IsSuccess);
        Assert.Equal(AnkiErrorCode.DeckOrModelNotFound, missingDeck.ErrorCode);

        var nonAnki = AnkiConnectJsonProtocol.ParseVersionResponse("<html>Hello</html>");
        Assert.False(nonAnki.IsSuccess);
        Assert.Equal(AnkiErrorCode.AddOnMissing, nonAnki.ErrorCode);

        var empty = AnkiConnectJsonProtocol.ParseVersionResponse("");
        Assert.False(empty.IsSuccess);
        Assert.Equal(AnkiErrorCode.AddOnMissing, empty.ErrorCode);
    }

    [Fact]
    public void PayloadBuilder_maps_fields_escapes_html_embeds_screenshot_and_dedupes_tags()
    {
        var config = new AnkiConnectConfiguration
        {
            DeckName = "Mining",
            ModelName = "Basic",
            WordField = "Word",
            ReadingField = "Reading",
            PitchField = "Pitch",
            SentenceField = "Sentence",
            MeaningField = "Meaning",
            ScreenshotField = "Image",
            Tags = "KotobaSenpai, anime; kotobasenpai vn",
        };
        var draft = new AnkiCardDraft(
            Word: "<b>猫</b>",
            Reading: "ねこ",
            PitchAccent: "Pitch H-L",
            Sentence: "猫がいる。\n可愛い。",
            Meaning: "cat\n\nnoun",
            ExtraTags: ["ANIME", "jlpt"]);

        var payload = AnkiNotePayloadBuilder.Build(draft, config, "kotobasenpai_card_1.png");

        Assert.Equal("&lt;b&gt;猫&lt;/b&gt;", payload.Fields["Word"]);
        Assert.Equal("ねこ", payload.Fields["Reading"]);
        Assert.Equal("Pitch H-L", payload.Fields["Pitch"]);
        Assert.Equal("猫がいる。<br>可愛い。", payload.Fields["Sentence"]);
        Assert.Equal("cat<br><br>noun", payload.Fields["Meaning"]);
        Assert.Equal("<img src=\"kotobasenpai_card_1.png\">", payload.Fields["Image"]);
        Assert.Equal(["KotobaSenpai", "anime", "vn", "jlpt"], payload.Tags);
    }

    [Fact]
    public void PayloadBuilder_merges_multiple_values_mapped_to_same_field()
    {
        var config = new AnkiConnectConfiguration
        {
            DeckName = "Default",
            ModelName = "Basic",
            WordField = "Front",
            ReadingField = "Front",
            MeaningField = "Back",
            SentenceField = "Back",
        };
        var draft = new AnkiCardDraft("犬", "いぬ", Sentence: "犬が走る。", Meaning: "dog");

        var payload = AnkiNotePayloadBuilder.Build(draft, config);

        Assert.Equal("犬<br>いぬ", payload.Fields["Front"]);
        Assert.Equal("犬が走る。<br>dog", payload.Fields["Back"]);
    }

    [Fact]
    public void BuildScreenshotFileName_sanitizes_invalid_characters_and_generates_unique_suffixes()
    {
        var timestamp = new DateTimeOffset(2026, 12, 30, 12, 34, 56, 789, TimeSpan.Zero);
        var name = AnkiNotePayloadBuilder.BuildScreenshotFileName("a/b:c?d*", timestamp);
        Assert.Matches(@"^kotobasenpai_abcd_20261230_123456_789_[0-9a-f]{6}\.png$", name);

        var firstJapanese = AnkiNotePayloadBuilder.BuildScreenshotFileName("猫", timestamp);
        var secondJapanese = AnkiNotePayloadBuilder.BuildScreenshotFileName("猫", timestamp);
        Assert.Matches(@"^kotobasenpai_card_20261230_123456_789_[0-9a-f]{6}\.png$", firstJapanese);
        Assert.Matches(@"^kotobasenpai_card_20261230_123456_789_[0-9a-f]{6}\.png$", secondJapanese);
        Assert.NotEqual(firstJapanese, secondJapanese);
    }

    [Fact]
    public void Parse_protocol_rejects_version_below_6_non_bool_entries_and_non_string_errors()
    {
        var oldVersion = AnkiConnectJsonProtocol.ParseVersionResponse("""{"result": 5, "error": null}""");
        Assert.False(oldVersion.IsSuccess);
        Assert.Equal(AnkiErrorCode.AddOnMissing, oldVersion.ErrorCode);

        var nonBool = AnkiConnectJsonProtocol.ParseBoolArrayResponse("""{"result": [true, "nope"], "error": null}""");
        Assert.False(nonBool.IsSuccess);
        Assert.Equal(AnkiErrorCode.ApiError, nonBool.ErrorCode);

        var nonStringError = AnkiConnectJsonProtocol.ParseVersionResponse("""{"result": null, "error": {"code": 500}}""");
        Assert.False(nonStringError.IsSuccess);
        Assert.Equal(AnkiErrorCode.ApiError, nonStringError.ErrorCode);

        var nonArrayList = AnkiConnectJsonProtocol.ParseStringArrayResponse("""{"result": "not-an-array", "error": null}""");
        Assert.False(nonArrayList.IsSuccess);
        Assert.Equal(AnkiErrorCode.ApiError, nonArrayList.ErrorCode);

        var nonStringElement = AnkiConnectJsonProtocol.ParseStringArrayResponse("""{"result": ["Default", 42], "error": null}""");
        Assert.False(nonStringElement.IsSuccess);
        Assert.Equal(AnkiErrorCode.ApiError, nonStringElement.ErrorCode);

        var okString = AnkiConnectJsonProtocol.ParseStringResponse("""{"result": "saved.png", "error": null}""");
        Assert.True(okString.IsSuccess);
        Assert.Equal("saved.png", okString.Value);

        var invalidString = AnkiConnectJsonProtocol.ParseStringResponse("""{"result": 123, "error": null}""");
        Assert.False(invalidString.IsSuccess);
        Assert.Equal(AnkiErrorCode.ApiError, invalidString.ErrorCode);

        Assert.Equal(AnkiErrorCode.AddOnMissing, AnkiConnectJsonProtocol.ClassifyError("unsupported action"));
    }

    [Fact]
    public void BuildCreateModelRequest_and_ParseCreateModelResponse_follow_AnkiConnect_v6_contract()
    {
        var payload = KotobaSenpaiAnkiTemplate.CreatePayload();
        Assert.Equal("KotobaSenpai", payload.ModelName);
        Assert.Equal(["Word", "Reading", "Pitch", "Sentence", "Meaning", "Picture"], payload.InOrderFields);
        Assert.False(payload.IsCloze);
        var template = Assert.Single(payload.CardTemplates);
        Assert.Equal("Recognition", template.Name);
        Assert.Contains("{{Word}}", template.Front, StringComparison.Ordinal);
        Assert.Contains("{{#Sentence}}", template.Front, StringComparison.Ordinal);
        Assert.Contains("{{#Picture}}", template.Front, StringComparison.Ordinal);
        Assert.Contains("{{FrontSide}}", template.Back, StringComparison.Ordinal);
        Assert.Contains("<hr id=\"answer\">", template.Back, StringComparison.Ordinal);
        Assert.Contains("{{#Reading}}", template.Back, StringComparison.Ordinal);
        Assert.Contains("{{#Pitch}}", template.Back, StringComparison.Ordinal);
        Assert.Contains("{{#Meaning}}", template.Back, StringComparison.Ordinal);
        Assert.Contains(".card.nightMode", payload.Css, StringComparison.Ordinal);
        Assert.Contains(".card.night_mode", payload.Css, StringComparison.Ordinal);
        Assert.Contains(".nightMode .card", payload.Css, StringComparison.Ordinal);

        var withoutKey = JsonNode.Parse(AnkiConnectJsonProtocol.BuildCreateModelRequest(payload))!.AsObject();
        Assert.Equal("createModel", withoutKey["action"]!.GetValue<string>());
        Assert.Equal(6, withoutKey["version"]!.GetValue<int>());
        Assert.False(withoutKey.ContainsKey("key"));

        var paramsObj = withoutKey["params"]!.AsObject();
        Assert.Equal("KotobaSenpai", paramsObj["modelName"]!.GetValue<string>());
        Assert.False(paramsObj["isCloze"]!.GetValue<bool>());
        Assert.Equal(
            ["Word", "Reading", "Pitch", "Sentence", "Meaning", "Picture"],
            paramsObj["inOrderFields"]!.AsArray().Select(n => n!.GetValue<string>()).ToArray());
        var cardTemplateJson = Assert.Single(paramsObj["cardTemplates"]!.AsArray())!.AsObject();
        Assert.Equal("Recognition", cardTemplateJson["Name"]!.GetValue<string>());
        Assert.True(cardTemplateJson.ContainsKey("Front"));
        Assert.True(cardTemplateJson.ContainsKey("Back"));

        var withKey = JsonNode.Parse(AnkiConnectJsonProtocol.BuildCreateModelRequest(payload, "  secret  "))!.AsObject();
        Assert.Equal("secret", withKey["key"]!.GetValue<string>());

        var ok = AnkiConnectJsonProtocol.ParseCreateModelResponse("""{"result": {"id": 123456, "name": "KotobaSenpai"}, "error": null}""");
        Assert.True(ok.IsSuccess);
        Assert.True(ok.Value);

        var modelExists = AnkiConnectJsonProtocol.ParseCreateModelResponse("""{"result": null, "error": "Model name already exists"}""");
        Assert.False(modelExists.IsSuccess);
        Assert.Equal(AnkiErrorCode.ModelAlreadyExists, modelExists.ErrorCode);

        var noteTypeExists = AnkiConnectJsonProtocol.ParseCreateModelResponse("""{"result": null, "error": "Note type already exists"}""");
        Assert.False(noteTypeExists.IsSuccess);
        Assert.Equal(AnkiErrorCode.ModelAlreadyExists, noteTypeExists.ErrorCode);

        var missingModel = AnkiConnectJsonProtocol.ParseCreateModelResponse("""{"result": null, "error": "Note type was not found"}""");
        Assert.False(missingModel.IsSuccess);
        Assert.Equal(AnkiErrorCode.DeckOrModelNotFound, missingModel.ErrorCode);

        var badKey = AnkiConnectJsonProtocol.ParseCreateModelResponse("""{"result": null, "error": "valid api key must be provided"}""");
        Assert.False(badKey.IsSuccess);
        Assert.Equal(AnkiErrorCode.InvalidApiKey, badKey.ErrorCode);

        var unsupported = AnkiConnectJsonProtocol.ParseCreateModelResponse("""{"result": null, "error": "unsupported action"}""");
        Assert.False(unsupported.IsSuccess);
        Assert.Equal(AnkiErrorCode.AddOnMissing, unsupported.ErrorCode);

        var nonObject = AnkiConnectJsonProtocol.ParseCreateModelResponse("""{"result": true, "error": null}""");
        Assert.False(nonObject.IsSuccess);
        Assert.Equal(AnkiErrorCode.ApiError, nonObject.ErrorCode);

        var nullResult = AnkiConnectJsonProtocol.ParseCreateModelResponse("""{"result": null, "error": null}""");
        Assert.False(nullResult.IsSuccess);
        Assert.Equal(AnkiErrorCode.ApiError, nullResult.ErrorCode);
    }

    [Fact]
    public void ParseCanAddNotesDetailResponse_handles_details_and_rejects_malformed_json()
    {
        var parsed = AnkiConnectJsonProtocol.ParseCanAddNotesDetailResponse(
            """{"result": [{"canAdd": true, "error": null}, {"canAdd": false, "error": "cannot create note because it is a duplicate"}, {"canAdd": false, "error": "cannot create note because it is empty"}], "error": null}""");
        Assert.True(parsed.IsSuccess);
        Assert.Collection(parsed.Value!,
            ok => { Assert.True(ok.CanAdd); Assert.Null(ok.Error); },
            dup => { Assert.False(dup.CanAdd); Assert.Contains("duplicate", dup.Error); },
            empty => { Assert.False(empty.CanAdd); Assert.Contains("empty", empty.Error); });

        var missingCanAdd = AnkiConnectJsonProtocol.ParseCanAddNotesDetailResponse("""{"result": [{"error": "x"}], "error": null}""");
        Assert.False(missingCanAdd.IsSuccess);
        Assert.Equal(AnkiErrorCode.ApiError, missingCanAdd.ErrorCode);

        var nonStringError = AnkiConnectJsonProtocol.ParseCanAddNotesDetailResponse("""{"result": [{"canAdd": false, "error": 123}], "error": null}""");
        Assert.False(nonStringError.IsSuccess);
        Assert.Equal(AnkiErrorCode.ApiError, nonStringError.ErrorCode);

        var nonArray = AnkiConnectJsonProtocol.ParseCanAddNotesDetailResponse("""{"result": "bad", "error": null}""");
        Assert.False(nonArray.IsSuccess);
        Assert.Equal(AnkiErrorCode.ApiError, nonArray.ErrorCode);
    }

    [Fact]
    public void PayloadBuilder_omits_empty_mapped_fields()
    {
        var config = new AnkiConnectConfiguration
        {
            DeckName = "Mining",
            ModelName = "Basic",
            WordField = "Word",
            ReadingField = "Reading",
            PitchField = "Pitch",
        };
        var payload = AnkiNotePayloadBuilder.Build(new AnkiCardDraft("桜", Reading: "   ", PitchAccent: ""), config);

        Assert.Single(payload.Fields);
        Assert.Equal("桜", payload.Fields["Word"]);
        Assert.False(payload.Fields.ContainsKey("Reading"));
        Assert.False(payload.Fields.ContainsKey("Pitch"));
    }

    [Fact]
    public async Task Coordinator_classifies_canAddNotesWithErrorDetail_failures()
    {
        var settings = new DictionarySettingsStub();
        var prefs = new AnkiConnectPreferences(settings);
        prefs.Save(new AnkiConnectConfiguration
        {
            Enabled = true,
            DeckName = "Mining",
            ModelName = "Basic",
            WordField = "Word",
        });

        var client = new FakeAnkiConnectClient();
        var coordinator = new AnkiExportCoordinator(prefs, client);

        client.CanAddDetailResult = AnkiConnectResult<IReadOnlyList<CanAddNoteDetail>>.Success(
            [new CanAddNoteDetail(false, "cannot create note because it is empty")]);
        var emptyResult = await coordinator.AddCardAsync(new AnkiCardDraft("桜"));
        Assert.Equal(AnkiExportStatus.RequestFailed, emptyResult.Status);
        Assert.Equal("cannot create note because it is empty", emptyResult.Detail);

        client.CanAddDetailResult = AnkiConnectResult<IReadOnlyList<CanAddNoteDetail>>.Success(
            [new CanAddNoteDetail(false, "deck was not found: Mining")]);
        var missingDeck = await coordinator.AddCardAsync(new AnkiCardDraft("桜"));
        Assert.Equal(AnkiExportStatus.InvalidDeckOrModel, missingDeck.Status);

        client.CanAddDetailResult = AnkiConnectResult<IReadOnlyList<CanAddNoteDetail>>.Success(
            [new CanAddNoteDetail(false, "cannot create note because it is a duplicate")]);
        var dup = await coordinator.AddCardAsync(new AnkiCardDraft("桜"));
        Assert.Equal(AnkiExportStatus.Duplicate, dup.Status);
    }

    [Fact]
    public async Task Coordinator_returns_MissingFieldMapping_when_all_mapped_values_are_empty()
    {
        var settings = new DictionarySettingsStub();
        var prefs = new AnkiConnectPreferences(settings);
        prefs.Save(new AnkiConnectConfiguration
        {
            Enabled = true,
            DeckName = "Mining",
            ModelName = "Basic",
            WordField = "Word",
            ReadingField = "Reading",
        });

        var client = new FakeAnkiConnectClient();
        var coordinator = new AnkiExportCoordinator(prefs, client);

        var result = await coordinator.AddCardAsync(new AnkiCardDraft("   ", Reading: ""));

        Assert.Equal(AnkiExportStatus.MissingFieldMapping, result.Status);
        Assert.Equal(0, client.CanAddCalls);
        Assert.Equal(0, client.AddNoteCalls);
    }

    [Fact]
    public async Task Preferences_concurrent_Save_and_Update_stay_consistent()
    {
        var settings = new DictionarySettingsStub();
        var prefs = new AnkiConnectPreferences(settings);
        var tasks = new List<Task>();
        for (var i = 0; i < 16; i++)
        {
            var value = i;
            tasks.Add(Task.Run(() =>
            {
                for (var j = 0; j < 25; j++)
                {
                    if ((value + j) % 2 == 0)
                    {
                        prefs.Save(new AnkiConnectConfiguration
                        {
                            DeckName = $"Deck-{value}-{j}",
                            ModelName = $"Model-{value}-{j}",
                        });
                    }
                    else
                    {
                        prefs.Update(c => c with { DeckName = $"Upd-{value}-{j}", ModelName = $"Upd-{value}-{j}" });
                    }
                }
            }));
        }

        await Task.WhenAll(tasks);
        var current = prefs.Current;
        Assert.Equal(current.DeckName.Replace("Deck-", "", StringComparison.Ordinal).Replace("Upd-", "", StringComparison.Ordinal),
            current.ModelName.Replace("Model-", "", StringComparison.Ordinal).Replace("Upd-", "", StringComparison.Ordinal));
    }

    [Fact]
    public void Preferences_persist_and_reload_configuration_and_validate_endpoints()
    {
        Assert.True(AnkiConnectConfiguration.TryValidateEndpointUrl("http://127.0.0.1:8765", out var normalized));
        Assert.Equal("http://127.0.0.1:8765", normalized);
        Assert.True(AnkiConnectConfiguration.TryValidateEndpointUrl("", out normalized));
        Assert.Equal(AnkiConnectConfiguration.DefaultEndpointUrl, normalized);
        Assert.False(AnkiConnectConfiguration.TryValidateEndpointUrl("ftp://127.0.0.1:8765", out _));
        Assert.False(AnkiConnectConfiguration.TryValidateEndpointUrl("not-a-url", out _));

        var settings = new DictionarySettingsStub();
        var prefs = new AnkiConnectPreferences(settings);
        Assert.False(prefs.IsEnabled);
        Assert.Equal(AnkiConnectConfiguration.DefaultEndpointUrl, prefs.Current.EndpointUrl);

        var changedCount = 0;
        prefs.Changed += (_, _) => changedCount++;

        prefs.Save(new AnkiConnectConfiguration
        {
            Enabled = true,
            EndpointUrl = "http://localhost:8765",
            ApiKey = "my-key",
            DeckName = "Mining",
            ModelName = "Basic",
            WordField = "Front",
            MeaningField = "Back",
            IncludeScreenshot = false,
            Tags = "KotobaSenpai test",
        });

        Assert.Equal(1, changedCount);
        var reloaded = new AnkiConnectPreferences(settings).Current;
        Assert.True(reloaded.Enabled);
        Assert.Equal("http://localhost:8765", reloaded.EndpointUrl);
        Assert.Equal("my-key", reloaded.ApiKey);
        Assert.Equal("Mining", reloaded.DeckName);
        Assert.Equal("Basic", reloaded.ModelName);
        Assert.Equal("Front", reloaded.WordField);
        Assert.Equal("Back", reloaded.MeaningField);
        Assert.False(reloaded.IncludeScreenshot);
        Assert.Equal(["KotobaSenpai", "test"], reloaded.ParsedTags);
    }

    [Fact]
    public async Task Coordinator_returns_added_and_uploads_screenshot_when_configured()
    {
        var settings = new DictionarySettingsStub();
        var prefs = new AnkiConnectPreferences(settings);
        prefs.Save(new AnkiConnectConfiguration
        {
            Enabled = true,
            DeckName = "Mining",
            ModelName = "Basic",
            WordField = "Word",
            MeaningField = "Meaning",
            ScreenshotField = "Image",
            IncludeScreenshot = true,
        });

        var client = new FakeAnkiConnectClient();
        var screenshotProvider = new FakeScreenshotProvider(new AnkiScreenshotData("shot.png", "AQID"));
        var coordinator = new AnkiExportCoordinator(prefs, client, screenshotProvider);

        var result = await coordinator.AddCardAsync(new AnkiCardDraft("桜", "さくら", Meaning: "cherry blossom"));

        Assert.Equal(AnkiExportStatus.Added, result.Status);
        Assert.Equal(42L, result.NoteId);
        Assert.Equal(1, client.CanAddCalls);
        Assert.Equal(1, client.StoreMediaCalls);
        Assert.Equal(1, client.AddNoteCalls);
        Assert.Equal("<img src=\"shot.png\">", client.LastAddedNote!.Fields["Image"]);
    }

    [Fact]
    public async Task Coordinator_skips_screenshot_upload_when_note_is_duplicate()
    {
        var settings = new DictionarySettingsStub();
        var prefs = new AnkiConnectPreferences(settings);
        prefs.Save(new AnkiConnectConfiguration
        {
            Enabled = true,
            DeckName = "Mining",
            ModelName = "Basic",
            WordField = "Word",
            ScreenshotField = "Image",
            IncludeScreenshot = true,
        });

        var client = new FakeAnkiConnectClient
        {
            CanAddDetailResult = AnkiConnectResult<IReadOnlyList<CanAddNoteDetail>>.Success([new CanAddNoteDetail(false, "cannot create note because it is a duplicate")]),
        };
        var screenshotProvider = new FakeScreenshotProvider(new AnkiScreenshotData("shot.png", "AQID"));
        var coordinator = new AnkiExportCoordinator(prefs, client, screenshotProvider);

        var result = await coordinator.AddCardAsync(new AnkiCardDraft("桜"));

        Assert.Equal(AnkiExportStatus.Duplicate, result.Status);
        Assert.Equal(0, client.StoreMediaCalls);
        Assert.Equal(0, client.AddNoteCalls);
    }

    [Fact]
    public async Task Coordinator_validates_enabled_deck_model_and_field_mapping()
    {
        var settings = new DictionarySettingsStub();
        var prefs = new AnkiConnectPreferences(settings);
        var client = new FakeAnkiConnectClient();
        var coordinator = new AnkiExportCoordinator(prefs, client);

        Assert.Equal(AnkiExportStatus.Disabled, (await coordinator.AddCardAsync(new AnkiCardDraft("桜"))).Status);

        prefs.Save(new AnkiConnectConfiguration { Enabled = true });
        Assert.Equal(AnkiExportStatus.NotConfigured, (await coordinator.AddCardAsync(new AnkiCardDraft("桜"))).Status);

        prefs.Save(new AnkiConnectConfiguration { Enabled = true, DeckName = "Default", ModelName = "Basic" });
        Assert.Equal(AnkiExportStatus.MissingFieldMapping, (await coordinator.AddCardAsync(new AnkiCardDraft("桜"))).Status);
        Assert.Equal(0, client.CanAddCalls);
    }

    [Theory]
    [InlineData(AnkiErrorCode.ConnectionRefused, AnkiExportStatus.ConnectionFailed)]
    [InlineData(AnkiErrorCode.Timeout, AnkiExportStatus.ConnectionFailed)]
    [InlineData(AnkiErrorCode.InvalidApiKey, AnkiExportStatus.InvalidApiKey)]
    [InlineData(AnkiErrorCode.AddOnMissing, AnkiExportStatus.AddOnMissing)]
    [InlineData(AnkiErrorCode.DeckOrModelNotFound, AnkiExportStatus.InvalidDeckOrModel)]
    [InlineData(AnkiErrorCode.DuplicateNote, AnkiExportStatus.Duplicate)]
    public async Task Coordinator_maps_client_error_codes_to_export_statuses(AnkiErrorCode errorCode, AnkiExportStatus expected)
    {
        var settings = new DictionarySettingsStub();
        var prefs = new AnkiConnectPreferences(settings);
        prefs.Save(new AnkiConnectConfiguration
        {
            Enabled = true,
            DeckName = "Mining",
            ModelName = "Basic",
            WordField = "Word",
        });

        var client = new FakeAnkiConnectClient
        {
            CanAddDetailResult = AnkiConnectResult<IReadOnlyList<CanAddNoteDetail>>.Failure(errorCode, "boom"),
        };
        var coordinator = new AnkiExportCoordinator(prefs, client);

        var result = await coordinator.AddCardAsync(new AnkiCardDraft("桜"));
        Assert.Equal(expected, result.Status);
    }


    [Fact]
    public async Task Coordinator_supports_screenshot_only_field_mapping()
    {
        var settings = new DictionarySettingsStub();
        var prefs = new AnkiConnectPreferences(settings);
        prefs.Save(new AnkiConnectConfiguration
        {
            Enabled = true,
            DeckName = "Mining",
            ModelName = "ImageOnly",
            ScreenshotField = "Image",
            IncludeScreenshot = true,
        });

        var client = new FakeAnkiConnectClient();
        var screenshotProvider = new FakeScreenshotProvider(new AnkiScreenshotData("only_shot.png", "AQID"));
        var coordinator = new AnkiExportCoordinator(prefs, client, screenshotProvider);

        var result = await coordinator.AddCardAsync(new AnkiCardDraft("桜"));

        Assert.Equal(AnkiExportStatus.Added, result.Status);
        Assert.Equal(0, client.CanAddCalls);
        Assert.Equal(1, client.StoreMediaCalls);
        Assert.Equal(1, client.AddNoteCalls);
        Assert.Equal("<img src=\"only_shot.png\">", client.LastAddedNote!.Fields["Image"]);
    }

    [Fact]
    public async Task Coordinator_propagates_cancellation_and_rejects_invalid_endpoint()
    {
        var settings = new DictionarySettingsStub();
        var prefs = new AnkiConnectPreferences(settings);
        prefs.Save(new AnkiConnectConfiguration
        {
            Enabled = true,
            EndpointUrl = "ftp://127.0.0.1:8765",
            DeckName = "Mining",
            ModelName = "Basic",
            WordField = "Word",
        });

        var client = new FakeAnkiConnectClient();
        var coordinator = new AnkiExportCoordinator(prefs, client);

        var invalidEndpoint = await coordinator.AddCardAsync(new AnkiCardDraft("桜"));
        Assert.Equal(AnkiExportStatus.ConnectionFailed, invalidEndpoint.Status);
        Assert.Equal(0, client.CanAddCalls);

        prefs.Update(c => c with { EndpointUrl = AnkiConnectConfiguration.DefaultEndpointUrl });
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        client.OnCanAddAsync = (_, ct) => Task.FromCanceled<AnkiConnectResult<IReadOnlyList<CanAddNoteDetail>>>(ct);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => coordinator.AddCardAsync(new AnkiCardDraft("桜"), cts.Token));
    }

    [Fact]
    public async Task Coordinator_still_adds_card_when_screenshot_upload_fails_and_uses_escaped_returned_filename()
    {
        var settings = new DictionarySettingsStub();
        var prefs = new AnkiConnectPreferences(settings);
        prefs.Save(new AnkiConnectConfiguration
        {
            Enabled = true,
            DeckName = "Mining",
            ModelName = "Basic",
            WordField = "Word",
            ScreenshotField = "Image",
            IncludeScreenshot = true,
        });

        var client = new FakeAnkiConnectClient
        {
            StoreMediaResult = AnkiConnectResult<string>.Failure(AnkiErrorCode.ApiError, "disk full"),
        };
        var screenshotProvider = new FakeScreenshotProvider(new AnkiScreenshotData("shot.png", "AQID"));
        var coordinator = new AnkiExportCoordinator(prefs, client, screenshotProvider);

        var fallbackResult = await coordinator.AddCardAsync(new AnkiCardDraft("桜"));
        Assert.Equal(AnkiExportStatus.Added, fallbackResult.Status);
        Assert.Equal(1, client.StoreMediaCalls);
        Assert.Equal(1, client.AddNoteCalls);
        Assert.False(client.LastAddedNote!.Fields.ContainsKey("Image"));

        client.StoreMediaResult = AnkiConnectResult<string>.Success("renamed\"<shot>.png");
        var renamedResult = await coordinator.AddCardAsync(new AnkiCardDraft("猫"));
        Assert.Equal(AnkiExportStatus.Added, renamedResult.Status);
        Assert.Equal("<img src=\"renamed&quot;&lt;shot&gt;.png\">", client.LastAddedNote!.Fields["Image"]);
    }

    [Fact]
    public void Configuration_Read_applies_defaults_for_missing_or_invalid_values()
    {
        var settings = new DictionarySettingsStub();
        var defaults = AnkiConnectConfiguration.Read(settings);
        Assert.False(defaults.Enabled);
        Assert.True(defaults.IncludeScreenshot);
        Assert.Equal(AnkiConnectConfiguration.DefaultEndpointUrl, defaults.EndpointUrl);
        Assert.Equal(AnkiConnectConfiguration.DefaultTags, defaults.Tags);

        settings.SetValue(AnkiConnectSettingsKeys.Enabled, "not-a-bool");
        settings.SetValue(AnkiConnectSettingsKeys.IncludeScreenshot, "not-a-bool");
        var invalidBools = AnkiConnectConfiguration.Read(settings);
        Assert.False(invalidBools.Enabled);
        Assert.True(invalidBools.IncludeScreenshot);
    }

    private sealed class DictionarySettingsStub : KotobaSenpai.Core.Settings.ISettingsService
    {
        private readonly object _gate = new();
        private readonly Dictionary<string, string?> _values = new(StringComparer.Ordinal);

        public string? GetValue(string key)
        {
            lock (_gate)
                return _values.GetValueOrDefault(key);
        }

        public void SetValue(string key, string? value)
        {
            lock (_gate)
            {
                if (value is null)
                    _values.Remove(key);
                else
                    _values[key] = value;
            }
        }

        public IReadOnlyDictionary<string, string?> GetSnapshot(IEnumerable<string> keys)
        {
            lock (_gate)
                return keys.ToDictionary(key => key, key => _values.GetValueOrDefault(key), StringComparer.Ordinal);
        }

        public bool TryUpdate(IReadOnlyDictionary<string, string?> expected, IReadOnlyDictionary<string, string?> changes)
        {
            lock (_gate)
            {
                foreach (var (key, value) in changes)
                {
                    if (value is null)
                        _values.Remove(key);
                    else
                        _values[key] = value;
                }
                return true;
            }
        }
    }

    private sealed class FakeScreenshotProvider(AnkiScreenshotData? data) : IAnkiScreenshotProvider
    {
        public AnkiScreenshotData? TryCaptureCurrentScreenshot(string word) => data;
    }

    private sealed class FakeAnkiConnectClient : IAnkiConnectClient
    {
        public int CanAddCalls { get; private set; }
        public int StoreMediaCalls { get; private set; }
        public int AddNoteCalls { get; private set; }
        public AnkiNotePayload? LastAddedNote { get; private set; }
        public AnkiConnectResult<IReadOnlyList<bool>> CanAddResult { get; set; } = AnkiConnectResult<IReadOnlyList<bool>>.Success([true]);
        public AnkiConnectResult<IReadOnlyList<CanAddNoteDetail>> CanAddDetailResult { get; set; }
            = AnkiConnectResult<IReadOnlyList<CanAddNoteDetail>>.Success([new CanAddNoteDetail(true)]);
        public AnkiConnectResult<string>? StoreMediaResult { get; set; }
        public Func<IReadOnlyList<AnkiNotePayload>, CancellationToken, Task<AnkiConnectResult<IReadOnlyList<CanAddNoteDetail>>>>? OnCanAddAsync { get; set; }

        public Task<AnkiConnectResult<int>> GetVersionAsync(AnkiConnectEndpoint endpoint, CancellationToken cancellationToken = default)
            => Task.FromResult(AnkiConnectResult<int>.Success(6));

        public Task<AnkiConnectResult<IReadOnlyList<string>>> GetDeckNamesAsync(AnkiConnectEndpoint endpoint, CancellationToken cancellationToken = default)
            => Task.FromResult(AnkiConnectResult<IReadOnlyList<string>>.Success(["Default"]));

        public Task<AnkiConnectResult<IReadOnlyList<string>>> GetModelNamesAsync(AnkiConnectEndpoint endpoint, CancellationToken cancellationToken = default)
            => Task.FromResult(AnkiConnectResult<IReadOnlyList<string>>.Success(["Basic"]));

        public Task<AnkiConnectResult<IReadOnlyList<string>>> GetModelFieldNamesAsync(AnkiConnectEndpoint endpoint, string modelName, CancellationToken cancellationToken = default)
            => Task.FromResult(AnkiConnectResult<IReadOnlyList<string>>.Success(["Word", "Meaning", "Image"]));

        public Task<AnkiConnectResult<string>> StoreMediaFileAsync(AnkiConnectEndpoint endpoint, string filename, string base64Data, CancellationToken cancellationToken = default)
        {
            StoreMediaCalls++;
            return Task.FromResult(StoreMediaResult ?? AnkiConnectResult<string>.Success(filename));
        }

        public Task<AnkiConnectResult<IReadOnlyList<bool>>> CanAddNotesAsync(AnkiConnectEndpoint endpoint, IReadOnlyList<AnkiNotePayload> notes, CancellationToken cancellationToken = default)
        {
            CanAddCalls++;
            return Task.FromResult(CanAddResult);
        }

        public Task<AnkiConnectResult<IReadOnlyList<CanAddNoteDetail>>> CanAddNotesWithErrorDetailAsync(AnkiConnectEndpoint endpoint, IReadOnlyList<AnkiNotePayload> notes, CancellationToken cancellationToken = default)
        {
            CanAddCalls++;
            return OnCanAddAsync is not null ? OnCanAddAsync(notes, cancellationToken) : Task.FromResult(CanAddDetailResult);
        }

        public Task<AnkiConnectResult<long>> AddNoteAsync(AnkiConnectEndpoint endpoint, AnkiNotePayload note, CancellationToken cancellationToken = default)
        {
            AddNoteCalls++;
            LastAddedNote = note;
            return Task.FromResult(AnkiConnectResult<long>.Success(42));
        }

        public Task<AnkiConnectResult<bool>> CreateModelAsync(AnkiConnectEndpoint endpoint, AnkiModelCreationPayload model, CancellationToken cancellationToken = default)
            => Task.FromResult(AnkiConnectResult<bool>.Success(true));
    }
}
