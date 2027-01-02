using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using KotobaSenpai.Core.Anki;
using KotobaSenpai.Platform.Windows.Anki;

namespace KotobaSenpai.Platform.Windows.Tests.Anki;

public sealed class AnkiConnectHttpClientTests
{
    [Fact]
    public async Task GetVersionAsync_posts_json_and_parses_result()
    {
        string? capturedBody = null;
        using var http = new HttpClient(new StubHandler(async request =>
        {
            capturedBody = await request.Content!.ReadAsStringAsync();
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"result": 6, "error": null}""", Encoding.UTF8, "application/json"),
            };
        }));

        var client = new AnkiConnectHttpClient(http);
        var result = await client.GetVersionAsync(new AnkiConnectEndpoint("http://127.0.0.1:8765", "abc"));

        Assert.True(result.IsSuccess);
        Assert.Equal(6, result.Value);
        Assert.Contains("\"action\":\"version\"", capturedBody, StringComparison.Ordinal);
        Assert.Contains("\"key\":\"abc\"", capturedBody, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GetDeckNamesAsync_maps_socket_failure_to_connection_refused()
    {
        using var http = new HttpClient(new StubHandler(_ =>
            throw new HttpRequestException("Connection refused", new SocketException((int)SocketError.ConnectionRefused))));

        var client = new AnkiConnectHttpClient(http);
        var result = await client.GetDeckNamesAsync(AnkiConnectEndpoint.Default);

        Assert.False(result.IsSuccess);
        Assert.Equal(AnkiErrorCode.ConnectionRefused, result.ErrorCode);
    }

    [Fact]
    public async Task AddNoteAsync_maps_timeout_exception_to_timeout_error()
    {
        using var http = new HttpClient(new StubHandler(_ => throw new TaskCanceledException("Timed out")));

        var client = new AnkiConnectHttpClient(http);
        var note = new AnkiNotePayload("Default", "Basic", new Dictionary<string, string> { ["Front"] = "猫" }, []);
        var result = await client.AddNoteAsync(AnkiConnectEndpoint.Default, note);

        Assert.False(result.IsSuccess);
        Assert.Equal(AnkiErrorCode.Timeout, result.ErrorCode);
    }

    [Fact]
    public async Task GetModelNamesAsync_rejects_invalid_endpoint_url()
    {
        using var http = new HttpClient(new StubHandler(_ => throw new InvalidOperationException("Should not be called")));

        var client = new AnkiConnectHttpClient(http);
        var result = await client.GetModelNamesAsync(new AnkiConnectEndpoint("ftp://localhost:8765"));

        Assert.False(result.IsSuccess);
        Assert.Equal(AnkiErrorCode.InvalidEndpoint, result.ErrorCode);
    }

    [Fact]
    public async Task SendAsync_returns_AddOnMissing_for_non_success_http_status()
    {
        using var http = new HttpClient(new StubHandler(_ =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError))));

        var client = new AnkiConnectHttpClient(http);
        var result = await client.GetVersionAsync(AnkiConnectEndpoint.Default);

        Assert.False(result.IsSuccess);
        Assert.Equal(AnkiErrorCode.AddOnMissing, result.ErrorCode);
        Assert.Contains("500", result.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task HttpClientHandle_disables_automatic_redirects()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var acceptTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var acceptTask = Task.Run(async () =>
        {
            using var socket = await listener.AcceptTcpClientAsync(acceptTimeout.Token);
            using var stream = socket.GetStream();
            var buffer = new byte[1024];
            _ = await stream.ReadAsync(buffer, acceptTimeout.Token);
            var response = Encoding.ASCII.GetBytes(
                $"HTTP/1.1 307 Temporary Redirect\r\nLocation: http://127.0.0.1:{port}/redirected\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
            await stream.WriteAsync(response, acceptTimeout.Token);
        });

        using var handle = new AnkiConnectHttpClientHandle();
        var client = new AnkiConnectHttpClient(handle.Client);
        var result = await client.GetVersionAsync(new AnkiConnectEndpoint($"http://127.0.0.1:{port}"), acceptTimeout.Token);
        await acceptTask;

        Assert.False(result.IsSuccess);
        Assert.Equal(AnkiErrorCode.AddOnMissing, result.ErrorCode);
        Assert.Contains("307", result.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CanAddNotesWithErrorDetailAsync_parses_details_and_falls_back_on_unsupported_action()
    {
        var actions = new List<string>();
        using var http = new HttpClient(new StubHandler(async request =>
        {
            var body = await request.Content!.ReadAsStringAsync();
            actions.Add(body);
            var json = body.Contains("canAddNotesWithErrorDetail", StringComparison.Ordinal)
                ? """{"result": [{"canAdd": false, "error": "cannot create note because it is empty"}], "error": null}"""
                : """{"result": [false], "error": null}""";
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            };
        }));

        var client = new AnkiConnectHttpClient(http);
        var note = new AnkiNotePayload("Default", "Basic", new Dictionary<string, string> { ["Word"] = "猫" }, []);
        var detailResult = await client.CanAddNotesWithErrorDetailAsync(AnkiConnectEndpoint.Default, [note]);

        Assert.True(detailResult.IsSuccess);
        var entry = Assert.Single(detailResult.Value!);
        Assert.False(entry.CanAdd);
        Assert.Contains("empty", entry.Error, StringComparison.Ordinal);
        Assert.Single(actions);

        var fallbackActions = new List<string>();
        using var fallbackHttp = new HttpClient(new StubHandler(async request =>
        {
            var body = await request.Content!.ReadAsStringAsync();
            fallbackActions.Add(body);
            var json = body.Contains("canAddNotesWithErrorDetail", StringComparison.Ordinal)
                ? """{"result": null, "error": "unsupported action"}"""
                : """{"result": [false], "error": null}""";
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            };
        }));

        var fallbackClient = new AnkiConnectHttpClient(fallbackHttp);
        var fallbackResult = await fallbackClient.CanAddNotesWithErrorDetailAsync(AnkiConnectEndpoint.Default, [note]);

        Assert.True(fallbackResult.IsSuccess);
        var fallbackEntry = Assert.Single(fallbackResult.Value!);
        Assert.False(fallbackEntry.CanAdd);
        Assert.Null(fallbackEntry.Error);
        Assert.Equal(2, fallbackActions.Count);
        Assert.Contains("\"action\":\"canAddNotes\"", fallbackActions[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task StoreMediaFileAsync_and_GetModelFieldNamesAsync_serialize_expected_actions()
    {
        var bodies = new List<string>();
        using var http = new HttpClient(new StubHandler(async request =>
        {
            var body = await request.Content!.ReadAsStringAsync();
            bodies.Add(body);
            var json = body.Contains("storeMediaFile", StringComparison.Ordinal)
                ? """{"result": "saved.png", "error": null}"""
                : """{"result": ["Word", "Reading"], "error": null}""";
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            };
        }));

        var client = new AnkiConnectHttpClient(http);
        var mediaResult = await client.StoreMediaFileAsync(AnkiConnectEndpoint.Default, "saved.png", "AQID");
        var fieldResult = await client.GetModelFieldNamesAsync(AnkiConnectEndpoint.Default, "Basic");

        Assert.True(mediaResult.IsSuccess);
        Assert.Equal("saved.png", mediaResult.Value);
        Assert.True(fieldResult.IsSuccess);
        Assert.Equal(["Word", "Reading"], fieldResult.Value!);
        Assert.Contains("\"action\":\"storeMediaFile\"", bodies[0], StringComparison.Ordinal);
        Assert.Contains("\"data\":\"AQID\"", bodies[0], StringComparison.Ordinal);
        Assert.Contains("\"action\":\"modelFieldNames\"", bodies[1], StringComparison.Ordinal);
        Assert.Contains("\"modelName\":\"Basic\"", bodies[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task GetMediaFilesNamesAsync_serializes_action_and_parses_matching_names()
    {
        string? capturedBody = null;
        using var http = new HttpClient(new StubHandler(async request =>
        {
            capturedBody = await request.Content!.ReadAsStringAsync();
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"result": ["kotobasenpai_img_0123456789abcdef.jpg"], "error": null}""", Encoding.UTF8, "application/json"),
            };
        }));

        var client = new AnkiConnectHttpClient(http);
        var result = await client.GetMediaFilesNamesAsync(AnkiConnectEndpoint.Default, "kotobasenpai_img_0123456789abcdef.jpg");

        Assert.True(result.IsSuccess);
        Assert.Equal(["kotobasenpai_img_0123456789abcdef.jpg"], result.Value!);
        Assert.Contains("\"action\":\"getMediaFilesNames\"", capturedBody, StringComparison.Ordinal);
        Assert.Contains("\"pattern\":\"kotobasenpai_img_0123456789abcdef.jpg\"", capturedBody, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Caller_cancellation_is_rethrown_and_not_mapped_to_timeout()
    {
        using var cts = new CancellationTokenSource();
        using var http = new HttpClient(new StubHandler((_, ct) =>
        {
            cts.Cancel();
            return Task.FromCanceled<HttpResponseMessage>(ct);
        }));

        var client = new AnkiConnectHttpClient(http);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => client.GetVersionAsync(AnkiConnectEndpoint.Default, cts.Token));
    }

    [Fact]
    public async Task CanAddNotesWithErrorDetailAsync_returns_fallback_error_when_legacy_call_fails()
    {
        using var http = new HttpClient(new StubHandler(async request =>
        {
            var body = await request.Content!.ReadAsStringAsync();
            var json = body.Contains("canAddNotesWithErrorDetail", StringComparison.Ordinal)
                ? """{"result": null, "error": "unsupported action"}"""
                : """{"result": null, "error": "valid api key must be provided"}""";
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            };
        }));

        var client = new AnkiConnectHttpClient(http);
        var note = new AnkiNotePayload("Default", "Basic", new Dictionary<string, string> { ["Word"] = "猫" }, []);
        var result = await client.CanAddNotesWithErrorDetailAsync(AnkiConnectEndpoint.Default, [note]);

        Assert.False(result.IsSuccess);
        Assert.Equal(AnkiErrorCode.InvalidApiKey, result.ErrorCode);
    }

    [Fact]
    public async Task AddNoteAsync_classifies_error_response()
    {
        using var http = new HttpClient(new StubHandler(_ =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """{"result": null, "error": "cannot create note because it is a duplicate"}""",
                    Encoding.UTF8,
                    "application/json"),
            })));

        var client = new AnkiConnectHttpClient(http);
        var note = new AnkiNotePayload("Default", "Basic", new Dictionary<string, string> { ["Word"] = "猫" }, []);
        var result = await client.AddNoteAsync(AnkiConnectEndpoint.Default, note);

        Assert.False(result.IsSuccess);
        Assert.Equal(AnkiErrorCode.DuplicateNote, result.ErrorCode);
    }

    [Fact]
    public async Task CreateModelAsync_serializes_request_with_and_without_key_and_parses_success()
    {
        var bodies = new List<string>();
        using var http = new HttpClient(new StubHandler(async request =>
        {
            bodies.Add(await request.Content!.ReadAsStringAsync());
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"result": {"id": 999, "name": "KotobaSenpai"}, "error": null}""", Encoding.UTF8, "application/json"),
            };
        }));

        var client = new AnkiConnectHttpClient(http);
        var model = KotobaSenpaiAnkiTemplate.CreatePayload();

        var noKeyResult = await client.CreateModelAsync(AnkiConnectEndpoint.Default, model);
        var withKeyResult = await client.CreateModelAsync(new AnkiConnectEndpoint("http://127.0.0.1:8765", "api-secret"), model);

        Assert.True(noKeyResult.IsSuccess);
        Assert.True(noKeyResult.Value);
        Assert.True(withKeyResult.IsSuccess);
        Assert.True(withKeyResult.Value);
        Assert.Contains("\"action\":\"createModel\"", bodies[0], StringComparison.Ordinal);
        Assert.Contains("\"modelName\":\"KotobaSenpai\"", bodies[0], StringComparison.Ordinal);
        Assert.DoesNotContain("\"key\"", bodies[0], StringComparison.Ordinal);
        Assert.Contains("\"key\":\"api-secret\"", bodies[1], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Model name already exists", AnkiErrorCode.ModelAlreadyExists)]
    [InlineData("Note type already exists", AnkiErrorCode.ModelAlreadyExists)]
    [InlineData("valid api key must be provided", AnkiErrorCode.InvalidApiKey)]
    [InlineData("unsupported action", AnkiErrorCode.AddOnMissing)]
    public async Task CreateModelAsync_classifies_typed_error_responses(string errorMessage, AnkiErrorCode expected)
    {
        using var http = new HttpClient(new StubHandler(_ =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    $$"""{"result": null, "error": "{{errorMessage}}"}""",
                    Encoding.UTF8,
                    "application/json"),
            })));

        var client = new AnkiConnectHttpClient(http);
        var result = await client.CreateModelAsync(AnkiConnectEndpoint.Default, KotobaSenpaiAnkiTemplate.CreatePayload());

        Assert.False(result.IsSuccess);
        Assert.Equal(expected, result.ErrorCode);
    }

    [Fact]
    public async Task CreateModelAsync_handles_invalid_endpoint_timeout_and_caller_cancellation()
    {
        using var invalidHttp = new HttpClient(new StubHandler(_ => throw new InvalidOperationException("Should not run")));
        var invalidClient = new AnkiConnectHttpClient(invalidHttp);
        var invalidResult = await invalidClient.CreateModelAsync(
            new AnkiConnectEndpoint("ftp://127.0.0.1:8765"),
            KotobaSenpaiAnkiTemplate.CreatePayload());
        Assert.False(invalidResult.IsSuccess);
        Assert.Equal(AnkiErrorCode.InvalidEndpoint, invalidResult.ErrorCode);

        using var timeoutHttp = new HttpClient(new StubHandler(_ => throw new TaskCanceledException("Timed out")));
        var timeoutClient = new AnkiConnectHttpClient(timeoutHttp);
        var timeoutResult = await timeoutClient.CreateModelAsync(
            AnkiConnectEndpoint.Default,
            KotobaSenpaiAnkiTemplate.CreatePayload());
        Assert.False(timeoutResult.IsSuccess);
        Assert.Equal(AnkiErrorCode.Timeout, timeoutResult.ErrorCode);

        using var cts = new CancellationTokenSource();
        using var cancelHttp = new HttpClient(new StubHandler((_, ct) =>
        {
            cts.Cancel();
            return Task.FromCanceled<HttpResponseMessage>(ct);
        }));
        var cancelClient = new AnkiConnectHttpClient(cancelHttp);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => cancelClient.CreateModelAsync(AnkiConnectEndpoint.Default, KotobaSenpaiAnkiTemplate.CreatePayload(), cts.Token));
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _handler;

        public StubHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> handler)
            => _handler = (request, _) => handler(request);

        public StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler)
            => _handler = handler;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => _handler(request, cancellationToken);
    }
}
