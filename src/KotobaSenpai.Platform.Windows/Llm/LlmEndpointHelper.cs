using System.Text.RegularExpressions;
using KotobaSenpai.Core.Llm;

namespace KotobaSenpai.Platform.Windows.Llm;

internal static class LlmEndpointHelper
{
    private static readonly Regex VersionedPathPattern = new(
        @"/v\d+(?:beta|alpha)?$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex VersionedModelBasePattern = new(
        @"/v\d+(?:beta|alpha)?(?:/openai)?$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex GeminiActionSuffixPattern = new(
        @"/models/[^/]+:(?:stream)?generateContent$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static string NormalizeGeminiModelId(string model)
    {
        var trimmed = model.Trim();
        return trimmed.StartsWith("models/", StringComparison.OrdinalIgnoreCase)
            ? trimmed[7..]
            : trimmed;
    }

    public static Uri ForProtocol(Uri endpoint, string path)
    {
        var current = endpoint.AbsolutePath.TrimEnd('/');
        var geminiAction = GeminiActionSuffixPattern.Match(current);
        if (geminiAction.Success)
            return new UriBuilder(endpoint) { Path = Join(current[..geminiAction.Index], path) }.Uri;

        foreach (var suffix in new[] { "/chat/completions", "/responses", "/messages", "/interactions" })
        {
            if (current.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                return new UriBuilder(endpoint) { Path = Join(current[..^suffix.Length], path) }.Uri;
        }
        return endpoint;
    }

    public static Uri ForGeminiProtocol(Uri endpoint, string model)
    {
        var current = endpoint.AbsolutePath.TrimEnd('/');
        var action = $"/models/{Uri.EscapeDataString(NormalizeGeminiModelId(model))}:generateContent";
        foreach (var suffix in new[] { "/chat/completions", "/responses", "/messages", "/interactions" })
        {
            if (!current.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                continue;
            var prefix = current[..^suffix.Length].TrimEnd('/');
            var targetPath = VersionedPathPattern.IsMatch(prefix)
                ? $"{prefix}{action}"
                : $"{prefix}/v1beta{action}";
            return new UriBuilder(endpoint) { Path = targetPath }.Uri;
        }
        return endpoint;
    }

    public static Uri ForGeminiInteractionsProtocol(Uri endpoint)
    {
        var current = endpoint.AbsolutePath.TrimEnd('/');
        string? prefix = null;
        var geminiAction = GeminiActionSuffixPattern.Match(current);
        if (geminiAction.Success)
        {
            prefix = current[..geminiAction.Index].TrimEnd('/');
        }
        else
        {
            foreach (var suffix in new[] { "/chat/completions", "/responses", "/messages" })
            {
                if (!current.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                    continue;
                prefix = current[..^suffix.Length].TrimEnd('/');
                break;
            }
        }

        if (prefix is null)
            return endpoint;

        var targetPath = VersionedPathPattern.IsMatch(prefix)
            ? $"{prefix}/interactions"
            : $"{prefix}/v1beta/interactions";
        return new UriBuilder(endpoint) { Path = targetPath }.Uri;
    }

    public static IReadOnlyList<Uri> GeminiInteractionsCandidates(Uri endpoint)
    {
        var basePath = endpoint.AbsolutePath.TrimEnd('/');
        if (basePath.EndsWith("/interactions", StringComparison.OrdinalIgnoreCase))
            basePath = basePath[..^13];

        var candidates = new List<Uri> { endpoint };
        if (VersionedPathPattern.IsMatch(basePath))
        {
            candidates.Add(new UriBuilder(endpoint) { Path = $"{basePath}/interactions" }.Uri);
        }
        else
        {
            candidates.Add(new UriBuilder(endpoint) { Path = $"{basePath}/v1beta/interactions" }.Uri);
            candidates.Add(new UriBuilder(endpoint) { Path = $"{basePath}/v1/interactions" }.Uri);
            candidates.Add(new UriBuilder(endpoint) { Path = $"{basePath}/interactions" }.Uri);
        }

        return candidates.Distinct().ToArray();
    }

    public static IReadOnlyList<Uri> GeminiAnalysisCandidates(Uri endpoint, string model)
    {
        var action = $"/models/{Uri.EscapeDataString(NormalizeGeminiModelId(model))}:generateContent";
        var basePath = endpoint.AbsolutePath.TrimEnd('/');
        var actionMatch = GeminiActionSuffixPattern.Match(basePath);
        if (actionMatch.Success)
            basePath = basePath[..actionMatch.Index];
        else if (basePath.EndsWith("/models", StringComparison.OrdinalIgnoreCase))
            basePath = basePath[..^7];

        var candidates = new List<Uri> { endpoint };
        if (VersionedPathPattern.IsMatch(basePath))
        {
            candidates.Add(new UriBuilder(endpoint) { Path = $"{basePath}{action}" }.Uri);
        }
        else
        {
            candidates.Add(new UriBuilder(endpoint) { Path = $"{basePath}/v1beta{action}" }.Uri);
            candidates.Add(new UriBuilder(endpoint) { Path = $"{basePath}/v1{action}" }.Uri);
            candidates.Add(new UriBuilder(endpoint) { Path = $"{basePath}{action}" }.Uri);
        }

        return candidates.Distinct().ToArray();
    }

    public static IReadOnlyList<Uri> AnalysisCandidates(Uri endpoint, string path)
    {
        var basePath = endpoint.AbsolutePath.TrimEnd('/');
        if (basePath.EndsWith(path, StringComparison.OrdinalIgnoreCase))
            basePath = basePath[..^path.Length];

        var versionedPath = path.StartsWith("/v1/", StringComparison.OrdinalIgnoreCase) ? path : "/v1" + path;
        var candidates = new List<Uri>
        {
            endpoint,
            new UriBuilder(endpoint) { Path = Join(basePath, versionedPath) }.Uri,
            new UriBuilder(endpoint) { Path = Join(basePath, path) }.Uri,
        };

        if (path == "/v1/messages")
        {
            var prefix = basePath.EndsWith("/v1", StringComparison.OrdinalIgnoreCase) ? basePath[..^3] : basePath;
            if (!prefix.EndsWith("/anthropic", StringComparison.OrdinalIgnoreCase))
                prefix += "/anthropic";
            candidates.Add(new UriBuilder(endpoint) { Path = Join(prefix, path) }.Uri);
        }

        return candidates.Distinct().ToArray();
    }

    public static string Join(string endpoint, string path)
    {
        var baseUrl = endpoint.Trim().TrimEnd('/');
        var relative = path.TrimStart('/');
        if (baseUrl.EndsWith("/v1", StringComparison.OrdinalIgnoreCase)
            && relative.StartsWith("v1/", StringComparison.OrdinalIgnoreCase))
            relative = relative[3..];
        return $"{baseUrl}/{relative}";
    }

    public static IReadOnlyList<Uri> ModelCandidates(string endpoint, string? protocolId = null)
    {
        if (!Uri.TryCreate(endpoint.Trim(), UriKind.Absolute, out var baseUri)
            || (baseUri.Scheme != Uri.UriSchemeHttp && baseUri.Scheme != Uri.UriSchemeHttps))
            return [];

        var path = baseUri.AbsolutePath.TrimEnd('/');
        var geminiAction = GeminiActionSuffixPattern.Match(path);
        if (geminiAction.Success)
        {
            path = path[..geminiAction.Index];
        }
        else
        {
            foreach (var analysisSuffix in new[] { "/chat/completions", "/responses", "/messages", "/interactions", "/models" })
                if (path.EndsWith(analysisSuffix, StringComparison.OrdinalIgnoreCase))
                {
                    path = path[..^analysisSuffix.Length];
                    break;
                }
        }

        var candidates = new List<string>();
        if (protocolId is LlmProtocolIds.Gemini or LlmProtocolIds.GeminiInteractions)
        {
            if (VersionedModelBasePattern.IsMatch(path))
                candidates.Add(path + "/models");
            else
            {
                candidates.Add(path + "/v1beta/models");
                candidates.Add(path + "/v1/models");
                candidates.Add(path + "/models");
            }
        }
        else
        {
            if (VersionedModelBasePattern.IsMatch(path))
                candidates.Add(path + "/models");
            else
                candidates.Add(path + "/v1/models");

            var suffixes = new[] { "/api/anthropic", "/anthropic", "/claudecode", "/api/coding" };
            foreach (var suffix in suffixes)
            {
                if (!path.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                    continue;
                var parentPath = path[..^suffix.Length].TrimEnd('/');
                candidates.Add(VersionedModelBasePattern.IsMatch(parentPath)
                    ? parentPath + "/models"
                    : parentPath + "/v1/models");
                candidates.Add(parentPath + "/models");
                break;
            }

            candidates.Add(path + "/models");
        }

        return candidates.Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(value => new UriBuilder(baseUri) { Path = value }.Uri)
            .ToArray();
    }
}
