using System.Text.Json;
using System.Text.Json.Nodes;

namespace KotobaSenpai.Core.Anki;

/// <summary>Serializes AnkiConnect v6 JSON requests and parses responses with typed error classification.</summary>
public static class AnkiConnectJsonProtocol
{
    public static string BuildRequestJson(string action, string? apiKey = null, JsonNode? parameters = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(action);

        var root = new JsonObject
        {
            ["action"] = action,
            ["version"] = AnkiConnectConfiguration.ProtocolVersion,
        };

        if (!string.IsNullOrWhiteSpace(apiKey))
            root["key"] = apiKey.Trim();

        if (parameters is not null)
            root["params"] = parameters;

        return root.ToJsonString();
    }

    public static string BuildModelFieldNamesRequest(string modelName, string? apiKey = null)
        => BuildRequestJson("modelFieldNames", apiKey, new JsonObject { ["modelName"] = modelName });

    public static string BuildGetMediaFilesNamesRequest(string pattern, string? apiKey = null)
        => BuildRequestJson("getMediaFilesNames", apiKey, new JsonObject { ["pattern"] = pattern });

    public static string BuildStoreMediaFileRequest(string filename, string base64Data, string? apiKey = null)
        => BuildRequestJson("storeMediaFile", apiKey, new JsonObject
        {
            ["filename"] = filename,
            ["data"] = base64Data,
        });

    public static string BuildCanAddNotesRequest(IReadOnlyList<AnkiNotePayload> notes, string? apiKey = null)
        => BuildNotesArrayRequest("canAddNotes", notes, apiKey);

    public static string BuildCanAddNotesWithErrorDetailRequest(IReadOnlyList<AnkiNotePayload> notes, string? apiKey = null)
        => BuildNotesArrayRequest("canAddNotesWithErrorDetail", notes, apiKey);

    private static string BuildNotesArrayRequest(string action, IReadOnlyList<AnkiNotePayload> notes, string? apiKey)
    {
        ArgumentNullException.ThrowIfNull(notes);
        var array = new JsonArray();
        foreach (var note in notes)
            array.Add(ToNoteJson(note));

        return BuildRequestJson(action, apiKey, new JsonObject { ["notes"] = array });
    }

    public static string BuildAddNoteRequest(AnkiNotePayload note, string? apiKey = null)
    {
        ArgumentNullException.ThrowIfNull(note);
        return BuildRequestJson("addNote", apiKey, new JsonObject { ["note"] = ToNoteJson(note) });
    }

    public static string BuildCreateModelRequest(AnkiModelCreationPayload payload, string? apiKey = null)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentException.ThrowIfNullOrWhiteSpace(payload.ModelName);

        var fieldsArray = new JsonArray();
        foreach (var field in payload.InOrderFields)
            fieldsArray.Add(field);

        var templatesArray = new JsonArray();
        foreach (var template in payload.CardTemplates)
        {
            templatesArray.Add(new JsonObject
            {
                ["Name"] = template.Name,
                ["Front"] = template.Front,
                ["Back"] = template.Back,
            });
        }

