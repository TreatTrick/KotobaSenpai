using KotobaSenpai.Core.Diagnostics;
using KotobaSenpai.Core.PhraseAnalysis;
using KotobaSenpai.Core.WordGrouping;
using KotobaSenpai.Core.Tokenization;
using KotobaSenpai.Core.TargetWindow;
using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.Japanese;
using System.Net;
using System.Text;
using System.Text.Json;
using KotobaSenpai.Core.Localization;
using KotobaSenpai.Core.Llm;
using KotobaSenpai.Core.Settings;
using KotobaSenpai.Platform.Windows.Llm;
using LlmSettingsKeys = KotobaSenpai.Core.Llm.LlmSettingsKeys;

namespace KotobaSenpai.Platform.Windows.Tests;

public sealed class PhrasePromptBuilderTests
{
    private readonly PhrasePromptBuilder _builder = new();

    [Fact]
    public void Body_contains_token_ids_and_metadata_but_no_key_or_offsets()
    {
        var (system, user) = _builder.Build(Request(Segment("あ")));

        Assert.Contains("l0:t0", user);
        Assert.DoesNotContain("apiKey", system + user);
        Assert.DoesNotContain("screenshot", user);
        Assert.DoesNotContain("offset", user);
    }

    [Fact]
    public void Body_does_not_add_local_pitch_metadata_to_provider_content()
    {
        var pitch = new PitchAccentSummary("東京", "とうきょう", 0, 2, "[2] LH↓LL");
        var request = new PhraseAnalysisRequest(
            Guid.Parse("0123456789abcdef0123456789abcdef"),
            "s0",
            "東京",
            [Ref(Token("東京", accent: "2,0"))],
            [new LocalSpanSummary("東京", "とうきょう", "東京", [SentenceTokenId.Parse("l0:t0")], [pitch])]);
        var requestWithoutPitch = new PhraseAnalysisRequest(
            request.RecognitionId, request.SegmentId, request.SegmentText,
            [Ref(Token("東京"))],
            [new LocalSpanSummary("東京", "とうきょう", "東京", [SentenceTokenId.Parse("l0:t0")])]);

        var (system, user) = _builder.Build(request);

        Assert.Equal(_builder.Build(requestWithoutPitch), (system, user));
        Assert.DoesNotContain("pitch", system + user, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("[2] LH", system + user, StringComparison.Ordinal);
    }

    [Fact]
    public void Prompt_uses_english_instructions_independently_of_localization()
    {
        var (system, user) = _builder.Build(Request(Segment("あ")));

        Assert.Contains("You analyze Japanese", system);
        Assert.Contains("Segment text:", user);
        Assert.Contains("token table", user);
        Assert.DoesNotContain("[Llm.", system + user);
    }

    [Fact]
    public void Prompt_contains_explicit_root_object_and_words_instructions()
    {
        var builder = new PhrasePromptBuilder();

        var (system, user) = builder.Build(Request(Segment("あ")), LlmPromptProfile.AnthropicMessages);

        Assert.Contains("Call the `return_groups` tool exactly once", system);
        Assert.Contains("Do not emit a plain-text or Markdown answer", system);
        Assert.Contains("top-level arrays `groups` and `words`", system);
        Assert.Contains("groups contains only meaningful multi-token combinations", system);
        Assert.Contains("exactly one entry for every local word chunk", system);
        Assert.StartsWith("Segment text:", user, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(LlmPromptProfile.AnthropicMessages)]
    [InlineData(LlmPromptProfile.OpenAiChatCompletions)]
    [InlineData(LlmPromptProfile.OpenAiResponses)]
    [InlineData(LlmPromptProfile.GeminiGenerateContent)]
    [InlineData(LlmPromptProfile.GeminiInteractions)]
    public void Prompt_explicitly_guides_split_grammar_idiom_and_proper_name_phrase_groups(LlmPromptProfile profile)
    {
        var first = _builder.Build(Request(Segment("あ")), profile);
        var second = _builder.Build(Request(Segment("い")), profile);

        Assert.Contains("Split or correlative grammar patterns", first.SystemPrompt);
        Assert.Contains("Multi-token idioms, fixed expressions, or grammatical constructions", first.SystemPrompt);
        Assert.Contains("Multi-token proper names or unmerged compounds", first.SystemPrompt);
        Assert.Contains("Keep contiguous tokens together in one inner array", first.SystemPrompt);
        Assert.Contains("use multiple inner arrays only for discontinuous pieces", first.SystemPrompt);
        Assert.Contains("do not group ordinary subject-verb or modifier-noun pairs", first.SystemPrompt);
        Assert.DoesNotContain("(`groups` may be empty)", first.SystemPrompt);
        Assert.Equal(first.SystemPrompt, second.SystemPrompt);
    }

    [Fact]
    public void Prompt_profile_uses_protocol_specific_tool_or_json_instructions()
    {
        var builder = new PhrasePromptBuilder();

        var anthropic = builder.Build(Request(Segment("あ")), LlmPromptProfile.AnthropicMessages);
        var chat = builder.Build(Request(Segment("あ")), LlmPromptProfile.OpenAiChatCompletions);
        var responses = builder.Build(Request(Segment("あ")), LlmPromptProfile.OpenAiResponses);
        var gemini = builder.Build(Request(Segment("あ")), LlmPromptProfile.GeminiGenerateContent);
        var geminiInteractions = builder.Build(Request(Segment("あ")), LlmPromptProfile.GeminiInteractions);

        Assert.Contains("Call the `return_groups` tool exactly once", anthropic.SystemPrompt);
        Assert.DoesNotContain("Call the `return_groups` tool", chat.SystemPrompt);
        Assert.DoesNotContain("Call the `return_groups` tool", responses.SystemPrompt);
        Assert.DoesNotContain("Call the `return_groups` tool", gemini.SystemPrompt);
        Assert.DoesNotContain("Call the `return_groups` tool", geminiInteractions.SystemPrompt);
        Assert.Contains("minified single-line JSON", chat.SystemPrompt);
        Assert.Contains("minified single-line JSON", responses.SystemPrompt);
        Assert.Contains("minified single-line JSON", gemini.SystemPrompt);
        Assert.Contains("minified single-line JSON", geminiInteractions.SystemPrompt);
    }

    [Theory]
    [InlineData(LlmPromptProfile.AnthropicMessages, "French")]
    [InlineData(LlmPromptProfile.OpenAiChatCompletions, "French")]
    [InlineData(LlmPromptProfile.OpenAiResponses, "French")]
    [InlineData(LlmPromptProfile.GeminiGenerateContent, "French")]
    [InlineData(LlmPromptProfile.GeminiInteractions, "French")]
    [InlineData(LlmPromptProfile.AnthropicMessages, "English")]
    [InlineData(LlmPromptProfile.OpenAiChatCompletions, "Simplified Chinese")]
    [InlineData(LlmPromptProfile.OpenAiResponses, "日本語")]
    [InlineData(LlmPromptProfile.OpenAiChatCompletions, "French \"formal\"\\variant")]
    public void Target_language_is_quoted_data_and_applies_to_all_explanations(LlmPromptProfile profile, string language)
    {
        var request = new PhraseAnalysisRequest(Guid.NewGuid(), "s0", "あ", [Ref()], [], language);
        var (system, user) = _builder.Build(request, profile);
        var encodedName = system[(system.LastIndexOf("Target explanation language: ", StringComparison.Ordinal)
            + "Target explanation language: ".Length)..];

        Assert.Equal(language, JsonSerializer.Deserialize<string>(encodedName));
        Assert.Contains("ALL `meaning` and `grammar` values in BOTH `groups` and `words`", system);
        Assert.Contains("interpret the language it names", system);
        Assert.Contains("Do not add bilingual explanations", system);
        Assert.Contains("Necessary Japanese quotations", system);
        Assert.Contains("Structure examples illustrate shape only", system);
        Assert.DoesNotContain("best contextual Chinese meaning", user);
    }

    [Fact]
    public void Body_rejects_oversized_segment_text()
    {
        var large = new string('あ', 20_000);
        Assert.Throws<RequestTooLargeException>(() => _builder.Build(Request(Segment(large))));
    }

    [Fact]
    public void Prompt_requires_explicit_hiragana_readings_for_kanji_chunks_and_includes_candidate_hints()
    {
        var span = new LocalSpanSummary("表", "ヒョウ", "表", [SentenceTokenId.Parse("l0:t0")])
        {
            CandidateReadings = ["おもて", "ひょう"],
        };
        var kanaSpan = new LocalSpanSummary("に", "ニ", "に", [SentenceTokenId.Parse("l0:t1")]);
        var request = new PhraseAnalysisRequest(
            Guid.Parse("0123456789abcdef0123456789abcdef"),
            "s0",
            "表に",
            [Ref(Token("表")), new SentenceTokenReference(1, 0, 1, 1, Token("に"), [new ScreenRect(10, 0, 10, 20)])],
            [span, kanaSpan]);

        var (system, user) = _builder.Build(request);

        Assert.Contains("ALWAYS include `reading` with its exact full hiragana reading", system);
        Assert.Contains("for chunks with no kanji, omit `reading`", system);
        Assert.Contains("Omit `pos` when the token's UniDic `pos1` from the token table already matches context", system);
        Assert.Contains("l0:t0|表|表|?|pos1|cType|cForm\n", user);
        Assert.Contains("0|表|?|l0:t0|candidates:おもて,ひょう\n", user);
        Assert.Contains("1|に|に|l0:t1\n", user);

        var strictSystem = _builder.Build(request, LlmPromptProfile.OpenAiResponses).SystemPrompt;
        Assert.Contains("`spanIndex`, `headword`, `pos`, `meaning`, `grammar`, and `reading` in that order", strictSystem);
        Assert.Contains("Set `pos` to the empty string \"\"", strictSystem);
        Assert.Contains("for chunks with no kanji, set `reading` to the empty string \"\"", strictSystem);

        var wordProps = PhraseGroupSchema.Root["properties"]!["words"]!["items"]!["properties"]!.AsObject()
            .Select(pair => pair.Key).ToArray();
        var compactRequired = PhraseGroupSchema.ForRequest(includeSentenceTranslation: false)["properties"]!["words"]!["items"]!["required"]!.AsArray()
            .Select(node => node!.GetValue<string>()).ToArray();
        var strictRequired = PhraseGroupSchema.ForRequest(includeSentenceTranslation: false, strictRequired: true)["properties"]!["words"]!["items"]!["required"]!.AsArray()
            .Select(node => node!.GetValue<string>()).ToArray();
        Assert.Equal(["spanIndex", "headword", "pos", "meaning", "grammar", "reading"], wordProps);
        Assert.Equal(["headword", "meaning", "grammar"], compactRequired);
        Assert.Equal(["spanIndex", "headword", "pos", "meaning", "grammar", "reading"], strictRequired);
    }

    private static SentenceTokenReference Ref(Token? token = null)
        => new(0, 0, 0, 0, token ?? Token("あ"), [new ScreenRect(0, 0, 10, 20)]);

    [Theory]
    [InlineData("Simplified Chinese")]
    [InlineData("English")]
    public void Prompt_omits_locally_explained_basic_particles_from_the_requested_chunks(string language)
    {
        var request = PairRequest(language);
        var (system, user) = _builder.Build(request);

        Assert.Contains("Segment text:昨日に", user);
        Assert.Contains("l0:t0|昨日|昨日|昨日|pos1|cType|cForm\n", user);
        Assert.Contains("l0:t1|に|に|に|pos1|cType|cForm\n", user);
        Assert.Contains("昨日|きのう|l0:t0\n", user);
        Assert.DoesNotContain("に|に|l0:t1", user);
        Assert.Contains("never return entries for them", system);
        Assert.DoesNotContain("including particles and auxiliaries", system);
        Assert.Contains("Target explanation language: \"" + language + "\"", system);
    }

    [Theory]
    [InlineData("French")]
    [InlineData("Korean")]
    public void Prompt_keeps_basic_particles_for_custom_explanation_languages(string language)
    {
        var (system, user) = _builder.Build(PairRequest(language));

        Assert.Contains("に|に|l0:t1", user);
        Assert.Contains("including particles and auxiliaries", system);
        Assert.DoesNotContain("never return entries for them", system);
    }

    [Fact]
    public void System_prompt_stays_identical_across_distinct_segments_and_skips_unreferenced_punctuation_tokens()
    {
        var quotedPunctuation = new Token("「", "「", "「", "*", "*", "*", new PartsOfSpeech("補助記号", "", "", ""), "", "", "", 0);
        var referencedSymbol = new Token("？", "？", "？", "*", "*", "*", new PartsOfSpeech("補助記号", "", "", ""), "", "", "", 3);
        var first = new PhraseAnalysisRequest(
            Guid.Parse("0123456789abcdef0123456789abcdef"),
            "s0",
            "「明日？」",
            [
                RefAt(0, quotedPunctuation),
                RefAt(1, Token("明日")),
                RefAt(2, referencedSymbol),
                RefAt(3, new Token("」", "」", "」", "*", "*", "*", new PartsOfSpeech("補助記号", "", "", ""), "", "", "", 4)),
            ],
            [
                new LocalSpanSummary("明日", "アシタ", "明日", [SentenceTokenId.Parse("l0:t1")]),
                new LocalSpanSummary("？", "*", "？", [SentenceTokenId.Parse("l0:t2")]),
            ]);
        var second = Request(Segment("昨日"));

        var builtFirst = _builder.Build(first, LlmPromptProfile.GeminiInteractions);
        var builtSecond = _builder.Build(second, LlmPromptProfile.GeminiInteractions);

        Assert.Equal(builtSecond.SystemPrompt, builtFirst.SystemPrompt);
        Assert.StartsWith("Segment text:「明日？」\n", builtFirst.UserContent, StringComparison.Ordinal);
        Assert.DoesNotContain("l0:t0|「", builtFirst.UserContent, StringComparison.Ordinal);
        Assert.DoesNotContain("l0:t3|」", builtFirst.UserContent, StringComparison.Ordinal);
        Assert.Contains("l0:t1|明日|", builtFirst.UserContent, StringComparison.Ordinal);
        Assert.Contains("l0:t2|？|", builtFirst.UserContent, StringComparison.Ordinal);
    }

    [Fact]
    public void Prompt_keeps_nuance_particles_and_merged_spans_even_for_built_in_languages()
    {
        Assert.True(BasicParticleCatalog.TryGetBuiltIn("Simplified Chinese", out var glossary));
        var request = new PhraseAnalysisRequest(
            Guid.Parse("0123456789abcdef0123456789abcdef"),
            "s0",
            "こそでも",
            [RefAt(0, Token("こそ")), RefAt(1, Token("でも"))],
            [
                new LocalSpanSummary("こそ", "こそ", "こそ", [SentenceTokenId.Parse("l0:t0")]),
                new LocalSpanSummary("でも", "でも", "でも", [SentenceTokenId.Parse("l0:t1")]),
            ],
            "Simplified Chinese")
        {
            BasicGlossary = glossary,
        };

        var (_, user) = _builder.Build(request);

        Assert.Contains("こそ|こそ|l0:t0\n", user);
        Assert.Contains("でも|でも|l0:t1\n", user);
    }

    private static PhraseAnalysisRequest PairRequest(string language)
    {
        var request = new PhraseAnalysisRequest(
            Guid.Parse("0123456789abcdef0123456789abcdef"),
            "s0",
            "昨日に",
            [RefAt(0, Token("昨日")), RefAt(1, Token("に"))],
            [
                new LocalSpanSummary("昨日", "キノウ", "昨日", [SentenceTokenId.Parse("l0:t0")]) { SpanIndex = 0 },
                new LocalSpanSummary("に", "ニ", "に", [SentenceTokenId.Parse("l0:t1")])
                    { SpanIndex = 1, SkipLlmWordMeaning = true },
            ],
            language);
        return BasicParticleCatalog.TryGetBuiltIn(language, out var glossary)
            ? request with { BasicGlossary = glossary }
            : request;
    }

    private static SentenceTokenReference RefAt(int tokenIndex, Token token)
        => new(tokenIndex, 0, tokenIndex, tokenIndex, token, [new ScreenRect(tokenIndex * 10, 0, 10, 20)]);

    private static Token Token(string surface, string accent = "")
        => new(surface, surface, surface, surface, surface, surface,
            new PartsOfSpeech("pos1", "", "", ""), "cType", "cForm", accent, 0);

    private static PhraseAnalysisRequest Request(string text)
        => new(Guid.Parse("0123456789abcdef0123456789abcdef"), "s0", text, [Ref()], [new LocalSpanSummary(text, text, text, [SentenceTokenId.Parse("l0:t0")])]);

    private static string Segment(string text) => text;
}

public sealed class PhraseResponseParserTests
{
    private readonly PhraseResponseParser _parser = new();

    [Fact]
    public void Parses_multi_part_and_cross_line_groups()
    {
        var groups = _parser.ParseGroups(Groups(
            """[{"modelGroupId":"g1","type":"grammar","parts":[["l0:t0"],["l1:t0"]],"label":"できれば","meaning":"如果可能","grammar":"表示条件"}]"""));
        var group = Assert.Single(groups);
        Assert.Equal("g1", group.ModelGroupId);
        Assert.Equal(2, group.PartTokenIds.Count);
        Assert.Equal(SentenceTokenId.Parse("l1:t0"), group.PartTokenIds[1][0]);
    }

    [Fact]
    public void Parses_empty_group_list()
    {
        var groups = _parser.ParseGroups(Groups("[]"));
        Assert.Empty(groups);
    }

    [Fact]
    public void Rejects_non_array_root()
    {
        Assert.Throws<PhraseResponseException>(() => _parser.ParseGroups(JsonDocument.Parse("{}").RootElement));
    }

    [Fact]
    public void Rejects_group_missing_required_field()
    {
        Assert.Throws<PhraseResponseException>(() => _parser.ParseGroups(Groups(
            """[{"modelGroupId":"g1","type":"grammar","parts":[],"label":"x","meaning":"y"}]""")));
    }

    [Fact]
    public void Skips_parts_with_non_string_token_id_and_logs_warning_without_throwing()
    {
        var warnings = new List<string>();
        var parser = new PhraseResponseParser(new WarningLogger(warnings));
        var groups = parser.ParseGroups(Groups(
            """[{"modelGroupId":"g1","type":"grammar","parts":[[123,true,null,{},"l0:t0"]],"label":"x","meaning":"y","grammar":"z"}]"""));
        Assert.Equal([SentenceTokenId.Parse("l0:t0")], Assert.Single(groups).PartTokenIds[0]);
        Assert.Equal(4, warnings.Count);
        Assert.Contains(warnings, message => message.Contains("123", StringComparison.Ordinal));
        Assert.Contains(warnings, message => message.Contains("true", StringComparison.Ordinal));
        Assert.Contains(warnings, message => message.Contains("null", StringComparison.Ordinal));
        Assert.Contains(warnings, message => message.Contains("{}", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("", null)]
    [InlineData(",\"spanIndex\":2", 2)]
    [InlineData(",\"spanIndex\":\"3\"", 3)]
    [InlineData(",\"spanIndex\":null", null)]
    [InlineData(",\"spanIndex\":\"bad\"", null)]
    public void Reads_optional_span_index_from_integer_or_string(string field, int? expected)
    {
        using var json = JsonDocument.Parse("""[{"headword":"人","meaning":"person","grammar":"noun" """ + field + "}]");
        var word = Assert.Single(_parser.ParseWords(json.RootElement));
        Assert.Equal(expected, word.SpanIndex);
    }

    private sealed class WarningLogger(List<string> messages) : KotobaSenpai.Core.Logging.ILogger
    {
        public void Log(KotobaSenpai.Core.Logging.LogLevel level, Exception? exception, string message, params object[] args)
            => messages.Add(string.Format(System.Globalization.CultureInfo.InvariantCulture, message, args));
    }

    [Fact]
    public void Skips_malformed_token_id_string()
    {
        var groups = _parser.ParseGroups(Groups(
            """[{"modelGroupId":"g1","type":"grammar","parts":[["foo"]],"label":"x","meaning":"y","grammar":"z"}]"""));
        Assert.Empty(Assert.Single(groups).PartTokenIds[0]);
    }

    [Fact]
    public void Parses_valid_words()
    {
        var words = _parser.ParseWords(Words(
            """[{"headword":"来","pos":"自動・カ変","meaning":"来","grammar":"カ変活用"}]"""));
        var word = Assert.Single(words);
        Assert.Equal("来", word.Headword);
        Assert.Equal("自動・カ変", word.Pos);
        Assert.Equal("来", word.Meaning);
    }

    [Fact]
    public void Parses_empty_word_list()
    {
        Assert.Empty(_parser.ParseWords(Words("[]")));
    }

    [Fact]
    public void Rejects_non_array_words_root()
    {
        Assert.Throws<PhraseResponseException>(() => _parser.ParseWords(JsonDocument.Parse("{}").RootElement));
    }

    [Fact]
    public void Rejects_word_missing_required_field()
    {
        Assert.Throws<PhraseResponseException>(() => _parser.ParseWords(Words(
            """[{"headword":"学校","pos":"名詞","meaning":"学校"}]""")));
    }

    [Theory]
    [InlineData("", null)]
    [InlineData(",\"reading\":123", null)]
    [InlineData(",\"reading\":\"\"", "")]
    [InlineData(",\"reading\":\"ひたい\"", "ひたい")]
    public void Reads_optional_contextual_reading_without_dropping_the_meaning(string field, string? expected)
    {
        using var json = JsonDocument.Parse("""[{"headword":"額","pos":"noun","meaning":"forehead","grammar":"noun" """ + field + "}]");
        var word = Assert.Single(new PhraseResponseParser().ParseWords(json.RootElement));
        Assert.Equal(expected, word.Reading);
        Assert.Equal("forehead", word.Meaning);
    }

    [Theory]
    [InlineData("", "")]
    [InlineData(",\"pos\":null", "")]
    [InlineData(",\"pos\":123", "")]
    [InlineData(",\"pos\":\"固有名詞\"", "固有名詞")]
    public void Reads_optional_pos_without_failing_the_word(string field, string expected)
    {
        using var json = JsonDocument.Parse("""[{"headword":"青子","meaning":"Aoko","grammar":"character name" """ + field + "}]");
        var word = Assert.Single(_parser.ParseWords(json.RootElement));
        Assert.Equal(expected, word.Pos);
        Assert.Equal("Aoko", word.Meaning);
    }

    [Fact]
    public void Rejects_word_missing_headword()
    {
        Assert.Throws<PhraseResponseException>(() => _parser.ParseWords(Words(
            """[{"pos":"名詞","meaning":"学校","grammar":"名詞"}]""")));
    }

    private static JsonElement Groups(string arrayJson)
        => JsonDocument.Parse(arrayJson).RootElement.Clone();

    private static JsonElement Words(string arrayJson)
        => JsonDocument.Parse(arrayJson).RootElement.Clone();
}

public sealed class LlmProtocolTests
{
    private const string Group =
        """{"groups":[{"modelGroupId":"g1","type":"grammar","parts":[["l0:t0"]],"label":"x","meaning":"y","grammar":"z"}]}""";

    [Fact]
    public void OpenAiChatCompletions_builds_json_object_envelope_with_an_output_example()
    {
        var protocol = new OpenAiChatCompletionsProtocol();
        Assert.Equal("/chat/completions", protocol.Path);

        var body = protocol.BuildBody(new LlmRequestOptions("sys", "user", "m"));
        Assert.Contains("response_format", body);
        Assert.DoesNotContain("json_schema", body);
        Assert.DoesNotContain("\"strict\"", body);

        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        Assert.Equal("json_object", root.GetProperty("response_format").GetProperty("type").GetString());
        Assert.Equal(4096, root.GetProperty("max_tokens").GetInt32());
        var system = root.GetProperty("messages")[0].GetProperty("content").GetString()!;
        Assert.StartsWith("sys", system);
        Assert.Contains("JSON", system);
        using var example = JsonDocument.Parse(system[system.IndexOf('{')..]);
        Assert.Single(new PhraseResponseParser().ParseGroups(example.RootElement.GetProperty("groups")));
        Assert.Equal("", Assert.Single(new PhraseResponseParser().ParseWords(example.RootElement.GetProperty("words"))).Reading);
        Assert.Equal("none", root.GetProperty("reasoning_effort").GetString());
        Assert.False(root.TryGetProperty("thinking", out _));
    }

    [Theory]
    [InlineData("https://api.deepseek.com/chat/completions", "thinking")]
    [InlineData("https://ark.cn-beijing.volces.com/api/v3/chat/completions", "thinking")]
    [InlineData("https://open.bigmodel.cn/api/paas/v4/chat/completions", "thinking")]
    [InlineData("https://dashscope.aliyuncs.com/compatible-mode/v1/chat/completions", "enable_thinking")]
    [InlineData("https://dashscope-intl.aliyuncs.com/compatible-mode/v1/chat/completions", "enable_thinking")]
    public void OpenAiChatCompletions_disables_hidden_thinking_for_compatible_hosts(string endpoint, string field)
    {
        var protocol = new OpenAiChatCompletionsProtocol();

        var body = protocol.BuildBody(new LlmRequestOptions("sys", "user", "m")
        {
            IncludeSentenceTranslation = true,
            Endpoint = new Uri(endpoint),
        });
        using var document = JsonDocument.Parse(body);
        Assert.Equal("none", document.RootElement.GetProperty("reasoning_effort").GetString());
        if (field == "thinking")
            Assert.Equal("disabled", document.RootElement.GetProperty("thinking").GetProperty("type").GetString());
        else
        {
            Assert.False(document.RootElement.GetProperty("enable_thinking").GetBoolean());
            Assert.False(document.RootElement.TryGetProperty("thinking", out _));
        }
    }

    [Fact]
    public void OpenAiChatCompletions_leaves_other_hosts_without_a_thinking_disable_field()
    {
        var protocol = new OpenAiChatCompletionsProtocol();

        var body = protocol.BuildBody(new LlmRequestOptions("sys", "user", "gemini-2.5-flash")
        {
            IncludeSentenceTranslation = true,
            Endpoint = new Uri("https://generativelanguage.googleapis.com/v1beta/openai/chat/completions"),
        });
        using var document = JsonDocument.Parse(body);
        Assert.Equal("none", document.RootElement.GetProperty("reasoning_effort").GetString());
        Assert.False(document.RootElement.TryGetProperty("thinking", out _));
        Assert.False(document.RootElement.TryGetProperty("enable_thinking", out _));
    }

    [Fact]
    public void OpenAiChatCompletions_extracts_from_choices_content()
    {
        ILlmProtocol protocol = new OpenAiChatCompletionsProtocol();
        var envelope = "{\"choices\":[{\"message\":{\"content\":" + JsonSerializer.Serialize(Group) + "}}]}";
        var groups = protocol.ExtractPayload(envelope, includeSentenceTranslation: true).Groups;
        Assert.Equal(JsonValueKind.Array, groups.ValueKind);
        Assert.Equal(1, GetArrayLength(groups));
    }

    [Fact]
    public void OpenAiChatCompletions_extracts_words_and_defaults_to_empty_when_absent()
    {
        ILlmProtocol protocol = new OpenAiChatCompletionsProtocol();
        var withWords = """{"groups":[],"words":[{"headword":"学校","pos":"名詞","meaning":"学校","grammar":"名詞"}]}""";
        var envelope = "{\"choices\":[{\"message\":{\"content\":" + JsonSerializer.Serialize(withWords) + "}}]}";
        Assert.Equal(1, GetArrayLength(protocol.ExtractPayload(envelope, includeSentenceTranslation: true).Words));

        var withoutWords = "{\"choices\":[{\"message\":{\"content\":" + JsonSerializer.Serialize(Group) + "}}]}";
        Assert.Equal(0, GetArrayLength(protocol.ExtractPayload(withoutWords, includeSentenceTranslation: true).Words));
    }

    [Fact]
    public void AnthropicMessages_builds_forced_tool_use_envelope()
    {
        var protocol = new AnthropicMessagesProtocol();
        var body = protocol.BuildBody(new LlmRequestOptions("sys", "user", "m"));
        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;

        Assert.Contains("\"thinking\"", body);
        Assert.Contains("\"disabled\"", body);
        Assert.True(root.TryGetProperty("tools", out var tools));
        var tool = tools[0];
        Assert.Equal("return_groups", tool.GetProperty("name").GetString());
        AssertCompactWordSchema(tool.GetProperty("input_schema"));
        Assert.True(root.TryGetProperty("tool_choice", out var toolChoice));
        Assert.Equal("tool", toolChoice.GetProperty("type").GetString());
        Assert.Equal("return_groups", toolChoice.GetProperty("name").GetString());
        Assert.False(root.TryGetProperty("output_config", out _));
    }

    [Fact]
    public void AnthropicMessages_marks_the_shared_system_prompt_and_tool_as_ephemeral_cacheable()
    {
        var protocol = new AnthropicMessagesProtocol();
        var body = protocol.BuildBody(new LlmRequestOptions("sys", "user", "m"));
        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;

        var system = root.GetProperty("system");
        Assert.Equal(JsonValueKind.Array, system.ValueKind);
        var block = Assert.Single(system.EnumerateArray());
        Assert.Equal("text", block.GetProperty("type").GetString());
        Assert.Equal("sys", block.GetProperty("text").GetString());
        Assert.Equal("ephemeral", block.GetProperty("cache_control").GetProperty("type").GetString());
        Assert.Equal("ephemeral", root.GetProperty("tools")[0].GetProperty("cache_control").GetProperty("type").GetString());

        var withoutCache = protocol.BuildBody(new LlmRequestOptions("sys", "user", "m")
        {
            Tuning = LlmProtocolTuning.Default with { DisablePromptCache = true },
        });
        Assert.DoesNotContain("cache_control", withoutCache);
    }

    [Fact]
    public void Protocols_apply_their_own_authentication_headers()
    {
        foreach (var protocol in new ILlmProtocol[]
        {
            new OpenAiChatCompletionsProtocol(),
            new OpenAiResponsesProtocol(),
        })
        {
            using var request = new HttpRequestMessage();
            protocol.ApplyAuthentication(request, "secret");
            Assert.Equal("Bearer secret", request.Headers.Authorization!.ToString());
            Assert.False(request.Headers.Contains("x-api-key"));
        }

        using var anthropicRequest = new HttpRequestMessage();
        new AnthropicMessagesProtocol().ApplyAuthentication(anthropicRequest, "secret");
        Assert.Equal("secret", anthropicRequest.Headers.GetValues("x-api-key").Single());
        Assert.Equal("2023-06-01", anthropicRequest.Headers.GetValues("anthropic-version").Single());
        Assert.False(anthropicRequest.Headers.Contains("Authorization"));
    }

    [Fact]
    public void AnthropicMessages_extracts_groups_from_tool_use_content()
    {
        ILlmProtocol protocol = new AnthropicMessagesProtocol();
        var envelope = """{"content":[{"type":"tool_use","name":"return_groups","input":{"groups":[{"modelGroupId":"g1","type":"grammar","parts":[["l0:t0"]],"label":"x","meaning":"y","grammar":"z"}],"words":[{"headword":"学校","pos":"名詞","meaning":"学校","grammar":"名詞"}],"translation":"school"}}]}""";
        var payload = protocol.ExtractPayload(envelope, includeSentenceTranslation: true);
        Assert.Equal(1, GetArrayLength(payload.Groups));
        Assert.Equal(1, GetArrayLength(payload.Words));
        Assert.Equal("school", payload.Translation);
        Assert.Null(payload.RecoveryNote);
    }

    [Fact]
    public void OpenAiResponses_builds_text_format_envelope_and_extracts_from_output_text()
    {
        ILlmProtocol protocol = new OpenAiResponsesProtocol();
        var body = protocol.BuildBody(new LlmRequestOptions("sys", "user", "m"));
        Assert.Contains("\"text\"", body);
        Assert.Contains("\"format\"", body);

        using var request = JsonDocument.Parse(body);
        Assert.Equal(4096, request.RootElement.GetProperty("max_output_tokens").GetInt32());
        Assert.Equal("none", request.RootElement.GetProperty("reasoning").GetProperty("effort").GetString());
        AssertRequiredReadingField(request.RootElement.GetProperty("text").GetProperty("format").GetProperty("schema"));

        var envelope = "{\"output\":[{\"type\":\"message\",\"content\":[{\"type\":\"output_text\",\"text\":"
            + JsonSerializer.Serialize(Group) + "}]}]}";
        var groups = protocol.ExtractPayload(envelope, includeSentenceTranslation: true).Groups;
        Assert.Equal(1, GetArrayLength(groups));
    }

    [Fact]
    public void AnthropicMessages_throws_when_no_tool_use_block()
    {
        var protocol = new AnthropicMessagesProtocol();
        Assert.Throws<PhraseResponseException>(() => protocol.ExtractContentRoot("""{"content":[{"type":"text","text":"{}"}]}""", out _));
    }

    private static void AssertCompactWordSchema(JsonElement schema)
    {
        var word = schema.GetProperty("properties").GetProperty("words").GetProperty("items");
        Assert.Equal("string", word.GetProperty("properties").GetProperty("pos").GetProperty("type").GetString());
        Assert.Equal("string", word.GetProperty("properties").GetProperty("reading").GetProperty("type").GetString());
        Assert.Equal(["headword", "meaning", "grammar"],
            word.GetProperty("required").EnumerateArray().Select(field => field.GetString()!).ToArray());
    }

    private static void AssertRequiredReadingField(JsonElement schema)
    {
        var word = schema.GetProperty("properties").GetProperty("words").GetProperty("items");
        Assert.Equal("string", word.GetProperty("properties").GetProperty("reading").GetProperty("type").GetString());
        Assert.Contains("reading", word.GetProperty("required").EnumerateArray().Select(field => field.GetString()));
    }

    private static int GetArrayLength(JsonElement array)
    {
        var count = 0;
        foreach (var _ in array.EnumerateArray())
            count++;
        return count;
    }
}

public sealed class LlmPhraseAnalyzerTests
{
    private const string GroupEnvelope =
        """{"choices":[{"message":{"content":"{\"groups\":[{\"modelGroupId\":\"g1\",\"type\":\"grammar\",\"parts\":[[\"l0:t0\"]],\"label\":\"x\",\"meaning\":\"y\",\"grammar\":\"z\"}]}"}}]}""";

    [Fact]
    public async Task Returns_no_key_outcome_without_configuration()
    {
        var analyzer = new LlmPhraseAnalyzer(new FakeSettings(), new HttpClient());
        var result = await analyzer.AnalyzeAsync(Request());
        Assert.Equal(PhraseAnalysisOutcome.NoKey, result.Outcome);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("false")]
    [InlineData("true")]
    public async Task Legacy_enable_setting_cannot_disable_cloud_analysis(string? legacyValue)
    {
        var handler = new StubHandler(HttpStatusCode.OK, GroupEnvelope);
        var settings = new FakeSettings(apiKey: "secret");
        settings.SetValue("PhraseGroupsEnabled", legacyValue);
        var analyzer = new LlmPhraseAnalyzer(settings, new HttpClient(handler));

        var result = await analyzer.AnalyzeAsync(Request());

        Assert.Equal(PhraseAnalysisOutcome.Success, result.Outcome);
        Assert.True(handler.WasCalled);
    }

    [Fact]
    public async Task Parses_valid_response_into_groups()
    {
        var analyzer = new LlmPhraseAnalyzer(
            new FakeSettings(apiKey: "k"), new HttpClient(new StubHandler(HttpStatusCode.OK, GroupEnvelope)));
        var result = await analyzer.AnalyzeAsync(Request());
        Assert.Equal(PhraseAnalysisOutcome.Success, result.Outcome);
        Assert.Single(result.Groups);
    }

    [Fact]
    public async Task Records_raw_request_and_response_exchange()
    {
        var reporter = new FakeDiagnosticReporter();
        var analyzer = new LlmPhraseAnalyzer(
            new FakeSettings(apiKey: "secret-api-key"), new HttpClient(new StubHandler(HttpStatusCode.OK, GroupEnvelope)),
            diagnostics: reporter);
        await analyzer.AnalyzeAsync(Request());

        Assert.NotNull(reporter.RequestJson);
        Assert.NotNull(reporter.ResponseJson);
        Assert.Equal(Request().RecognitionId, reporter.RecognitionId);
        Assert.Equal("s0", reporter.SegmentId);
        Assert.Contains("test-model", reporter.RequestJson); // model name in the request body
        Assert.DoesNotContain(Request().RecognitionId.ToString("N"), reporter.RequestJson);
        Assert.DoesNotContain("secret-api-key", reporter.RequestJson);
        Assert.Contains("groups", reporter.ResponseJson);        // raw provider envelope saved verbatim
        Assert.Contains("modelGroupId", reporter.GroupsJson);
        Assert.Equal("[]", reporter.WordsJson);
    }

    [Fact]
    public async Task Parses_words_into_result()
    {
        const string envelope = """{"choices":[{"message":{"content":"{\"groups\":[],\"words\":[{\"headword\":\"来\",\"pos\":\"自動・カ変\",\"meaning\":\"来\",\"grammar\":\"カ変活用\"}]}"}}]}""";
        var analyzer = new LlmPhraseAnalyzer(
            new FakeSettings(apiKey: "k"), new HttpClient(new StubHandler(HttpStatusCode.OK, envelope)));
        var result = await analyzer.AnalyzeAsync(Request());
        Assert.Equal(PhraseAnalysisOutcome.Success, result.Outcome);
        var word = Assert.Single(result.Words);
        Assert.Equal("来", word.Headword);
        Assert.Equal("自動・カ変", word.Pos);
    }

    [Fact]
    public async Task Maps_http_500_to_refused()
    {
        var analyzer = new LlmPhraseAnalyzer(
            new FakeSettings(apiKey: "k"), new HttpClient(new StubHandler(HttpStatusCode.InternalServerError, "")));
        var result = await analyzer.AnalyzeAsync(Request());
        Assert.Equal(PhraseAnalysisOutcome.Refused, result.Outcome);
    }

    [Fact]
    public async Task Maps_timeout_to_timeout_outcome()
    {
        var analyzer = new LlmPhraseAnalyzer(
            new FakeSettings(apiKey: "k"), new HttpClient(new StubHandler(throwEx: new TaskCanceledException("timeout"))));
        var result = await analyzer.AnalyzeAsync(Request());
        Assert.Equal(PhraseAnalysisOutcome.Timeout, result.Outcome);
    }

    [Fact]
    public async Task Maps_cancellation_to_cancelled_outcome()
    {
        var analyzer = new LlmPhraseAnalyzer(
            new FakeSettings(apiKey: "k"), new HttpClient(new StubHandler(HttpStatusCode.OK, """{"choices":[]}""")));
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var result = await analyzer.AnalyzeAsync(Request(), cts.Token);
        Assert.Equal(PhraseAnalysisOutcome.Cancelled, result.Outcome);
    }

    [Fact]
    public async Task Maps_malformed_response_to_malformed_json()
    {
        var analyzer = new LlmPhraseAnalyzer(
            new FakeSettings(apiKey: "k"), new HttpClient(new StubHandler(HttpStatusCode.OK, "not json")));
        var result = await analyzer.AnalyzeAsync(Request());
        Assert.Equal(PhraseAnalysisOutcome.MalformedJson, result.Outcome);
    }

    [Fact]
    public async Task Maps_wrong_shape_envelope_to_malformed_json_not_crash()
    {
        // Valid JSON but missing the message field → old code let KeyNotFoundException escape; should map to MalformedJson.
        var analyzer = new LlmPhraseAnalyzer(
            new FakeSettings(apiKey: "k"),
            new HttpClient(new StubHandler(HttpStatusCode.OK, """{"choices":[{}]}""")));
        var result = await analyzer.AnalyzeAsync(Request());
        Assert.Equal(PhraseAnalysisOutcome.MalformedJson, result.Outcome);
    }

    [Fact]
    public async Task Sends_bearer_authorization_header()
    {
        string? auth = null;
        var analyzer = new LlmPhraseAnalyzer(
            new FakeSettings(apiKey: "secret"),
            new HttpClient(new StubHandler(HttpStatusCode.OK, """{"choices":[]}""", captureAuth: v => auth = v)));
        await analyzer.AnalyzeAsync(Request());
        Assert.Equal("Bearer secret", auth);
    }

    [Fact]
    public async Task Resolves_protocol_and_authentication_from_current_settings_for_each_request()
    {
        var settings = new FakeSettings(apiKey: "secret");
        settings.SetValue(LlmSettingsKeys.Endpoint, "https://example.com/chat/completions");
        var requests = new List<(string Path, string? Authorization, string? ApiKey)>();
        var handler = new StubHandler(HttpStatusCode.Unauthorized, "", captureRequest: request =>
            requests.Add((request.RequestUri!.AbsolutePath,
                request.Headers.Authorization?.ToString(),
                request.Headers.TryGetValues("x-api-key", out var values) ? values.Single() : null)));
        var analyzer = new LlmPhraseAnalyzer(settings, new HttpClient(handler));

        await analyzer.AnalyzeAsync(Request());
        settings.SetValue(LlmSettingsKeys.Protocol, LlmProtocolIds.Anthropic);
        settings.SetValue(LlmSettingsKeys.Endpoint, "https://example.com/v1/messages");
        await analyzer.AnalyzeAsync(Request());
        settings.SetValue(LlmSettingsKeys.Protocol, LlmProtocolIds.OpenAiResponses);
        settings.SetValue(LlmSettingsKeys.Endpoint, "https://example.com/v1/responses");
        await analyzer.AnalyzeAsync(Request());

        Assert.Equal("/chat/completions", requests[0].Path);
        Assert.Equal("Bearer secret", requests[0].Authorization);
        Assert.Equal("/v1/messages", requests[1].Path);
        Assert.Null(requests[1].Authorization);
        Assert.Equal("secret", requests[1].ApiKey);
        Assert.Equal("/v1/responses", requests[2].Path);
        Assert.Equal("Bearer secret", requests[2].Authorization);
    }

    [Fact]
    public async Task Gemini_protocol_builds_generateContent_request_sends_goog_key_and_skips_thought_parts()
    {
        var settings = new FakeSettings("secret-gemini-key");
        settings.SetValue(LlmSettingsKeys.Protocol, LlmProtocolIds.Gemini);
        settings.SetValue(LlmSettingsKeys.Endpoint, "https://generativelanguage.googleapis.com/v1beta/models/gemini-2.5-flash:generateContent");
        settings.SetValue(LlmSettingsKeys.Model, "gemini-2.5-flash");

        string? capturedBody = null;
        string? capturedGoogKey = null;
        string? capturedAuth = null;
        var paths = new List<string>();
        var payloadJson = """{"groups":[],"words":[{"headword":"あ","reading":"","pos":"感動詞","meaning":"ah","grammar":"interjection"}],"translation":"Ah."}""";
        var geminiEnvelope = JsonSerializer.Serialize(new
        {
            candidates = new[]
            {
                new
                {
                    content = new
                    {
                        parts = new object[]
                        {
                            new { thought = true, text = "{\"not\":\"this\"}" },
                            new { text = payloadJson },
                        },
                    },
                },
            },
        });

        var handler = new StubHandler(HttpStatusCode.OK, geminiEnvelope, captureRequest: request =>
        {
            paths.Add(request.RequestUri!.AbsolutePath);
            capturedAuth = request.Headers.Authorization?.ToString();
            capturedGoogKey = request.Headers.TryGetValues("x-goog-api-key", out var values) ? values.Single() : null;
            capturedBody = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
        });
        var analyzer = new LlmPhraseAnalyzer(settings, new HttpClient(handler));
        var result = await analyzer.AnalyzeAsync(Request());

        Assert.True(result.Succeeded);
        Assert.Single(paths);
        Assert.Equal("/v1beta/models/gemini-2.5-flash:generateContent", paths[0]);
        Assert.Equal("secret-gemini-key", capturedGoogKey);
        Assert.Null(capturedAuth);
        Assert.Equal("Ah.", result.Translation);
        Assert.Equal("ah", Assert.Single(result.Words).Meaning);

        using var doc = JsonDocument.Parse(capturedBody!);
        var root = doc.RootElement;
        Assert.True(root.TryGetProperty("systemInstruction", out var sys));
        Assert.Single(sys.GetProperty("parts").EnumerateArray());
        var firstContent = Assert.Single(root.GetProperty("contents").EnumerateArray());
        Assert.Equal("user", firstContent.GetProperty("role").GetString());
        var config = root.GetProperty("generationConfig");
        Assert.Equal(0.0, config.GetProperty("temperature").GetDouble());
        Assert.Equal(4096, config.GetProperty("maxOutputTokens").GetInt32());
        Assert.Equal("application/json", config.GetProperty("responseMimeType").GetString());
        Assert.True(config.TryGetProperty("responseJsonSchema", out var schema));
        Assert.False(config.TryGetProperty("responseSchema", out _));
        Assert.Equal(0, config.GetProperty("thinkingConfig").GetProperty("thinkingBudget").GetInt32());
        Assert.True(schema.GetProperty("properties").GetProperty("words").GetProperty("items").GetProperty("properties").TryGetProperty("reading", out _));
    }

    [Fact]
    public async Task Gemini_protocol_returns_malformed_json_when_only_thought_parts_are_present()
    {
        var settings = new FakeSettings("secret-gemini-key");
        settings.SetValue(LlmSettingsKeys.Protocol, LlmProtocolIds.Gemini);
        settings.SetValue(LlmSettingsKeys.Endpoint, "https://generativelanguage.googleapis.com/v1beta/models/gemini-2.5-flash:generateContent");
        var thoughtOnlyEnvelope = """{"candidates":[{"content":{"parts":[{"thought":true,"text":"{\"groups\":[]}"}]}}]}""";
        var analyzer = new LlmPhraseAnalyzer(settings, new HttpClient(new StubHandler(HttpStatusCode.OK, thoughtOnlyEnvelope)));

        var result = await analyzer.AnalyzeAsync(Request());

        Assert.Equal(PhraseAnalysisOutcome.MalformedJson, result.Outcome);
    }

    [Fact]
    public async Task Gemini_interactions_protocol_builds_snake_case_request_sends_goog_key_and_reads_model_output_steps()
    {
        var settings = new FakeSettings("secret-gemini-key");
        settings.SetValue(LlmSettingsKeys.Protocol, LlmProtocolIds.GeminiInteractions);
        settings.SetValue(LlmSettingsKeys.Endpoint, "https://generativelanguage.googleapis.com/v1beta/interactions");
        settings.SetValue(LlmSettingsKeys.Model, "models/gemini-3.6-flash");

        string? capturedBody = null;
        string? capturedGoogKey = null;
        string? capturedAuth = null;
        var paths = new List<string>();
        var payloadJson = """{"groups":[],"words":[{"headword":"あ","reading":"","pos":"感動詞","meaning":"ah","grammar":"interjection"}],"translation":"Ah."}""";
        var interactionsEnvelope = JsonSerializer.Serialize(new
        {
            id = "int_123",
            status = "completed",
            steps = new object[]
            {
                new { type = "thought", signature = "sig" },
                new { type = "model_output", content = new[] { new { type = "text", text = payloadJson } } },
            },
        });

        var handler = new StubHandler(HttpStatusCode.OK, interactionsEnvelope, captureRequest: request =>
        {
            paths.Add(request.RequestUri!.AbsolutePath);
            capturedAuth = request.Headers.Authorization?.ToString();
            capturedGoogKey = request.Headers.TryGetValues("x-goog-api-key", out var values) ? values.Single() : null;
            capturedBody = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
        });
        var analyzer = new LlmPhraseAnalyzer(settings, new HttpClient(handler));

        var result = await analyzer.AnalyzeAsync(Request());

        Assert.True(result.Succeeded);
        Assert.Equal(["/v1beta/interactions"], paths);
        Assert.Equal("secret-gemini-key", capturedGoogKey);
        Assert.Null(capturedAuth);
        Assert.Equal("Ah.", result.Translation);
        Assert.Equal("ah", Assert.Single(result.Words).Meaning);

        using var doc = JsonDocument.Parse(capturedBody!);
        var root = doc.RootElement;
        Assert.Equal("gemini-3.6-flash", root.GetProperty("model").GetString());
        Assert.True(root.TryGetProperty("system_instruction", out _));
        Assert.True(root.TryGetProperty("input", out _));
        Assert.False(root.GetProperty("store").GetBoolean());
        Assert.False(root.TryGetProperty("response_mime_type", out _));
        var config = root.GetProperty("generation_config");
        Assert.Equal(4096, config.GetProperty("max_output_tokens").GetInt32());
        Assert.Equal("minimal", config.GetProperty("thinking_level").GetString());
        Assert.False(config.TryGetProperty("temperature", out _));
        var responseFormat = root.GetProperty("response_format");
        Assert.Equal("text", responseFormat.GetProperty("type").GetString());
        Assert.Equal("application/json", responseFormat.GetProperty("mime_type").GetString());
        Assert.True(responseFormat.GetProperty("schema").GetProperty("properties").GetProperty("words").GetProperty("items").GetProperty("properties").TryGetProperty("reading", out _));
    }

    [Fact]
    public async Task Gemini_interactions_protocol_returns_malformed_json_when_only_thought_steps_are_present()
    {
        var settings = new FakeSettings("secret-gemini-key");
        settings.SetValue(LlmSettingsKeys.Protocol, LlmProtocolIds.GeminiInteractions);
        settings.SetValue(LlmSettingsKeys.Endpoint, "https://generativelanguage.googleapis.com/v1beta/interactions");
        var thoughtOnlyEnvelope = """{"steps":[{"type":"thought","signature":"sig"}]}""";
        var analyzer = new LlmPhraseAnalyzer(settings, new HttpClient(new StubHandler(HttpStatusCode.OK, thoughtOnlyEnvelope)));

        var result = await analyzer.AnalyzeAsync(Request());

        Assert.Equal(PhraseAnalysisOutcome.MalformedJson, result.Outcome);
    }

    [Theory]
    [InlineData("gemini-4-hydrogen", "low")]
    [InlineData("gemini-4-neon", "low")]
    [InlineData("gemini-3.8-flash", "low")]
    [InlineData("gemini-3.1-pro-preview", "low")]
    [InlineData("gemini-2.5-flash", "low")]
    [InlineData("gemini-3.6-flash", "minimal")]
    [InlineData("gemini-3.5-flash-lite", "minimal")]
    [InlineData("gemini-3.1-flash-lite", "minimal")]
    [InlineData("gemini-3-flash-preview", "minimal")]
    public void Gemini_interactions_selects_lowest_supported_thinking_level_for_model(string model, string expectedLevel)
    {
        var body = new GeminiInteractionsProtocol().BuildBody(new LlmRequestOptions("sys", "user", model));
        using var doc = JsonDocument.Parse(body);
        Assert.Equal(expectedLevel, doc.RootElement.GetProperty("generation_config").GetProperty("thinking_level").GetString());
    }

    [Theory]
    [InlineData("gemini-2.5-flash", 0, null)]
    [InlineData("models/gemini-2.5-flash", 0, null)]
    [InlineData("gemini-2.5-flash-lite", 0, null)]
    [InlineData("gemini-2.5-pro", 128, null)]
    [InlineData("gemini-3.6-flash", null, "MINIMAL")]
    [InlineData("gemini-3.5-flash-lite", null, "MINIMAL")]
    [InlineData("gemini-3-flash-preview", null, "MINIMAL")]
    [InlineData("gemini-4-hydrogen", null, "LOW")]
    [InlineData("gemini-3.8-flash", null, "LOW")]
    [InlineData("gemini-3.1-pro-preview", null, "LOW")]
    [InlineData("gemini-2.0-flash", null, null)]
    [InlineData("gemini-1.5-pro", null, null)]
    public void Gemini_generateContent_selects_minimum_supported_thinking_config_for_model(
        string model, int? expectedBudget, string? expectedLevel)
    {
        var body = new GeminiGenerateContentProtocol().BuildBody(new LlmRequestOptions("sys", "user", model));
        using var doc = JsonDocument.Parse(body);
        var genConfig = doc.RootElement.GetProperty("generationConfig");

        if (expectedBudget is null && expectedLevel is null)
        {
            Assert.False(genConfig.TryGetProperty("thinkingConfig", out _));
            return;
        }

        var thinkingConfig = genConfig.GetProperty("thinkingConfig");
        if (expectedBudget is { } budget)
        {
            Assert.Equal(budget, thinkingConfig.GetProperty("thinkingBudget").GetInt32());
            Assert.False(thinkingConfig.TryGetProperty("thinkingLevel", out _));
        }
        else
        {
            Assert.Equal(expectedLevel, thinkingConfig.GetProperty("thinkingLevel").GetString());
            Assert.False(thinkingConfig.TryGetProperty("thinkingBudget", out _));
        }
    }

    private static PhraseAnalysisRequest Request()
        => new(Guid.Parse("0123456789abcdef0123456789abcdef"), "s0", "あ", [new SentenceTokenReference(0, 0, 0, 0, Token(), [new ScreenRect(0, 0, 10, 20)])], []);

    private static Token Token()
        => new("あ", "あ", "あ", "あ", "あ", "あ",
            new PartsOfSpeech("", "", "", ""), "", "", "", 0);

    private sealed class FakeSettings : KotobaSenpai.TestSupport.SettingsStub
    {
        private readonly Dictionary<string, string?> _values = new()
        {
            [LlmSettingsKeys.ApiKey] = null,
            [LlmSettingsKeys.Endpoint] = "https://example.com",
            [LlmSettingsKeys.Model] = "test-model",
            [LlmSettingsKeys.Protocol] = LlmProtocolIds.OpenAiChat,
        };

        public FakeSettings(string? apiKey = null) => _values[LlmSettingsKeys.ApiKey] = apiKey;
        public override string? GetValue(string key) => _values.GetValueOrDefault(key);
        public override void SetValue(string key, string? value) => _values[key] = value;
    }

    private sealed class FakeDiagnosticReporter : IDiagnosticReporter
    {
        public Guid RecognitionId { get; private set; }
        public string? SegmentId { get; private set; }
        public string? RequestJson { get; private set; }
        public string? ResponseJson { get; private set; }
        public string GroupsJson { get; private set; } = string.Empty;
        public string WordsJson { get; private set; } = string.Empty;
        public void RecordTokens(Guid recognitionId, WindowTarget target, IReadOnlyList<GroupedWord> groupedWords) { }
        public void RecordPhraseAnalysis(Guid recognitionId, PhraseAnalysisOutcome outcome, IReadOnlyList<PhraseGroupView> groups, string? warning) { }
        public void RecordLlmExchange(Guid recognitionId, string segmentId, string requestJson, string responseJson, string groupsJson, string wordsJson)
        {
            RecognitionId = recognitionId;
            SegmentId = segmentId;
            RequestJson = requestJson;
            ResponseJson = responseJson;
            GroupsJson = groupsJson;
            WordsJson = wordsJson;
        }
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly HttpStatusCode _status;
        private readonly string _body;
        private readonly Exception? _throwEx;
        private readonly Action<string>? _captureAuth;
        private readonly Action<HttpRequestMessage>? _captureRequest;
        public bool WasCalled { get; private set; }

        public StubHandler(HttpStatusCode status, string body, Action<string>? captureAuth = null, Action<HttpRequestMessage>? captureRequest = null)
            => (_status, _body, _captureAuth, _captureRequest) = (status, body, captureAuth, captureRequest);

        public StubHandler(Exception throwEx)
            => (_body, _throwEx) = ("", throwEx);

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            WasCalled = true;
            if (_throwEx is not null)
                throw _throwEx;
            _captureAuth?.Invoke(request.Headers.Authorization?.ToString() ?? "");
            _captureRequest?.Invoke(request);
            return Task.FromResult(new HttpResponseMessage(_status) { Content = new StringContent(_body, Encoding.UTF8) });
        }
    }
}

public sealed class LlmProtocolTuningTests
{
    private const string ChatEnvelope = """{"choices":[{"message":{"content":"{\"groups\":[],\"words\":[]}"}}]}""";
    private const string AnthropicEnvelope = """{"content":[{"type":"tool_use","name":"return_groups","input":{"groups":[],"words":[]}}]}""";
    private const string Rejected = """{"error":"unsupported field"}""";

    [Fact]
    public async Task A_proxy_rejecting_reasoning_effort_retries_on_the_same_endpoint_and_caches_the_accepted_shape()
    {
        var handler = new RecordingHandler(request => ReasoningEffort(request.Body) == "low"
            ? (HttpStatusCode.OK, ChatEnvelope)
            : (HttpStatusCode.BadRequest, Rejected));
        var analyzer = new LlmPhraseAnalyzer(Settings(), new HttpClient(handler));

        var first = await analyzer.AnalyzeAsync(Request());
        var second = await analyzer.AnalyzeAsync(Request());

        Assert.True(first.Succeeded);
        Assert.True(second.Succeeded);
        Assert.Equal(["none", "low", "low"], handler.Requests.Select(request => ReasoningEffort(request.Body)).ToArray());
        Assert.Single(handler.Requests.Select(request => request.Uri).Distinct());
    }

    [Fact]
    public async Task Every_rejected_shape_is_stepped_through_before_reporting_refused_on_the_same_address()
    {
        var handler = new RecordingHandler(_ => (HttpStatusCode.BadRequest, Rejected));
        var analyzer = new LlmPhraseAnalyzer(Settings(), new HttpClient(handler));

        var result = await analyzer.AnalyzeAsync(Request());

        Assert.Equal(PhraseAnalysisOutcome.Refused, result.Outcome);
        Assert.Equal(["none", "low", "<omitted>"],
            handler.Requests.Select(request => ReasoningEffort(request.Body)).ToArray());
        Assert.All(handler.Requests, request => Assert.Equal("/", request.Uri.AbsolutePath));
    }

    [Fact]
    public async Task An_anthropic_proxy_rejecting_cache_control_falls_back_and_caches_the_downgrade()
    {
        var handler = new RecordingHandler(request => request.Body.Contains("cache_control", StringComparison.Ordinal)
            ? (HttpStatusCode.BadRequest, Rejected)
            : (HttpStatusCode.OK, AnthropicEnvelope));
        var analyzer = new LlmPhraseAnalyzer(
            Settings(LlmProtocolIds.Anthropic, "https://example.com/v1/messages"), new HttpClient(handler));

        var first = await analyzer.AnalyzeAsync(Request());
        var second = await analyzer.AnalyzeAsync(Request());

        Assert.True(first.Succeeded);
        Assert.True(second.Succeeded);
        Assert.Equal(3, handler.Requests.Count);
        Assert.All(handler.Requests, request => Assert.Equal("/v1/messages", request.Uri.AbsolutePath));
        Assert.DoesNotContain("cache_control", handler.Requests[2].Body);
    }

    [Fact]
    public async Task Single_endpoint_probes_do_not_step_through_compatibility_downgrades()
    {
        var handler = new RecordingHandler(_ => (HttpStatusCode.BadRequest, Rejected));
        var analyzer = new LlmPhraseAnalyzer(Settings(), new HttpClient(handler));

        var result = await analyzer.ProbeSingleEndpointAsync(Request(),
            new LlmConfiguration(LlmProtocolIds.OpenAiChat, "https://example.com", "secret", "test-model"));

        Assert.Equal(PhraseAnalysisOutcome.Refused, result.Outcome);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task Single_endpoint_probes_ignore_a_downgrade_learned_by_the_real_analysis_path()
    {
        var handler = new RecordingHandler(request => ReasoningEffort(request.Body) == "low"
            ? (HttpStatusCode.OK, ChatEnvelope)
            : (HttpStatusCode.BadRequest, Rejected));
        var analyzer = new LlmPhraseAnalyzer(Settings(), new HttpClient(handler));

        Assert.True((await analyzer.AnalyzeAsync(Request())).Succeeded);
        var probe = await analyzer.ProbeSingleEndpointAsync(Request(),
            new LlmConfiguration(LlmProtocolIds.OpenAiChat, "https://example.com", "secret", "test-model"));

        Assert.Equal(PhraseAnalysisOutcome.Refused, probe.Outcome);
        Assert.Equal(["none", "low", "none"],
            handler.Requests.Select(request => ReasoningEffort(request.Body)).ToArray());
    }

    [Fact]
    public async Task A_downgrade_from_one_address_is_not_carried_to_the_next_candidate()
    {
        var handler = new RecordingHandler(request =>
        {
            var effort = ReasoningEffort(request.Body);
            if (request.Uri.AbsolutePath != "/")
                return effort == "none" ? (HttpStatusCode.OK, ChatEnvelope) : (HttpStatusCode.BadRequest, Rejected);
            return effort == "none" ? (HttpStatusCode.BadRequest, Rejected) : (HttpStatusCode.NotFound, "");
        });
        var analyzer = new LlmPhraseAnalyzer(Settings(), new HttpClient(handler));

        var result = await analyzer.AnalyzeAsync(Request());

        Assert.True(result.Succeeded);
        Assert.Equal(["none", "low", "none"],
            handler.Requests.Select(request => ReasoningEffort(request.Body)).ToArray());
    }

    private static string ReasoningEffort(string body)
    {
        using var document = JsonDocument.Parse(body);
        return document.RootElement.TryGetProperty("reasoning_effort", out var value)
            ? value.GetString() ?? string.Empty
            : "<omitted>";
    }

    private static ISettingsService Settings(
        string protocol = LlmProtocolIds.OpenAiChat, string endpoint = "https://example.com")
        => new TuningSettings(protocol, endpoint);

    private static PhraseAnalysisRequest Request()
        => new(Guid.Parse("0123456789abcdef0123456789abcdef"), "s0", "あ",
            [
                new SentenceTokenReference(0, 0, 0, 0,
                    new Token("あ", "あ", "あ", "あ", "あ", "あ", new PartsOfSpeech("", "", "", ""), "", "", "", 0),
                    [new ScreenRect(0, 0, 10, 20)]),
            ],
            []);

    private sealed class TuningSettings(string protocol, string endpoint) : KotobaSenpai.TestSupport.SettingsStub
    {
        public override string? GetValue(string key) => key switch
        {
            LlmSettingsKeys.Endpoint => endpoint,
            LlmSettingsKeys.Protocol => protocol,
            LlmSettingsKeys.ApiKey => "secret",
            LlmSettingsKeys.Model => "test-model",
            _ => null,
        };

        public override void SetValue(string key, string? value) { }
    }

    private sealed record SentRequest(Uri Uri, string Body);

    private sealed class RecordingHandler(
        Func<SentRequest, (HttpStatusCode Status, string Body)> respond) : HttpMessageHandler
    {
        public List<SentRequest> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var sent = new SentRequest(request.RequestUri!,
                await request.Content!.ReadAsStringAsync(cancellationToken));
            Requests.Add(sent);
            var (status, body) = respond(sent);
            return new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }
}
