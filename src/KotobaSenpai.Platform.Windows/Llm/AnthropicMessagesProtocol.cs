using KotobaSenpai.Core.Tokenization;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace KotobaSenpai.Platform.Windows.Llm;

/// <summary>
/// Anthropic Messages protocol: <c>/v1/messages</c>. The forced <c>return_groups</c> tool carries the structured
/// result in <c>content[].tool_use.input</c>; this shape is supported by Anthropic-compatible endpoints that do not
/// implement native <c>output_config.format</c> JSON outputs.
/// </summary>
public sealed class AnthropicMessagesProtocol : ILlmProtocol
{
    public LlmPromptProfile PromptProfile => LlmPromptProfile.AnthropicMessages;

    public string Path => "/v1/messages";

    public void ApplyAuthentication(HttpRequestMessage request, string apiKey)
    {
        request.Headers.TryAddWithoutValidation("x-api-key", apiKey);
        request.Headers.TryAddWithoutValidation("anthropic-version", "2023-06-01");
    }

    // ponytail: fixed cap — group JSON output is tiny, no need to estimate per request; very long segments are backstopped by the PromptBuilder's size limit.
    private const int MaxTokens = 4096;

    public string BuildBody(string systemPrompt, string userContent, string model, bool includeSentenceTranslation = true)
        => BuildBody(new LlmRequestOptions(systemPrompt, userContent, model)
        {
            IncludeSentenceTranslation = includeSentenceTranslation,
        });

    public string BuildBody(LlmRequestOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        // The system prompt and tool schema are identical across requests, so marking them ephemeral lets the provider
        // reuse its KV cache and lowers time-to-first-token.
        var systemBlock = new JsonObject { ["type"] = "text", ["text"] = options.SystemPrompt };
        var tool = new JsonObject
        {
            ["name"] = "return_groups",
            ["description"] = "Return exactly one object with the required groups and words arrays. Copy token IDs exactly from the request.",
            ["input_schema"] = PhraseGroupSchema.ForRequest(options.IncludeSentenceTranslation),
        };
        if (!options.Tuning.DisablePromptCache)
        {
            var ephemeral = new JsonObject { ["type"] = "ephemeral" };
            systemBlock["cache_control"] = ephemeral.DeepClone();
            tool["cache_control"] = ephemeral.DeepClone();
        }

        var payload = new JsonObject
        {
            ["model"] = options.Model,
            ["max_tokens"] = MaxTokens,
            // Keep thinking disabled for a compact, deterministic structured response.
            ["thinking"] = new JsonObject { ["type"] = "disabled" },
            ["system"] = new JsonArray(systemBlock),
            ["messages"] = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = options.UserContent }),
            ["tools"] = new JsonArray(tool),
            ["tool_choice"] = new JsonObject { ["type"] = "tool", ["name"] = "return_groups" },
        };
        return payload.ToJsonString(new JsonSerializerOptions(JsonSerializerDefaults.Web));
    }

    public LlmProtocolTuning? DowngradeTuning(LlmRequestOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return options.Tuning.DisablePromptCache ? null : options.Tuning with { DisablePromptCache = true };
    }

    public JsonElement ExtractGroupsJson(string envelopeJson)
        => ExtractToolInput(envelopeJson).GetProperty("groups").Clone();

    public JsonElement ExtractWordsJson(string envelopeJson)
        => ExtractToolInput(envelopeJson).TryGetProperty("words", out var words) ? words.Clone() : EmptyArray();

    public string? ExtractTranslation(string envelopeJson)
        => PhraseResponseParser.ParseTranslation(ExtractToolInput(envelopeJson));

    private static JsonElement ExtractToolInput(string envelopeJson)
    {
        using var doc = JsonDocument.Parse(envelopeJson);
        if (!doc.RootElement.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Array)
            throw new PhraseResponseException("Response lacks a content array.");

        foreach (var block in content.EnumerateArray())
        {
            if (!block.TryGetProperty("type", out var type) || type.GetString() != "tool_use")
                continue;
            if (!block.TryGetProperty("name", out var name) || name.GetString() != "return_groups")
                continue;
            if (!block.TryGetProperty("input", out var input) || input.ValueKind != JsonValueKind.Object)
                throw new PhraseResponseException("return_groups tool block has no object input.");
            return input.Clone();
        }
        throw new PhraseResponseException("Response lacks a return_groups tool block with structured group data.");
    }

    private static JsonElement EmptyArray() => JsonDocument.Parse("[]").RootElement.Clone();
}
