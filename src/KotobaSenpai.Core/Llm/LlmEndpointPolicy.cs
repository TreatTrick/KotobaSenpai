namespace KotobaSenpai.Core.Llm;

/// <summary>Restricts provider endpoints to HTTPS, allowing plaintext HTTP only for local loopback addresses.</summary>
public static class LlmEndpointPolicy
{
    public const string InsecureHttpMessage =
        "Plaintext HTTP endpoints are only allowed for local loopback addresses (localhost, 127.0.0.1, ::1); use HTTPS for remote endpoints.";

    public static bool TryValidateEndpoint(string? endpoint, out Uri? uri, out string? rejectionReason)
    {
        uri = null;
        rejectionReason = null;
        if (string.IsNullOrWhiteSpace(endpoint)
            || !Uri.TryCreate(endpoint.Trim(), UriKind.Absolute, out var parsed))
        {
            rejectionReason = "The endpoint must be an absolute HTTP or HTTPS URL.";
            return false;
        }

        if (parsed.Scheme == Uri.UriSchemeHttps)
        {
            uri = parsed;
            return true;
        }

        if (parsed.Scheme == Uri.UriSchemeHttp && parsed.IsLoopback)
        {
            uri = parsed;
            return true;
        }

        rejectionReason = parsed.Scheme == Uri.UriSchemeHttp
            ? InsecureHttpMessage
            : "The endpoint must be an absolute HTTP or HTTPS URL.";
        return false;
    }
}