        return BuildRequestJson("createModel", apiKey, new JsonObject
        {
            ["modelName"] = payload.ModelName,
            ["inOrderFields"] = fieldsArray,
            ["css"] = payload.Css,
            ["isCloze"] = payload.IsCloze,
            ["cardTemplates"] = templatesArray,
        });
    }

    public static AnkiConnectResult<int> ParseVersionResponse(string json)
        => ParseResponse(json, node =>
        {
            if (node is JsonValue value && value.TryGetValue<int>(out var version))
            {
                if (version < AnkiConnectConfiguration.ProtocolVersion)
                {
                    return AnkiConnectResult<int>.Failure(
                        AnkiErrorCode.AddOnMissing,
                        $"AnkiConnect v{AnkiConnectConfiguration.ProtocolVersion} or newer is required.");
                }
                return AnkiConnectResult<int>.Success(version);
            }
            return AnkiConnectResult<int>.Failure(
                AnkiErrorCode.AddOnMissing,
                "Unexpected response from endpoint. Ensure AnkiConnect (2055492159) is installed.");
        });

    public static AnkiConnectResult<IReadOnlyList<string>> ParseStringArrayResponse(string json)
        => ParseResponse(json, node =>
        {
            if (node is not JsonArray array)
                return AnkiConnectResult<IReadOnlyList<string>>.Failure(
                    AnkiErrorCode.ApiError,
                    "AnkiConnect returned an invalid list response.");

            var items = new List<string>(array.Count);
            foreach (var item in array)
            {
                if (item is JsonValue val && val.TryGetValue<string>(out var text))
                    items.Add(text);
                else
                    return AnkiConnectResult<IReadOnlyList<string>>.Failure(
                        AnkiErrorCode.ApiError,
                        "AnkiConnect returned an invalid list response.");
            }
            return AnkiConnectResult<IReadOnlyList<string>>.Success(items);
        });

    public static AnkiConnectResult<string> ParseStringResponse(string json)
        => ParseResponse(json, node =>
        {
            if (node is JsonValue value && value.TryGetValue<string>(out var text))
                return AnkiConnectResult<string>.Success(text);
            return AnkiConnectResult<string>.Failure(
                AnkiErrorCode.ApiError,
                "AnkiConnect returned an invalid string response.");
        });

    public static AnkiConnectResult<IReadOnlyList<bool>> ParseBoolArrayResponse(string json)
        => ParseResponse(json, node =>
        {
            if (node is not JsonArray array)
                return AnkiConnectResult<IReadOnlyList<bool>>.Failure(
                    AnkiErrorCode.ApiError,
                    "AnkiConnect returned an invalid boolean list response.");

            var items = new List<bool>(array.Count);
            foreach (var item in array)
            {
                if (item is JsonValue val && val.TryGetValue<bool>(out var flag))
                    items.Add(flag);
                else
                    return AnkiConnectResult<IReadOnlyList<bool>>.Failure(
                        AnkiErrorCode.ApiError,
                        "AnkiConnect returned a non-boolean entry in canAddNotes response.");
            }
            return AnkiConnectResult<IReadOnlyList<bool>>.Success(items);
        });

    public static AnkiConnectResult<IReadOnlyList<CanAddNoteDetail>> ParseCanAddNotesDetailResponse(string json)
        => ParseResponse(json, node =>
        {
            if (node is not JsonArray array)
                return AnkiConnectResult<IReadOnlyList<CanAddNoteDetail>>.Failure(
                    AnkiErrorCode.ApiError,
                    "AnkiConnect returned an invalid canAddNotesWithErrorDetail response.");

            var items = new List<CanAddNoteDetail>(array.Count);
            foreach (var item in array)
            {
                if (item is not JsonObject obj
                    || !obj.TryGetPropertyValue("canAdd", out var canAddNode)
                    || canAddNode is not JsonValue canAddValue
                    || !canAddValue.TryGetValue<bool>(out var canAdd))
                {
                    return AnkiConnectResult<IReadOnlyList<CanAddNoteDetail>>.Failure(
                        AnkiErrorCode.ApiError,
                        "AnkiConnect returned a malformed entry in canAddNotesWithErrorDetail response.");
                }

                string? error = null;
                if (obj.TryGetPropertyValue("error", out var errorNode) && errorNode is not null)
                {
                    if (errorNode is JsonValue errorValue && errorValue.TryGetValue<string>(out var errorText))
                    {
                        error = errorText;
                    }
                    else
                    {
                        return AnkiConnectResult<IReadOnlyList<CanAddNoteDetail>>.Failure(
                            AnkiErrorCode.ApiError,
                            "AnkiConnect returned a non-string error entry in canAddNotesWithErrorDetail response.");
                    }
                }

                items.Add(new CanAddNoteDetail(canAdd, error));
            }
            return AnkiConnectResult<IReadOnlyList<CanAddNoteDetail>>.Success(items);
        });

    public static AnkiConnectResult<long> ParseNoteIdResponse(string json)
        => ParseResponse(json, node =>
        {
            if (node is JsonValue value && value.TryGetValue<long>(out var noteId))
                return AnkiConnectResult<long>.Success(noteId);
            return AnkiConnectResult<long>.Failure(
                AnkiErrorCode.ApiError,
                "AnkiConnect did not return a valid note ID.");
        });

    public static AnkiConnectResult<bool> ParseCreateModelResponse(string json)
        => ParseResponse(json, node =>
        {
            if (node is JsonObject)
                return AnkiConnectResult<bool>.Success(true);
            return AnkiConnectResult<bool>.Failure(
                AnkiErrorCode.ApiError,
                "AnkiConnect did not return a valid note type object.");
        });

    public static AnkiErrorCode ClassifyError(string errorMessage)
    {
        if (string.IsNullOrWhiteSpace(errorMessage))
            return AnkiErrorCode.ApiError;

        var lower = errorMessage.ToLowerInvariant();
        if (lower.Contains("valid api key", StringComparison.Ordinal) || lower.Contains("api key", StringComparison.Ordinal))
            return AnkiErrorCode.InvalidApiKey;
        if (lower.Contains("duplicate", StringComparison.Ordinal))
            return AnkiErrorCode.DuplicateNote;
        // Check "already exists" before DeckOrModelNotFound so "Note type already exists" maps to ModelAlreadyExists.
        if (lower.Contains("already exists", StringComparison.Ordinal))
            return AnkiErrorCode.ModelAlreadyExists;
        if (lower.Contains("deck was not found", StringComparison.Ordinal)
            || lower.Contains("model was not found", StringComparison.Ordinal)
            || lower.Contains("note type", StringComparison.Ordinal))
            return AnkiErrorCode.DeckOrModelNotFound;
        if (lower.Contains("unsupported action", StringComparison.Ordinal))
            return AnkiErrorCode.AddOnMissing;

        return AnkiErrorCode.ApiError;
    }

    private static AnkiConnectResult<T> ParseResponse<T>(string json, Func<JsonNode?, AnkiConnectResult<T>> parseResult)
    {
        if (string.IsNullOrWhiteSpace(json))
            return AnkiConnectResult<T>.Failure(
                AnkiErrorCode.AddOnMissing,
                "Received an empty response. Ensure AnkiConnect (2055492159) is installed and running.");

        JsonObject? root;
        try
        {
            root = JsonNode.Parse(json) as JsonObject;
        }
        catch (JsonException ex)
        {
            return AnkiConnectResult<T>.Failure(
                AnkiErrorCode.AddOnMissing,
                $"Invalid JSON response from AnkiConnect endpoint: {ex.Message}");
        }

        if (root is null || (!root.ContainsKey("result") && !root.ContainsKey("error")))
            return AnkiConnectResult<T>.Failure(
                AnkiErrorCode.AddOnMissing,
                "Endpoint did not return an AnkiConnect response envelope. Ensure AnkiConnect (2055492159) is installed.");

        if (root.TryGetPropertyValue("error", out var errorNode) && errorNode is not null)
        {
            if (errorNode is JsonValue errorValue && errorValue.TryGetValue<string>(out var errorText))
            {
                if (!string.IsNullOrWhiteSpace(errorText))
                    return AnkiConnectResult<T>.Failure(ClassifyError(errorText), errorText);
            }
            else
            {
                return AnkiConnectResult<T>.Failure(
                    AnkiErrorCode.ApiError,
                    "AnkiConnect returned a non-string error value.");
            }
        }

        root.TryGetPropertyValue("result", out var resultNode);
        return parseResult(resultNode);
    }

    private static JsonObject ToNoteJson(AnkiNotePayload note)
    {
        var fieldsObj = new JsonObject();
        foreach (var (key, value) in note.Fields)
            fieldsObj[key] = value;

        var tagsArr = new JsonArray();
        foreach (var tag in note.Tags)
            tagsArr.Add(tag);

        return new JsonObject
        {
            ["deckName"] = note.DeckName,
            ["modelName"] = note.ModelName,
            ["fields"] = fieldsObj,
            ["options"] = new JsonObject
            {
                ["allowDuplicate"] = note.AllowDuplicate,
            },
            ["tags"] = tagsArr,
        };
    }
}
