using System.Net;
using System.Text;
using System.Text.Json;
using KotobaSenpai.Core.Diagnostics;
using KotobaSenpai.Core.Llm;
using KotobaSenpai.Core.Logging;
using KotobaSenpai.Core.PhraseAnalysis;
using KotobaSenpai.Core.Settings;
using KotobaSenpai.Core.TargetWindow;
using KotobaSenpai.Core.WordGrouping;
using KotobaSenpai.Platform.Windows.Llm;
using LlmSettingsKeys = KotobaSenpai.Core.Llm.LlmSettingsKeys;

namespace KotobaSenpai.Platform.Windows.Tests;

public sealed class LlmEndpointFallbackTests
{
    public static TheoryData<string, string, string[]> CandidateCases => new()
    {
        { LlmProtocolIds.OpenAiChat, "https://provider.example", ["/", "/v1/chat/completions", "/chat/completions"] },
        { LlmProtocolIds.OpenAiChat, "https://provider.example/v1/", ["/v1/", "/v1/chat/completions"] },
        { LlmProtocolIds.OpenAiChat, "https://provider.example/gateway", ["/gateway", "/gateway/v1/chat/completions", "/gateway/chat/completions"] },
        { LlmProtocolIds.OpenAiChat, "https://provider.example/v1/chat/completions", ["/v1/chat/completions"] },
        { LlmProtocolIds.OpenAiChat, "https://provider.example/chat/completions", ["/chat/completions", "/v1/chat/completions"] },
        { LlmProtocolIds.OpenAiResponses, "https://provider.example", ["/", "/v1/responses", "/responses"] },
        { LlmProtocolIds.OpenAiResponses, "https://provider.example/v1/responses", ["/v1/responses"] },
        { LlmProtocolIds.Anthropic, "https://provider.example", ["/", "/v1/messages", "/anthropic/v1/messages"] },
        { LlmProtocolIds.Anthropic, "https://provider.example/v1", ["/v1", "/v1/messages", "/anthropic/v1/messages"] },
        { LlmProtocolIds.Anthropic, "https://provider.example/anthropic", ["/anthropic", "/anthropic/v1/messages"] },
        { LlmProtocolIds.Anthropic, "https://provider.example/anthropic/v1/", ["/anthropic/v1/", "/anthropic/v1/messages"] },
        { LlmProtocolIds.Anthropic, "https://provider.example/v1/messages", ["/v1/messages", "/anthropic/v1/messages"] },
        { LlmProtocolIds.Anthropic, "https://provider.example/anthropic/v1/messages", ["/anthropic/v1/messages"] },
        { LlmProtocolIds.Anthropic, "https://provider.example/gateway/v1", ["/gateway/v1", "/gateway/v1/messages", "/gateway/anthropic/v1/messages"] },
        { LlmProtocolIds.Gemini, "https://generativelanguage.googleapis.com", ["/", "/v1beta/models/test-model:generateContent", "/v1/models/test-model:generateContent", "/models/test-model:generateContent"] },
        { LlmProtocolIds.Gemini, "https://generativelanguage.googleapis.com/v1beta", ["/v1beta", "/v1beta/models/test-model:generateContent"] },
        { LlmProtocolIds.Gemini, "https://generativelanguage.googleapis.com/v1beta/", ["/v1beta/", "/v1beta/models/test-model:generateContent"] },
        { LlmProtocolIds.Gemini, "https://generativelanguage.googleapis.com/v1beta/models/test-model:generateContent", ["/v1beta/models/test-model:generateContent"] },
        { LlmProtocolIds.Gemini, "https://provider.example/gateway", ["/gateway", "/gateway/v1beta/models/test-model:generateContent", "/gateway/v1/models/test-model:generateContent", "/gateway/models/test-model:generateContent"] },
        { LlmProtocolIds.GeminiInteractions, "https://generativelanguage.googleapis.com", ["/", "/v1beta/interactions", "/v1/interactions", "/interactions"] },
        { LlmProtocolIds.GeminiInteractions, "https://generativelanguage.googleapis.com/v1beta", ["/v1beta", "/v1beta/interactions"] },
        { LlmProtocolIds.GeminiInteractions, "https://generativelanguage.googleapis.com/v1beta/", ["/v1beta/", "/v1beta/interactions"] },
        { LlmProtocolIds.GeminiInteractions, "https://generativelanguage.googleapis.com/v1", ["/v1", "/v1/interactions"] },
        { LlmProtocolIds.GeminiInteractions, "https://generativelanguage.googleapis.com/v1beta/interactions", ["/v1beta/interactions"] },
        { LlmProtocolIds.GeminiInteractions, "https://provider.example/gateway", ["/gateway", "/gateway/v1beta/interactions", "/gateway/v1/interactions", "/gateway/interactions"] },
    };

