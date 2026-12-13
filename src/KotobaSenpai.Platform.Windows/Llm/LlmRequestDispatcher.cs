using KotobaSenpai.Core.Llm;
using KotobaSenpai.Core.Logging;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Text;

namespace KotobaSenpai.Platform.Windows.Llm;

/// <summary>
/// Shared dispatch policy for one structured provider request: walks the protocol's candidate addresses, applies the
/// protocol's authentication, retries an optional latency field rejected with HTTP 400 on the <b>same</b> address with a
/// protocol-safe downgrade, and only falls back to the next address for routing errors (HTTP 404/405). The phrase
/// analyzer and the particle-glossary generator both use it, so the policy cannot drift between them.
/// </summary>
internal sealed class LlmRequestDispatcher(ILogger? logger = null)
{
    internal enum Status
    {
        Accepted,
        Refused,
        Timeout,
        Cancelled,
        TransportError,
    }

    /// <summary>One dispatch outcome; <see cref="Envelope"/> is set only for <see cref="Status.Accepted"/>.</summary>
    internal sealed record Outcome(
        Status Status,
        string? Envelope,
        Uri? Endpoint,
        LlmProtocolTuning Tuning,
        int? StatusCode,
        int EndpointsTried,
        string? RequestBody = null,
        string? TransportMessage = null,
        long ElapsedMilliseconds = 0);

    /// <summary>Reports an attempt the provider rejected, for diagnostics and address-cache bookkeeping.</summary>
    internal delegate void RejectedAttemptHandler(
        Uri candidate,
        string requestBody,
        string responseBody,
        HttpStatusCode statusCode,
        long elapsedMilliseconds);

    public async Task<Outcome> SendAsync(
        ILlmProtocol protocol,
        HttpClient http,
        LlmConfiguration configuration,
        LlmRequestOptions template,
        IReadOnlyList<Uri> candidates,
        LlmProtocolTuning initialTuning,
        bool singleEndpoint,
        RejectedAttemptHandler? onRejected,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(protocol);
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(candidates);

        string? envelope = null;
        string? acceptedBody = null;
        Uri? acceptedEndpoint = null;
        var acceptedTuning = initialTuning;
        var acceptedStatusCode = 0;
        int acceptedEndpointsTried = 0;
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
                    protocol.ApplyAuthentication(httpRequest, configuration.ApiKey);
                }
                catch (Exception ex) when (ex is ArgumentException or FormatException)
                {
                    return new Outcome(Status.TransportError, null, candidate, tuning, null, index + 1);
                }
                httpRequest.Content = new StringContent(body, Encoding.UTF8, "application/json");

                var timer = Stopwatch.StartNew();
                try
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    using var response = await http.SendAsync(httpRequest, cancellationToken).ConfigureAwait(false);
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
                        responseBody.Replace(configuration.ApiKey, "[REDACTED]", StringComparison.Ordinal),
                        response.StatusCode, elapsed);

                    if (!singleEndpoint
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

                    return new Outcome(Status.Refused, null, candidate, tuning, (int)response.StatusCode, index + 1,
                        TransportMessage: null, ElapsedMilliseconds: elapsed);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    return new Outcome(Status.Timeout, null, candidate, tuning, null, index + 1);
                }
                catch (OperationCanceledException)
                {
                    return new Outcome(Status.Cancelled, null, candidate, tuning, null, index + 1);
                }
                catch (HttpRequestException ex)
                {
                    return new Outcome(Status.TransportError, null, candidate, tuning, null, index + 1,
                        TransportMessage: ex.Message);
                }
            }
        }

        if (envelope is null)
            return new Outcome(Status.Refused, null, null, acceptedTuning, null, candidates.Count);

        return new Outcome(Status.Accepted, envelope, acceptedEndpoint, acceptedTuning, acceptedStatusCode,
            acceptedEndpointsTried, RequestBody: acceptedBody, ElapsedMilliseconds: elapsed);
    }
}
