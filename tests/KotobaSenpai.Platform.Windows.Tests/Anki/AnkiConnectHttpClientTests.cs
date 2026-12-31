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
        var acceptTask = Task.Run(async () =>
        {
            using var socket = await listener.AcceptTcpClientAsync();
            using var stream = socket.GetStream();
            var buffer = new byte[1024];
            _ = await stream.ReadAsync(buffer);
            var response = Encoding.ASCII.GetBytes(
                $"HTTP/1.1 307 Temporary Redirect\r\nLocation: http://127.0.0.1:{port}/redirected\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
            await stream.WriteAsync(response);
        });

        using var handle = new AnkiConnectHttpClientHandle();
        var client = new AnkiConnectHttpClient(handle.Client);
        var result = await client.GetVersionAsync(new AnkiConnectEndpoint($"http://127.0.0.1:{port}"));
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

    private sealed class StubHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => handler(request);
    }
}