    [Theory]
    [InlineData(LlmProtocolIds.OpenAiChat)]
    [InlineData(LlmProtocolIds.OpenAiResponses)]
    [InlineData(LlmProtocolIds.Anthropic)]
    [InlineData(LlmProtocolIds.Gemini)]
    [InlineData(LlmProtocolIds.GeminiInteractions)]
    public async Task Posts_to_the_configured_url_unchanged_and_stops_on_success(string protocol)
    {
        const string endpoint = "https://provider.example/custom/execute/?api-version=2026-01-01";
        var handler = new RecordingHandler((_, _) => Response(HttpStatusCode.OK, Envelope(protocol)));
        var analyzer = CreateAnalyzer(endpoint, protocol, handler);

        var result = await analyzer.AnalyzeAsync(Request());

        Assert.True(result.Succeeded);
        var sent = Assert.Single(handler.Requests);
        Assert.Equal(endpoint, sent.Uri.AbsoluteUri);
    }

    [Theory]
    [MemberData(nameof(CandidateCases))]
    public async Task Tries_each_unique_protocol_candidate_once_before_reporting_exhaustion(
        string protocol, string endpoint, string[] expectedPaths)
    {
        var handler = new RecordingHandler((_, _) => Response(HttpStatusCode.NotFound, ""));
        var analyzer = CreateAnalyzer(endpoint, protocol, handler);

        var result = await analyzer.AnalyzeAsync(Request());

        Assert.Equal(expectedPaths, handler.Requests.Select(request => request.Uri.AbsolutePath));
        Assert.Equal(handler.Requests.Count, handler.Requests.Select(request => request.Uri).Distinct().Count());
        Assert.Equal(PhraseAnalysisOutcome.Refused, result.Outcome);
        Assert.Contains("404", result.Warning!);
        Assert.Contains($"{expectedPaths.Length} endpoint(s)", result.Warning!);
    }

    [Theory]
    [InlineData(LlmProtocolIds.OpenAiChat, HttpStatusCode.NotFound)]
    [InlineData(LlmProtocolIds.OpenAiResponses, HttpStatusCode.NotFound)]
    [InlineData(LlmProtocolIds.Anthropic, HttpStatusCode.NotFound)]
    [InlineData(LlmProtocolIds.Gemini, HttpStatusCode.NotFound)]
    [InlineData(LlmProtocolIds.GeminiInteractions, HttpStatusCode.NotFound)]
    [InlineData(LlmProtocolIds.OpenAiChat, HttpStatusCode.MethodNotAllowed)]
    [InlineData(LlmProtocolIds.OpenAiResponses, HttpStatusCode.MethodNotAllowed)]
    [InlineData(LlmProtocolIds.Anthropic, HttpStatusCode.MethodNotAllowed)]
    [InlineData(LlmProtocolIds.Gemini, HttpStatusCode.MethodNotAllowed)]
    [InlineData(LlmProtocolIds.GeminiInteractions, HttpStatusCode.MethodNotAllowed)]
    public async Task Reuses_the_body_and_protocol_authentication_on_fallback_and_stops_on_success(
        string protocol, HttpStatusCode firstStatus)
    {
        var handler = new RecordingHandler((attempt, _) => attempt == 1
            ? Response(firstStatus, "")
            : Response(HttpStatusCode.OK, Envelope(protocol)));
        var analyzer = CreateAnalyzer("https://provider.example/gateway?api-version=v1", protocol, handler);

        var result = await analyzer.AnalyzeAsync(Request());

        Assert.True(result.Succeeded);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal(handler.Requests[0].Body, handler.Requests[1].Body);
        Assert.All(handler.Requests, sent =>
        {
            Assert.Equal("?api-version=v1", sent.Uri.Query);
            if (protocol == LlmProtocolIds.Anthropic)
            {
                Assert.Equal("secret-api-key", sent.ApiKey);
                Assert.Equal("2023-06-01", sent.Version);
                Assert.Null(sent.Authorization);
                Assert.Null(sent.GoogApiKey);
            }
            else if (protocol is LlmProtocolIds.Gemini or LlmProtocolIds.GeminiInteractions)
            {
                Assert.Equal("secret-api-key", sent.GoogApiKey);
                Assert.Null(sent.Authorization);
                Assert.Null(sent.ApiKey);
            }
            else
            {
                Assert.Equal("Bearer secret-api-key", sent.Authorization);
                Assert.Null(sent.ApiKey);
                Assert.Null(sent.GoogApiKey);
            }
        });
    }

