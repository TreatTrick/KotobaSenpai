using System.Net;
using System.Net.Http;
using KotobaSenpai.Platform.Windows.Assets;

namespace KotobaSenpai.Platform.Windows.Updates;

/// <summary>Shared pooled HTTP transport for application update checks and installer downloads.</summary>
public sealed class AppUpdateHttpClient : IDisposable
{
    public AppUpdateHttpClient()
    {
        var handler = new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
        };
        Client = new HttpClient(handler, disposeHandler: true);
        // ModelScope LFS CDN rejects requests without a User-Agent header (HTTP 403 UA ACL).
        Client.DefaultRequestHeaders.UserAgent.Add(AssetCatalogDefaults.DefaultUserAgent);
    }

    public HttpClient Client { get; }

    public void Dispose() => Client.Dispose();
}
