using KotobaSenpai.Core.Llm;
using KotobaSenpai.Core.Logging;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Text;

namespace KotobaSenpai.Platform.Windows.Llm;

/// <summary>
/// Shared stateful transport gateway for structured provider requests: validates configuration, resolves the protocol,
/// shares learned preferred endpoints and HTTP-400 compatibility downgrades across callers, applies authentication, and
/// falls back across candidate addresses only on routing errors (HTTP 404/405).
/// </summary>
public sealed class LlmRequestDispatcher(
    HttpClient http,
    LlmProtocolRegistry protocolRegistry,
    ILogger? logger = null)
{
    private readonly HttpClient _http = http ?? throw new ArgumentNullException(nameof(http));
    private readonly LlmProtocolRegistry _protocolRegistry = protocolRegistry ?? throw new ArgumentNullException(nameof(protocolRegistry));
    private readonly ConcurrentDictionary<(string ProtocolId, string ConfiguredEndpoint, string Model), Uri> _preferredEndpoints = new();
    private readonly ConcurrentDictionary<(string ProtocolId, string ConfiguredEndpoint, string Model), LlmProtocolTuning> _acceptedTuning = new();

    internal enum Status
    {
        Accepted,
        InvalidConfiguration,
        Refused,
        Timeout,
        Cancelled,
        TransportError,
    }

    /// <summary>One dispatch outcome; <see cref="Envelope"/> and <see cref="Protocol"/> are set for <see cref="Status.Accepted"/>.</summary>
    internal sealed record Outcome(
        Status Status,
        ILlmProtocol? Protocol,
        string? Envelope,
        Uri? Endpoint,
        LlmProtocolTuning Tuning,
        int? StatusCode,
        int EndpointsTried,
        string? RequestBody = null,
        string? TransportMessage = null,
        long ElapsedMilliseconds = 0);

    /// <summary>Reports an attempt the provider rejected, for diagnostics.</summary>
    internal delegate void RejectedAttemptHandler(
        Uri candidate,
        string requestBody,
        string responseBody,
        HttpStatusCode statusCode,
        long elapsedMilliseconds);

    internal async Task<Outcome> SendAsync(
        LlmConfiguration configuration,
        ILlmProtocol? fixedProtocol,
        Func<LlmPromptProfile, LlmRequestOptions?> buildRequest,
        bool bypassRouteCache,
        RejectedAttemptHandler? onRejected,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(buildRequest);

        var (protocolId, endpoint, apiKey, model) = configuration;
        if (string.IsNullOrWhiteSpace(apiKey) || string.IsNullOrWhiteSpace(endpoint) || string.IsNullOrWhiteSpace(model))
            return new Outcome(Status.InvalidConfiguration, null, null, null, LlmProtocolTuning.Default, null, 0);
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var endpointUri)
            || (endpointUri.Scheme != Uri.UriSchemeHttp && endpointUri.Scheme != Uri.UriSchemeHttps))
            return new Outcome(Status.InvalidConfiguration, null, null, null, LlmProtocolTuning.Default, null, 0);

        var protocol = fixedProtocol ?? _protocolRegistry.Resolve(protocolId);
        var template = buildRequest(protocol.PromptProfile);
        if (template is null)
            return new Outcome(Status.InvalidConfiguration, protocol, null, null, LlmProtocolTuning.Default, null, 0);

        var route = CreateRouteKey(configuration);
        var candidates = bypassRouteCache ? [endpointUri] : protocol.GetAnalysisCandidates(endpointUri, model);
        if (!bypassRouteCache && _preferredEndpoints.TryGetValue(route, out var preferred)
            && candidates.Contains(preferred) && candidates[0] != preferred)
            candidates = [preferred, .. candidates.Where(candidate => candidate != preferred)];

        // Start from the request shape this route already accepted, so a previously rejected optional field is never
        // sent again on the happy path. Single-endpoint probes always start from the protocol default so a learned
        // downgrade cannot make a probe pass while the real analysis path would have failed.
        var initialTuning = !bypassRouteCache && _acceptedTuning.TryGetValue(route, out var cachedTuning)
            ? cachedTuning
            : LlmProtocolTuning.Default;

        string? envelope = null;
        string? acceptedBody = null;
        Uri? acceptedEndpoint = null;
        var acceptedTuning = initialTuning;
        var acceptedStatusCode = 0;
        var acceptedEndpointsTried = 0;
        var elapsed = 0L;

        for (var index = 0; index < candidates.Count && envelope is null; index++)
        {
            var candidate = candidates[index];
            // A downgrade learned from one address must not leak into the next: a different gateway may accept the
            // original low-latency shape again.
            var tuning = initialTuning;
            while (true)
            {
                var options = template with { Endpoint = candidate, Tuning = tuning };
                var body = protocol.BuildBody(options);
                using var httpRequest = new HttpRequestMessage(HttpMethod.Post, candidate);
                try
                {
                    protocol.ApplyAuthentication(httpRequest, apiKey);
                }
                catch (Exception ex) when (ex is ArgumentException or FormatException)
                {
                    return new Outcome(Status.TransportError, protocol, null, candidate, tuning, null, index + 1);
                }
                httpRequest.Content = new StringContent(body, Encoding.UTF8, "application/json");

                var timer = Stopwatch.StartNew();
                try
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    using var response = await _http.SendAsync(httpRequest, cancellationToken).ConfigureAwait(false);
                    var responseBody = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                    cancellationToken.ThrowIfCancellationRequested();
                    elapsed = timer.ElapsedMilliseconds;
                    if (response.IsSuccessStatusCode)
                    {
                        envelope = responseBody;
                        acceptedBody = body;
                        acceptedEndpoint = candidate;
                        acceptedTuning = tuning;
                        acceptedStatusCode = (int)response.StatusCode;
                        acceptedEndpointsTried = index + 1;
                        break;
                    }

                    logger?.LogWarning("LLM request returned {0} from {1} in {2} ms.",
                        (int)response.StatusCode, candidate.GetLeftPart(UriPartial.Path), elapsed);
                    onRejected?.Invoke(candidate, body,
                        responseBody.Replace(apiKey, "[REDACTED]", StringComparison.Ordinal),
                        response.StatusCode, elapsed);

                    if (!bypassRouteCache
                        && response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed)
                        _preferredEndpoints.TryRemove(new(route, candidate));

                    if (!bypassRouteCache
                        && response.StatusCode == HttpStatusCode.BadRequest
                        && protocol.DowngradeTuning(options) is { } downgraded
                        && downgraded != tuning)
                    {
                        tuning = downgraded;
                        continue;
                    }

                    if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed
                        && index + 1 < candidates.Count)
                        break;

                    return new Outcome(Status.Refused, protocol, null, candidate, tuning, (int)response.StatusCode, index + 1,
                        TransportMessage: null, ElapsedMilliseconds: elapsed);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    return new Outcome(Status.Timeout, protocol, null, candidate, tuning, null, index + 1);
                }
                catch (OperationCanceledException)
                {
                    return new Outcome(Status.Cancelled, protocol, null, candidate, tuning, null, index + 1);
                }
                catch (HttpRequestException ex)
                {
                    return new Outcome(Status.TransportError, protocol, null, candidate, tuning, null, index + 1,
                        TransportMessage: ex.Message);
                }
            }
        }

        if (envelope is null)
            return new Outcome(Status.Refused, protocol, null, null, acceptedTuning, null, candidates.Count);

        return new Outcome(Status.Accepted, protocol, envelope, acceptedEndpoint, acceptedTuning, acceptedStatusCode,
            acceptedEndpointsTried, RequestBody: acceptedBody, ElapsedMilliseconds: elapsed);
    }

    internal void RememberAcceptedRoute(LlmConfiguration configuration, Uri? acceptedEndpoint, LlmProtocolTuning acceptedTuning)
    {
        var route = CreateRouteKey(configuration);
        if (acceptedEndpoint is not null)
            _preferredEndpoints[route] = acceptedEndpoint;
        _acceptedTuning[route] = acceptedTuning;
    }

    private static (string ProtocolId, string ConfiguredEndpoint, string Model) CreateRouteKey(LlmConfiguration configuration)
        => (LlmProtocolIds.Normalize(configuration.Protocol), configuration.Endpoint, configuration.Model);
}