    [Fact]
    public async Task Prefers_the_working_responses_address_and_learns_a_replacement_after_a_routing_error()
    {
        var handler = new RecordingHandler((attempt, _) => attempt is 1 or 4 or 5
            ? Response(HttpStatusCode.NotFound, "")
            : Response(HttpStatusCode.OK, Envelope(LlmProtocolIds.OpenAiResponses)));
        var analyzer = CreateAnalyzer("https://provider.example", LlmProtocolIds.OpenAiResponses, handler);

        var first = await analyzer.AnalyzeAsync(Request());
        var second = await analyzer.AnalyzeAsync(Request());
        var third = await analyzer.AnalyzeAsync(Request());
        var fourth = await analyzer.AnalyzeAsync(Request());

        Assert.All(new[] { first, second, third, fourth }, result => Assert.True(result.Succeeded));
        Assert.Equal("https://provider.example/v1/responses", first.Endpoint);
        Assert.Equal(first.Endpoint, second.Endpoint);
        Assert.Equal("https://provider.example/responses", third.Endpoint);
        Assert.Equal(third.Endpoint, fourth.Endpoint);
        Assert.Equal(["/", "/v1/responses", "/v1/responses", "/v1/responses", "/", "/responses", "/responses"],
            handler.Requests.Select(request => request.Uri.AbsolutePath));
    }

    [Fact]
    public async Task Discards_a_preferred_address_that_returns_method_not_allowed_even_when_fallback_fails()
    {
        var handler = new RecordingHandler((attempt, _) => attempt switch
        {
            1 => Response(HttpStatusCode.NotFound, ""),
            3 => Response(HttpStatusCode.MethodNotAllowed, ""),
            4 => Response(HttpStatusCode.Unauthorized, ""),
            _ => Response(HttpStatusCode.OK, Envelope(LlmProtocolIds.OpenAiResponses)),
        });
        var analyzer = CreateAnalyzer("https://provider.example", LlmProtocolIds.OpenAiResponses, handler);

        Assert.True((await analyzer.AnalyzeAsync(Request())).Succeeded);
        var refused = await analyzer.AnalyzeAsync(Request());
        Assert.Equal(PhraseAnalysisOutcome.Refused, refused.Outcome);
        Assert.Equal(401, refused.ProviderStatusCode);
        Assert.True((await analyzer.AnalyzeAsync(Request())).Succeeded);
        Assert.Equal(["/", "/v1/responses", "/v1/responses", "/", "/"],
            handler.Requests.Select(request => request.Uri.AbsolutePath));
    }

    [Theory]
    [InlineData("https://provider.example?tenant=other", LlmProtocolIds.OpenAiResponses, false)]
    [InlineData("https://provider.example?tenant=original", LlmProtocolIds.OpenAiChat, false)]
    [InlineData("https://provider.example?tenant=original", LlmProtocolIds.OpenAiResponses, true)]
    public async Task Starts_at_the_configured_address_for_another_route_or_a_single_endpoint_probe(
        string endpoint, string protocol, bool singleEndpoint)
    {
        var handler = new RecordingHandler((attempt, _) => attempt == 1
            ? Response(HttpStatusCode.NotFound, "")
            : Response(HttpStatusCode.OK, Envelope(attempt == 2 ? LlmProtocolIds.OpenAiResponses : protocol)));
        var analyzer = CreateAnalyzer("https://provider.example?tenant=original", LlmProtocolIds.OpenAiResponses, handler);

        Assert.True((await analyzer.AnalyzeAsync(Request())).Succeeded);
        var configuration = new LlmConfiguration(protocol, endpoint, "secret-api-key", "test-model");
        var result = singleEndpoint
            ? await analyzer.ProbeSingleEndpointAsync(Request(), configuration)
            : await analyzer.AnalyzeAsync(Request(), configuration);
        Assert.True(result.Succeeded);

        var sent = Assert.Single(handler.Requests.Skip(2));
        Assert.Equal(new Uri(endpoint).AbsoluteUri, sent.Uri.AbsoluteUri);
    }

    [Fact]
    public async Task Does_not_prefer_a_fallback_address_that_returned_an_incompatible_response()
    {
        var handler = new RecordingHandler((attempt, _) => attempt switch
        {
            1 => Response(HttpStatusCode.NotFound, ""),
            2 or 3 => Response(HttpStatusCode.OK, "not JSON"),
            _ => Response(HttpStatusCode.OK, Envelope(LlmProtocolIds.OpenAiResponses)),
        });
        var analyzer = CreateAnalyzer("https://provider.example", LlmProtocolIds.OpenAiResponses, handler);

        Assert.Equal(PhraseAnalysisOutcome.MalformedJson, (await analyzer.AnalyzeAsync(Request())).Outcome);
        Assert.True((await analyzer.AnalyzeAsync(Request())).Succeeded);
        Assert.Equal(["/", "/v1/responses", "/v1/responses", "/"], handler.Requests.Select(request => request.Uri.AbsolutePath));
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.UnprocessableEntity)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task Does_not_try_another_address_for_other_http_errors(HttpStatusCode status)
    {
        var handler = new RecordingHandler((_, _) => Response(status, """{"error":"Request rejected."}"""));

        var result = await CreateAnalyzer("https://provider.example", LlmProtocolIds.OpenAiChat, handler)
            .AnalyzeAsync(Request());

        Assert.Equal(PhraseAnalysisOutcome.Refused, result.Outcome);
        // HTTP 400 may be retried with a compatibility downgrade, but the address must never change.
        Assert.Single(handler.Requests.Select(request => request.Uri).Distinct());
        Assert.Contains(((int)status).ToString(), result.Warning!);
    }

