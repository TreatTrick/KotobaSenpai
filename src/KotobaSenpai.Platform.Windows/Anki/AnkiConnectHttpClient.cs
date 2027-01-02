using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using KotobaSenpai.Core.Anki;

namespace KotobaSenpai.Platform.Windows.Anki;

/// <summary>HTTP adapter for the AnkiConnect v6 JSON-RPC API.</summary>
public sealed class AnkiConnectHttpClient : IAnkiConnectClient
{
    private readonly HttpClient _httpClient;

    public AnkiConnectHttpClient(HttpClient httpClient)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
    }

    public async Task<AnkiConnectResult<int>> GetVersionAsync(
        AnkiConnectEndpoint endpoint,
        CancellationToken cancellationToken = default)
    {
        var requestJson = AnkiConnectJsonProtocol.BuildRequestJson("version", endpoint.ApiKey);
        var response = await SendAsync(endpoint, requestJson, cancellationToken).ConfigureAwait(false);
        return response.IsSuccess
            ? AnkiConnectJsonProtocol.ParseVersionResponse(response.Value!)
            : AnkiConnectResult<int>.Failure(response.ErrorCode, response.ErrorMessage!);
    }

    public async Task<AnkiConnectResult<IReadOnlyList<string>>> GetDeckNamesAsync(
        AnkiConnectEndpoint endpoint,
        CancellationToken cancellationToken = default)
    {
        var requestJson = AnkiConnectJsonProtocol.BuildRequestJson("deckNames", endpoint.ApiKey);
        var response = await SendAsync(endpoint, requestJson, cancellationToken).ConfigureAwait(false);
        return response.IsSuccess
            ? AnkiConnectJsonProtocol.ParseStringArrayResponse(response.Value!)
            : AnkiConnectResult<IReadOnlyList<string>>.Failure(response.ErrorCode, response.ErrorMessage!);
    }

    public async Task<AnkiConnectResult<IReadOnlyList<string>>> GetModelNamesAsync(
        AnkiConnectEndpoint endpoint,
        CancellationToken cancellationToken = default)
    {
        var requestJson = AnkiConnectJsonProtocol.BuildRequestJson("modelNames", endpoint.ApiKey);
        var response = await SendAsync(endpoint, requestJson, cancellationToken).ConfigureAwait(false);
        return response.IsSuccess
            ? AnkiConnectJsonProtocol.ParseStringArrayResponse(response.Value!)
            : AnkiConnectResult<IReadOnlyList<string>>.Failure(response.ErrorCode, response.ErrorMessage!);
    }

    public async Task<AnkiConnectResult<IReadOnlyList<string>>> GetModelFieldNamesAsync(
        AnkiConnectEndpoint endpoint,
        string modelName,
        CancellationToken cancellationToken = default)
    {
        var requestJson = AnkiConnectJsonProtocol.BuildModelFieldNamesRequest(modelName, endpoint.ApiKey);
        var response = await SendAsync(endpoint, requestJson, cancellationToken).ConfigureAwait(false);
        return response.IsSuccess
            ? AnkiConnectJsonProtocol.ParseStringArrayResponse(response.Value!)
            : AnkiConnectResult<IReadOnlyList<string>>.Failure(response.ErrorCode, response.ErrorMessage!);
    }

    public async Task<AnkiConnectResult<IReadOnlyList<string>>> GetMediaFilesNamesAsync(
        AnkiConnectEndpoint endpoint,
        string pattern,
        CancellationToken cancellationToken = default)
    {
        var requestJson = AnkiConnectJsonProtocol.BuildGetMediaFilesNamesRequest(pattern, endpoint.ApiKey);
        var response = await SendAsync(endpoint, requestJson, cancellationToken).ConfigureAwait(false);
        return response.IsSuccess
            ? AnkiConnectJsonProtocol.ParseStringArrayResponse(response.Value!)
            : AnkiConnectResult<IReadOnlyList<string>>.Failure(response.ErrorCode, response.ErrorMessage!);
    }

    public async Task<AnkiConnectResult<string>> StoreMediaFileAsync(
        AnkiConnectEndpoint endpoint,
        string filename,
        string base64Data,
        CancellationToken cancellationToken = default)
    {
        var requestJson = AnkiConnectJsonProtocol.BuildStoreMediaFileRequest(filename, base64Data, endpoint.ApiKey);
        var response = await SendAsync(endpoint, requestJson, cancellationToken).ConfigureAwait(false);
        return response.IsSuccess
            ? AnkiConnectJsonProtocol.ParseStringResponse(response.Value!)
            : AnkiConnectResult<string>.Failure(response.ErrorCode, response.ErrorMessage!);
    }

    public async Task<AnkiConnectResult<IReadOnlyList<bool>>> CanAddNotesAsync(
        AnkiConnectEndpoint endpoint,
        IReadOnlyList<AnkiNotePayload> notes,
        CancellationToken cancellationToken = default)
    {
        var requestJson = AnkiConnectJsonProtocol.BuildCanAddNotesRequest(notes, endpoint.ApiKey);
        var response = await SendAsync(endpoint, requestJson, cancellationToken).ConfigureAwait(false);
        return response.IsSuccess
            ? AnkiConnectJsonProtocol.ParseBoolArrayResponse(response.Value!)
            : AnkiConnectResult<IReadOnlyList<bool>>.Failure(response.ErrorCode, response.ErrorMessage!);
    }

    public async Task<AnkiConnectResult<IReadOnlyList<CanAddNoteDetail>>> CanAddNotesWithErrorDetailAsync(
        AnkiConnectEndpoint endpoint,
        IReadOnlyList<AnkiNotePayload> notes,
        CancellationToken cancellationToken = default)
    {
        var requestJson = AnkiConnectJsonProtocol.BuildCanAddNotesWithErrorDetailRequest(notes, endpoint.ApiKey);
        var response = await SendAsync(endpoint, requestJson, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccess)
            return AnkiConnectResult<IReadOnlyList<CanAddNoteDetail>>.Failure(response.ErrorCode, response.ErrorMessage!);

        var parsed = AnkiConnectJsonProtocol.ParseCanAddNotesDetailResponse(response.Value!);
        if (!parsed.IsSuccess
            && parsed.ErrorCode == AnkiErrorCode.AddOnMissing
            && parsed.ErrorMessage?.Contains("unsupported action", StringComparison.OrdinalIgnoreCase) == true)
        {
            // Fall back to legacy canAddNotes on older AnkiConnect versions.
            var legacy = await CanAddNotesAsync(endpoint, notes, cancellationToken).ConfigureAwait(false);
            if (!legacy.IsSuccess)
                return AnkiConnectResult<IReadOnlyList<CanAddNoteDetail>>.Failure(legacy.ErrorCode, legacy.ErrorMessage!);

            var mapped = legacy.Value!.Select(canAdd => new CanAddNoteDetail(canAdd, null)).ToArray();
            return AnkiConnectResult<IReadOnlyList<CanAddNoteDetail>>.Success(mapped);
        }

        return parsed;
    }

    public async Task<AnkiConnectResult<long>> AddNoteAsync(
        AnkiConnectEndpoint endpoint,
        AnkiNotePayload note,
        CancellationToken cancellationToken = default)
    {
        var requestJson = AnkiConnectJsonProtocol.BuildAddNoteRequest(note, endpoint.ApiKey);
        var response = await SendAsync(endpoint, requestJson, cancellationToken).ConfigureAwait(false);
        return response.IsSuccess
            ? AnkiConnectJsonProtocol.ParseNoteIdResponse(response.Value!)
            : AnkiConnectResult<long>.Failure(response.ErrorCode, response.ErrorMessage!);
    }

    public async Task<AnkiConnectResult<bool>> CreateModelAsync(
        AnkiConnectEndpoint endpoint,
        AnkiModelCreationPayload model,
        CancellationToken cancellationToken = default)
    {
        var requestJson = AnkiConnectJsonProtocol.BuildCreateModelRequest(model, endpoint.ApiKey);
        var response = await SendAsync(endpoint, requestJson, cancellationToken).ConfigureAwait(false);
        return response.IsSuccess
            ? AnkiConnectJsonProtocol.ParseCreateModelResponse(response.Value!)
            : AnkiConnectResult<bool>.Failure(response.ErrorCode, response.ErrorMessage!);
    }

    private async Task<AnkiConnectResult<string>> SendAsync(
        AnkiConnectEndpoint endpoint,
        string requestJson,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        if (!AnkiConnectConfiguration.TryValidateEndpointUrl(endpoint.Url, out var normalizedUrl))
        {
            return AnkiConnectResult<string>.Failure(
                AnkiErrorCode.InvalidEndpoint,
                "Invalid AnkiConnect endpoint URL. Use http://127.0.0.1:8765 or a valid HTTP/HTTPS URL.");
        }

        try
        {
            using var content = new StringContent(requestJson, Encoding.UTF8, "application/json");
            using var response = await _httpClient.PostAsync(normalizedUrl, content, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return AnkiConnectResult<string>.Failure(
                    AnkiErrorCode.AddOnMissing,
                    $"Unexpected HTTP {(int)response.StatusCode} from AnkiConnect endpoint.");
            }

            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return AnkiConnectResult<string>.Success(body);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (TaskCanceledException)
        {
            return AnkiConnectResult<string>.Failure(
                AnkiErrorCode.Timeout,
                "Timed out waiting for AnkiConnect. Confirm Anki Desktop is running and responsive.");
        }
        catch (HttpRequestException ex) when (ex.InnerException is SocketException)
        {
            return AnkiConnectResult<string>.Failure(
                AnkiErrorCode.ConnectionRefused,
                "Could not connect to AnkiConnect. Start Anki Desktop and ensure AnkiConnect (2055492159) is installed.");
        }
        catch (HttpRequestException ex)
        {
            return AnkiConnectResult<string>.Failure(
                AnkiErrorCode.ConnectionRefused,
                $"Could not connect to AnkiConnect: {ex.Message}");
        }
    }
}
