using System.Net.Http;

namespace KotobaSenpai.Platform.Windows.Ocr.NdlocrLite;

/// <summary>Owns the shared <see cref="HttpClient"/> used to download pinned NDLOCR-Lite v2 assets.</summary>
public sealed class NdlocrLiteHttpClientHandle : IDisposable
{
    public HttpClient Client { get; } = new()
    {
        Timeout = TimeSpan.FromMinutes(15),
    };

    public void Dispose() => Client.Dispose();
}