    [Fact]
    public async Task Does_not_try_another_address_for_a_malformed_successful_response()
    {
        var handler = new RecordingHandler((_, _) => Response(HttpStatusCode.OK, "not JSON"));

        var result = await CreateAnalyzer("https://provider.example", LlmProtocolIds.OpenAiChat, handler)
            .AnalyzeAsync(Request());

        Assert.Equal(PhraseAnalysisOutcome.MalformedJson, result.Outcome);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Single(handler.Requests.Select(request => request.Uri).Distinct());
    }

    [Fact]
    public async Task Cancellation_after_the_first_attempt_prevents_further_requests()
    {
        using var cancellation = new CancellationTokenSource();
        var handler = new RecordingHandler((_, _) =>
        {
            cancellation.Cancel();
            return Response(HttpStatusCode.NotFound, "");
        });

        var result = await CreateAnalyzer("https://provider.example", LlmProtocolIds.OpenAiChat, handler)
            .AnalyzeAsync(Request(), cancellation.Token);

        Assert.Equal(PhraseAnalysisOutcome.Cancelled, result.Outcome);
        Assert.Single(handler.Requests);
    }

    [Theory]
    [InlineData(true, PhraseAnalysisOutcome.Timeout, 3)]
    [InlineData(false, PhraseAnalysisOutcome.TransportError, 1)]
    public async Task Does_not_try_another_address_after_transport_failure(bool timeout, PhraseAnalysisOutcome expected, int expectedAttempts)
    {
        var handler = new RecordingHandler((_, _) => timeout
            ? throw new TaskCanceledException("Request timed out.")
            : throw new HttpRequestException("Connection failed."));

        var result = await CreateAnalyzer("https://provider.example", LlmProtocolIds.OpenAiChat, handler)
            .AnalyzeAsync(Request());

        Assert.Equal(expected, result.Outcome);
        Assert.Equal(expectedAttempts, handler.Requests.Count);
        Assert.Single(handler.Requests.Select(request => request.Uri).Distinct());
    }

    [Fact]
    public async Task Stops_when_a_later_candidate_returns_a_non_routing_error()
    {
        var handler = new RecordingHandler((attempt, _) =>
            Response(attempt == 1 ? HttpStatusCode.NotFound : HttpStatusCode.Unauthorized, ""));

        var result = await CreateAnalyzer("https://provider.example", LlmProtocolIds.OpenAiChat, handler)
            .AnalyzeAsync(Request());

        Assert.Equal(PhraseAnalysisOutcome.Refused, result.Outcome);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Contains("401", result.Warning!);
    }

    [Fact]
    public async Task Records_each_failed_attempt_and_redacts_reflected_api_keys()
    {
        var reporter = new RecordingReporter();
        var logger = new RecordingLogger();
        const string error = """{"error":{"message":"Rejected secret-api-key"}}""";
        var handler = new RecordingHandler((attempt, _) => attempt < 3
            ? Response(HttpStatusCode.NotFound, error)
            : Response(HttpStatusCode.OK, Envelope(LlmProtocolIds.OpenAiChat)));
        var analyzer = CreateAnalyzer("https://provider.example?token=secret-api-key",
            LlmProtocolIds.OpenAiChat, handler, reporter, logger);

        var result = await analyzer.AnalyzeAsync(Request());

        Assert.True(result.Succeeded);
        Assert.Equal(3, handler.Requests.Count);
        Assert.Equal(3, reporter.Exchanges.Count);
        Assert.All(reporter.Exchanges.Take(2), exchange => Assert.Contains("[REDACTED]", exchange.Response));
        Assert.All(reporter.Exchanges, exchange =>
        {
            Assert.DoesNotContain("secret-api-key", exchange.Request);
            Assert.DoesNotContain("secret-api-key", exchange.Response);
        });
        Assert.Equal(2, logger.Messages.Count(entry => entry.Level == LogLevel.Warning));
        Assert.Contains(logger.Messages, entry => entry.Message.Contains("/v1/chat/completions", StringComparison.Ordinal));
        Assert.All(logger.Messages, entry => Assert.DoesNotContain("secret-api-key", entry.Message));
    }

