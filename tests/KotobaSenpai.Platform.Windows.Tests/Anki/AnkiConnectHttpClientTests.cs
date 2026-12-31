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

    private sealed class StubHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => handler(request);
    }
}