    [Fact]
    public async Task The_success_log_reports_the_real_status_code_and_the_accepted_address()
    {
        var logger = new RecordingLogger();
        using var handler = new RecordingHandler((_, _) =>
            Response(HttpStatusCode.Created, Envelope(LlmProtocolIds.OpenAiChat)));
        var analyzer = CreateAnalyzer("https://provider.example", LlmProtocolIds.OpenAiChat, handler, logger: logger);

        Assert.True((await analyzer.AnalyzeAsync(Request())).Succeeded);

        var sent = Assert.Single(handler.Requests);
        Assert.Contains(logger.Messages, entry => entry.Level == LogLevel.Information
            && entry.Message.Contains("returned 201", StringComparison.Ordinal)
            && entry.Message.Contains(sent.Uri.AbsolutePath, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Recovers_the_recorded_responses_payload_for_manotari_and_warns_once()
    {
        // Assistant text from the recorded response, without its transport metadata.
        const string content = """{"groups":[],"words":[{"headword":"目の当たり","pos":"名詞","meaning":"right before one's eyes; firsthand; directly witnessing","grammar":"Noun (often used as 目の当たりにする 'to witness firsthand' or 目の当たりに 'before one's very eyes'); here it appears alone as a noun phrase."}],"translation":"right before one's eyes; firsthand"}}""";
        var logger = new RecordingLogger();
        using var handler = new RecordingHandler((_, _) => Response(HttpStatusCode.OK, TextEnvelope(LlmProtocolIds.OpenAiResponses, content)));
        var analyzer = CreateAnalyzer("https://provider.example", LlmProtocolIds.OpenAiResponses, handler, logger: logger);

        var result = await analyzer.AnalyzeAsync(Request());

        Assert.True(result.Succeeded);
        var word = Assert.Single(result.Words);
        Assert.Equal("目の当たり", word.Headword);
        Assert.Null(word.Reading);
        Assert.Equal("right before one's eyes; firsthand", result.Translation);
        var warning = Assert.Single(logger.Messages, entry => entry.Level == LogLevel.Warning);
        Assert.Contains("Removed 1 extra closing brace(s)", warning.Message);
    }

    [Theory]
    [InlineData(LlmProtocolIds.OpenAiChat, "```json\r\n", "\r\n```", "Removed a Markdown code fence.")]
    [InlineData(LlmProtocolIds.OpenAiResponses, "```\n", "} }\n```", "Removed 2 extra closing brace(s)")]
    [InlineData(LlmProtocolIds.OpenAiResponses, "", "", null)]
    [InlineData(LlmProtocolIds.Anthropic, "", "", null)]
    [InlineData(LlmProtocolIds.Gemini, "", "", null)]
    [InlineData(LlmProtocolIds.Gemini, "```json\r\n", "\r\n```", "Removed a Markdown code fence.")]
    [InlineData(LlmProtocolIds.GeminiInteractions, "", "", null)]
    [InlineData(LlmProtocolIds.GeminiInteractions, "```json\r\n", "\r\n```", "Removed a Markdown code fence.")]
    public async Task Reads_contextual_words_and_recovers_supported_text_wrappers(
        string protocol, string prefix, string suffix, string? warningText)
    {
        const string payload = """{"groups":[],"words":[{"headword":"額","reading":"ひたい","pos":"noun","meaning":"forehead","grammar":"noun } used with に"}],"translation":"Sweat beads on the forehead."}""";
        var logger = new RecordingLogger();
        using var handler = new RecordingHandler((_, _) => Response(HttpStatusCode.OK, TextEnvelope(protocol, prefix + payload + suffix)));
        var analyzer = CreateAnalyzer("https://provider.example", protocol, handler, logger: logger);

        var result = await analyzer.AnalyzeAsync(Request());

        Assert.True(result.Succeeded);
        Assert.Equal("ひたい", Assert.Single(result.Words).Reading);
        Assert.Equal("Sweat beads on the forehead.", result.Translation);
        if (warningText is null)
            Assert.DoesNotContain(logger.Messages, entry => entry.Level == LogLevel.Warning);
        else
            Assert.Contains(warningText, Assert.Single(logger.Messages, entry => entry.Level == LogLevel.Warning).Message);
    }

    [Theory]
    [InlineData("{\"groups\": [")]
    [InlineData("{\"groups\":[],}")]
    [InlineData("{\"groups\":[]} {}")]
    [InlineData("{\"groups\":[]}} extra")]
    [InlineData("extra {\"groups\":[]}}")]
    [InlineData("```json\n{\"groups\":[]}\n```\n```\n{}\n```")]
    [InlineData("[]}")]
    public async Task Rejects_truncated_invalid_or_additional_content(string content)
    {
        using var handler = new RecordingHandler((_, _) => Response(HttpStatusCode.OK, TextEnvelope(LlmProtocolIds.OpenAiChat, content)));
        var result = await CreateAnalyzer("https://provider.example", LlmProtocolIds.OpenAiChat, handler).AnalyzeAsync(Request());

        Assert.Equal(PhraseAnalysisOutcome.MalformedJson, result.Outcome);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Single(handler.Requests.Select(request => request.Uri).Distinct());
    }

    [Fact]
    public async Task Single_endpoint_success_does_not_replace_the_cached_fallback()
    {
        const string endpoint = "https://provider.example";
        const string protocol = LlmProtocolIds.OpenAiResponses;
        using var handler = new RecordingHandler((attempt, _) => attempt == 1
            ? Response(HttpStatusCode.NotFound, "")
            : Response(HttpStatusCode.OK, Envelope(protocol)));
        var analyzer = CreateAnalyzer(endpoint, protocol, handler);

        Assert.True((await analyzer.AnalyzeAsync(Request())).Succeeded);
        Assert.True((await analyzer.ProbeSingleEndpointAsync(Request(), new(protocol, endpoint, "test-key", "test-model"))).Succeeded);
        Assert.True((await analyzer.AnalyzeAsync(Request())).Succeeded);

        Assert.Equal(["/", "/v1/responses", "/", "/v1/responses"], handler.Requests.Select(request => request.Uri.AbsolutePath));
    }

    [Fact]
    public async Task Particle_glossary_reuses_learned_endpoint_and_downgrade_from_shared_dispatcher()
    {
        const string endpoint = "https://provider.example";
        const string protocol = LlmProtocolIds.OpenAiChat;
        var glossaryPayload = JsonSerializer.Serialize(new
        {
            groups = Array.Empty<object>(),
            words = new[] { new { headword = "は", pos = "助詞・係助詞", meaning = "topic marker", grammar = "marks topic", reading = "" } },
        });
        var glossaryEnvelope = JsonSerializer.Serialize(new
        {
            choices = new[] { new { message = new { content = glossaryPayload } } },
        });
        using var handler = new RecordingHandler((attempt, request) =>
        {
            if (attempt == 1)
                return Response(HttpStatusCode.NotFound, "");
            if (attempt == 2)
                return Response(HttpStatusCode.BadRequest, """{"error":{"message":"unsupported reasoning_effort"}}""");
            return Response(HttpStatusCode.OK, attempt == 3 ? Envelope(protocol) : glossaryEnvelope);
        });
        var settings = new Settings(endpoint, protocol);
        var dispatcher = new LlmRequestDispatcher(new HttpClient(handler), new LlmProtocolRegistry());
        var analyzer = new LlmPhraseAnalyzer(settings, dispatcher);
        var generator = new LlmParticleGlossaryGenerator(settings, dispatcher);

        Assert.True((await analyzer.AnalyzeAsync(Request())).Succeeded);
        var glossary = await generator.GenerateAsync("English");

        Assert.NotNull(glossary);
        Assert.Equal(4, handler.Requests.Count);
        // Glossary call hits the learned fallback endpoint on the first try with the learned downgrade.
        Assert.Equal("/v1/chat/completions", handler.Requests[3].Uri.AbsolutePath);
        using var doc = JsonDocument.Parse(handler.Requests[3].Body);
        Assert.Equal("low", doc.RootElement.GetProperty("reasoning_effort").GetString());
    }

    [Fact]
    public async Task Gemini_normalizes_models_prefix_and_scopes_cached_endpoint_per_model()
    {
        using var handler = new RecordingHandler((_, _) => Response(HttpStatusCode.OK, Envelope(LlmProtocolIds.Gemini)));
        var analyzer = new LlmPhraseAnalyzer(new Settings("https://generativelanguage.googleapis.com", LlmProtocolIds.Gemini), new HttpClient(handler));

        var first = new LlmConfiguration(LlmProtocolIds.Gemini, "https://generativelanguage.googleapis.com/v1beta/models/gemini-2.5-flash:generateContent", "secret-api-key", "models/gemini-2.5-flash");
        var second = new LlmConfiguration(LlmProtocolIds.Gemini, "https://generativelanguage.googleapis.com/v1beta", "secret-api-key", "models/gemini-2.5-pro");

        Assert.True((await analyzer.AnalyzeAsync(Request(), first)).Succeeded);
        Assert.Equal("/v1beta/models/gemini-2.5-flash:generateContent", Assert.Single(handler.Requests).Uri.AbsolutePath);

        // When configured as base /v1beta, probe 404 -> fallback per model; cached endpoints must stay scoped per model.
        using var fallbackHandler = new RecordingHandler((attempt, _) => attempt is 1 or 4
            ? Response(HttpStatusCode.NotFound, "")
            : Response(HttpStatusCode.OK, Envelope(LlmProtocolIds.Gemini)));
        var fallbackAnalyzer = new LlmPhraseAnalyzer(new Settings("https://generativelanguage.googleapis.com/v1beta", LlmProtocolIds.Gemini), new HttpClient(fallbackHandler));

        Assert.True((await fallbackAnalyzer.AnalyzeAsync(Request(), second)).Succeeded);
        Assert.True((await fallbackAnalyzer.AnalyzeAsync(Request(), second)).Succeeded);
        Assert.True((await fallbackAnalyzer.AnalyzeAsync(Request(), second with { Model = "gemini-2.5-flash" })).Succeeded);

        Assert.Equal(
            [
                "/v1beta",
                "/v1beta/models/gemini-2.5-pro:generateContent",
                "/v1beta/models/gemini-2.5-pro:generateContent",
                "/v1beta",
                "/v1beta/models/gemini-2.5-flash:generateContent",
            ],
            fallbackHandler.Requests.Select(r => r.Uri.AbsolutePath));
    }

    private static string TextEnvelope(string protocol, string content) => protocol switch
    {
        LlmProtocolIds.OpenAiResponses => """{"output":[{"type":"message","content":[{"type":"output_text","text": """
            + JsonSerializer.Serialize(content) + "}]}]}",
        LlmProtocolIds.Anthropic => """{"content":[{"type":"tool_use","name":"return_groups","input": """ + content + "}]}",
        LlmProtocolIds.Gemini => JsonSerializer.Serialize(new { candidates = new[] { new { content = new { parts = new[] { new { text = content } } } } } }),
        LlmProtocolIds.GeminiInteractions => JsonSerializer.Serialize(new { steps = new[] { new { type = "model_output", content = new[] { new { type = "text", text = content } } } } }),
        _ => JsonSerializer.Serialize(new { choices = new[] { new { message = new { content } } } }),
    };

    [Fact]
    public async Task Retries_http_429_respecting_retry_after_header_and_succeeds()
    {
        var delays = new List<TimeSpan>();
        var handler = new RecordingHandler((attempt, _) =>
        {
            if (attempt == 1)
            {
                var limited = Response(HttpStatusCode.TooManyRequests, """{"error":"rate limited"}""");
                limited.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(2));
                return limited;
            }
            return Response(HttpStatusCode.OK, Envelope(LlmProtocolIds.OpenAiChat));
        });
        var analyzer = CreateAnalyzer("https://provider.example", LlmProtocolIds.OpenAiChat, handler,
            delayAsync: (delay, _) => { delays.Add(delay); return Task.CompletedTask; });

        var result = await analyzer.AnalyzeAsync(Request());

        Assert.True(result.Succeeded);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal([TimeSpan.FromSeconds(2)], delays);
    }

    [Fact]
    public async Task Retries_http_503_up_to_limit_with_exponential_backoff_and_succeeds()
    {
        var delays = new List<TimeSpan>();
        var handler = new RecordingHandler((attempt, _) => attempt <= 2
            ? Response(HttpStatusCode.ServiceUnavailable, """{"error":"overloaded"}""")
            : Response(HttpStatusCode.OK, Envelope(LlmProtocolIds.OpenAiChat)));
        var analyzer = CreateAnalyzer("https://provider.example", LlmProtocolIds.OpenAiChat, handler,
            delayAsync: (delay, _) => { delays.Add(delay); return Task.CompletedTask; },
            nextJitter: () => 0.0);

        var result = await analyzer.AnalyzeAsync(Request());

        Assert.True(result.Succeeded);
        Assert.Equal(3, handler.Requests.Count);
        Assert.Equal([TimeSpan.FromMilliseconds(500), TimeSpan.FromMilliseconds(1000)], delays);
    }

    [Fact]
    public async Task Retries_transient_timeout_and_succeeds_on_later_attempt()
    {
        var delays = new List<TimeSpan>();
        var handler = new RecordingHandler((attempt, _) => attempt == 1
            ? throw new TaskCanceledException("Timed out.")
            : Response(HttpStatusCode.OK, Envelope(LlmProtocolIds.OpenAiChat)));
        var analyzer = CreateAnalyzer("https://provider.example", LlmProtocolIds.OpenAiChat, handler,
            delayAsync: (delay, _) => { delays.Add(delay); return Task.CompletedTask; },
            nextJitter: () => 0.0);

        var result = await analyzer.AnalyzeAsync(Request());

        Assert.True(result.Succeeded);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal([TimeSpan.FromMilliseconds(500)], delays);
    }

    [Fact]
    public async Task Retries_malformed_json_once_and_succeeds_on_second_attempt()
    {
        var handler = new RecordingHandler((attempt, _) => attempt == 1
            ? Response(HttpStatusCode.OK, "not JSON")
            : Response(HttpStatusCode.OK, Envelope(LlmProtocolIds.OpenAiChat)));
        var analyzer = CreateAnalyzer("https://provider.example", LlmProtocolIds.OpenAiChat, handler);

        var result = await analyzer.AnalyzeAsync(Request());

        Assert.True(result.Succeeded);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task Stops_retrying_immediately_when_cancelled_during_backoff_delay()
    {
        using var cancellation = new CancellationTokenSource();
        var handler = new RecordingHandler((_, _) => Response(HttpStatusCode.TooManyRequests, ""));
        var analyzer = CreateAnalyzer("https://provider.example", LlmProtocolIds.OpenAiChat, handler,
            delayAsync: (_, token) =>
            {
                cancellation.Cancel();
                token.ThrowIfCancellationRequested();
                return Task.CompletedTask;
            });

        var result = await analyzer.AnalyzeAsync(Request(), cancellation.Token);

        Assert.Equal(PhraseAnalysisOutcome.Cancelled, result.Outcome);
        Assert.Single(handler.Requests);
    }

    private static LlmPhraseAnalyzer CreateAnalyzer(string endpoint, string protocol, RecordingHandler handler,
        IDiagnosticReporter? reporter = null, ILogger? logger = null,
        Func<TimeSpan, CancellationToken, Task>? delayAsync = null,
        Func<double>? nextJitter = null)
    {
        var dispatcher = new LlmRequestDispatcher(
            new HttpClient(handler),
            new LlmProtocolRegistry(),
            logger,
            delayAsync ?? ((_, _) => Task.CompletedTask),
            nextJitter ?? (() => 0.0));
        return new LlmPhraseAnalyzer(new Settings(endpoint, protocol), dispatcher, diagnostics: reporter, logger: logger);
    }

    private static PhraseAnalysisRequest Request()
        => new(Guid.NewGuid(), "s0", "Sample text.", [], []);

    private static HttpResponseMessage Response(HttpStatusCode status, string body)
        => new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static string Envelope(string protocol) => protocol switch
    {
        LlmProtocolIds.Anthropic => """{"content":[{"type":"tool_use","name":"return_groups","input":{"groups":[],"words":[]}}]}""",
        LlmProtocolIds.OpenAiResponses => """{"output":[{"type":"message","content":[{"type":"output_text","text":"{\"groups\":[],\"words\":[]}"}]}]}""",
        LlmProtocolIds.Gemini => """{"candidates":[{"content":{"parts":[{"text":"{\"groups\":[],\"words\":[]}"}]}}]}""",
        LlmProtocolIds.GeminiInteractions => """{"steps":[{"type":"model_output","content":[{"type":"text","text":"{\"groups\":[],\"words\":[]}"}]}]}""",
        _ => """{"choices":[{"message":{"content":"{\"groups\":[],\"words\":[]}"}}]}""",
    };

    private sealed class Settings(string endpoint, string protocol) : KotobaSenpai.TestSupport.SettingsStub
    {
        public override string? GetValue(string key) => key switch
        {
            LlmSettingsKeys.Endpoint => endpoint,
            LlmSettingsKeys.Protocol => protocol,
            LlmSettingsKeys.ApiKey => "secret-api-key",
            LlmSettingsKeys.Model => "test-model",
            _ => null,
        };

        public override void SetValue(string key, string? value) { }
    }

    private sealed record CapturedRequest(Uri Uri, string Body, string? Authorization, string? ApiKey, string? Version, string? GoogApiKey = null);

    private sealed class RecordingHandler(Func<int, CancellationToken, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<CapturedRequest> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Requests.Add(new CapturedRequest(request.RequestUri!, await request.Content!.ReadAsStringAsync(cancellationToken),
                request.Headers.Authorization?.ToString(),
                request.Headers.TryGetValues("x-api-key", out var keys) ? keys.Single() : null,
                request.Headers.TryGetValues("anthropic-version", out var versions) ? versions.Single() : null,
                request.Headers.TryGetValues("x-goog-api-key", out var googKeys) ? googKeys.Single() : null));
            return respond(Requests.Count, cancellationToken);
        }
    }

    private sealed class RecordingReporter : IDiagnosticReporter
    {
        public List<(string Request, string Response)> Exchanges { get; } = [];
        public void RecordTokens(Guid recognitionId, WindowTarget target, IReadOnlyList<GroupedWord> groupedWords) { }
        public void RecordPhraseAnalysis(Guid recognitionId, PhraseAnalysisOutcome outcome, IReadOnlyList<PhraseGroupView> groups, string? warning) { }
        public void RecordLlmExchange(Guid recognitionId, string segmentId, string requestJson, string responseJson, string groupsJson, string wordsJson)
            => Exchanges.Add((requestJson, responseJson));
    }

    private sealed class RecordingLogger : ILogger
    {
        public List<(LogLevel Level, string Message)> Messages { get; } = [];
        public void Log(LogLevel level, Exception? exception, string message, params object[] args)
            => Messages.Add((level, string.Format(System.Globalization.CultureInfo.InvariantCulture, message, args)));
    }
}
