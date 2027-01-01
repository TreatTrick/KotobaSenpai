using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using KotobaSenpai.Core.Assets;
using KotobaSenpai.Core.Errors;
using KotobaSenpai.Platform.Windows.Assets;

namespace KotobaSenpai.Platform.Windows.Tests.Assets;

public sealed class DualSourceAssetDownloaderTests : IDisposable
{
    private readonly string _tempDir;
    private readonly AssetPackageDefinition _jmdictDef = AssetCatalogRegistry.GetDefinition(AssetPackageIds.Jmdict);

    public DualSourceAssetDownloaderTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"ks-dl-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    [Fact]
    public async Task Culture_weighted_probe_favors_modelscope_for_zh_cn_and_github_for_en_us()
    {
        var msUrl = "https://modelscope.cn/datasets/a/jmdict-1.0.0.zip";
        var ghUrl = "https://github.com/a/jmdict-1.0.0.zip";

        using var httpClient = new HttpClient(new DelegateHandler((req, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK))));

        var zhDownloader = new DualSourceAssetDownloader(
            httpClient, _tempDir, tieBreakerWindow: TimeSpan.FromMilliseconds(200), cultureOverride: CultureInfo.GetCultureInfo("zh-CN"));
        var zhOrder = await zhDownloader.OrderMirrorsAsync([ghUrl, msUrl], CancellationToken.None);
        Assert.Equal("modelscope.cn", zhOrder[0].Host);

        var enDownloader = new DualSourceAssetDownloader(
            httpClient, _tempDir, tieBreakerWindow: TimeSpan.FromMilliseconds(200), cultureOverride: CultureInfo.GetCultureInfo("en-US"));
        var enOrder = await enDownloader.OrderMirrorsAsync([msUrl, ghUrl], CancellationToken.None);
        Assert.Equal("github.com", enOrder[0].Host);
    }

    [Fact]
    public async Task Resumable_range_download_appends_partial_and_extracts_verified_zip()
    {
        var zipBytes = CreateZipBytes(("jmdict.db", Encoding.UTF8.GetBytes("sqlite-fixture-data-0123456789")));
        var shaHex = Convert.ToHexStringLower(SHA256.HashData(zipBytes));

        var partialDir = Path.Combine(_tempDir, ".downloads");
        Directory.CreateDirectory(partialDir);
        var partialPath = Path.Combine(partialDir, "jmdict-1.0.0.partial");
        const int prefixLength = 10;
        await File.WriteAllBytesAsync(partialPath, zipBytes[..prefixLength]);

        long? receivedRangeStart = null;
        using var httpClient = new HttpClient(new DelegateHandler((req, _) =>
        {
            if (req.Method == HttpMethod.Head)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));

            receivedRangeStart = req.Headers.Range?.Ranges.FirstOrDefault()?.From;
            if (receivedRangeStart == prefixLength)
            {
                var remaining = zipBytes[prefixLength..];
                var content = new ByteArrayContent(remaining);
                content.Headers.ContentRange = new ContentRangeHeaderValue(prefixLength, zipBytes.Length - 1, zipBytes.Length);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = content });
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(zipBytes) });
        }));

        var downloader = new DualSourceAssetDownloader(httpClient, _tempDir);
        var release = new AssetPackageRelease(1, "1.0.0", shaHex, zipBytes.Length, ["https://github.com/a/jmdict.zip"]);

        var result = await downloader.DownloadAndExtractAsync(_jmdictDef, release);
        Assert.Equal(prefixLength, receivedRangeStart);
        Assert.Equal(shaHex, result.Sha256Hex);
        Assert.True(File.Exists(Path.Combine(result.StagingDirectoryPath, "jmdict.db")));
        Assert.False(File.Exists(partialPath));
    }

    [Fact]
    public async Task Mirror_failover_recovers_when_first_mirror_fails()
    {
        var zipBytes = CreateZipBytes(("jmdict.db", Encoding.UTF8.GetBytes("mirror-failover-data")));
        var shaHex = Convert.ToHexStringLower(SHA256.HashData(zipBytes));

        var primaryUrl = "https://github.com/a/jmdict.zip";
        var backupUrl = "https://modelscope.cn/a/jmdict.zip";

        using var httpClient = new HttpClient(new DelegateHandler((req, _) =>
        {
            if (req.RequestUri!.Host == "github.com")
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(zipBytes),
            });
        }));

        var downloader = new DualSourceAssetDownloader(httpClient, _tempDir);
        var release = new AssetPackageRelease(1, "1.0.0", shaHex, zipBytes.Length, [primaryUrl, backupUrl]);

        var result = await downloader.DownloadAndExtractAsync(_jmdictDef, release);
        Assert.Equal("modelscope.cn", result.ActiveSource);
        Assert.True(File.Exists(Path.Combine(result.StagingDirectoryPath, "jmdict.db")));
    }

    [Fact]
    public async Task Server_returning_200_overwrites_stale_partial_cleanly()
    {
        var zipBytes = CreateZipBytes(("jmdict.db", Encoding.UTF8.GetBytes("full-body-replacement")));
        var shaHex = Convert.ToHexStringLower(SHA256.HashData(zipBytes));

        var partialDir = Path.Combine(_tempDir, ".downloads");
        Directory.CreateDirectory(partialDir);
        var partialPath = Path.Combine(partialDir, "jmdict-1.0.0.partial");
        await File.WriteAllBytesAsync(partialPath, Encoding.UTF8.GetBytes("stale-partial-garbage"));

        using var httpClient = new HttpClient(new DelegateHandler((req, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(zipBytes) })));

        var downloader = new DualSourceAssetDownloader(httpClient, _tempDir);
        var release = new AssetPackageRelease(1, "1.0.0", shaHex, zipBytes.Length, ["https://github.com/a/jmdict.zip"]);

        var result = await downloader.DownloadAndExtractAsync(_jmdictDef, release);
        Assert.Equal(shaHex, result.Sha256Hex);
        Assert.True(File.Exists(Path.Combine(result.StagingDirectoryPath, "jmdict.db")));
    }

    [Fact]
    public async Task Sha256_mismatch_fails_with_verification_error_and_deletes_partial()
    {
        var zipBytes = CreateZipBytes(("jmdict.db", Encoding.UTF8.GetBytes("actual-data")));
        var wrongSha = new string('f', 64);
        var partialPath = Path.Combine(_tempDir, ".downloads", "jmdict-1.0.0.partial");

        using var httpClient = new HttpClient(new DelegateHandler((req, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(zipBytes) })));

        var downloader = new DualSourceAssetDownloader(httpClient, _tempDir);
        var release = new AssetPackageRelease(1, "1.0.0", wrongSha, zipBytes.Length, ["https://github.com/a/jmdict.zip"]);

        var ex = await Assert.ThrowsAsync<AssetException>(() => downloader.DownloadAndExtractAsync(_jmdictDef, release));
        Assert.Equal(ErrorCodes.AssetVerificationFailed, ex.ErrorCode);
        Assert.False(File.Exists(partialPath));
    }

    [Fact]
    public async Task Download_exceeding_max_bytes_is_rejected()
    {
        var tinyDef = new AssetPackageDefinition(AssetPackageIds.Jmdict, AssetPackageTier.Core, 1, ["jmdict.db"], MaxBytes: 8, LegacyBaselineVersion: "3.6.2");
        var payload = new byte[64];
        var shaHex = Convert.ToHexStringLower(SHA256.HashData(payload));

        using var httpClient = new HttpClient(new DelegateHandler((req, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(payload) })));

        var downloader = new DualSourceAssetDownloader(httpClient, _tempDir);
        var release = new AssetPackageRelease(1, "1.0.0", shaHex, payload.Length, ["https://github.com/a/jmdict.zip"]);

        var ex = await Assert.ThrowsAsync<AssetException>(() => downloader.DownloadAndExtractAsync(tinyDef, release));
        Assert.Equal(ErrorCodes.AssetVerificationFailed, ex.ErrorCode);
    }

    [Theory]
    [InlineData("../escape.dll")]
    [InlineData("sub/../../escape.dll")]
    [InlineData(".. /escape.dll")]
    [InlineData("sub./jmdict.db")]
    [InlineData("sub /jmdict.db")]
    [InlineData("jmdict.db:evil")]
    [InlineData("sub/file.txt:Zone.Identifier")]
    [InlineData("/absolute.dll")]
    [InlineData("C:/windows/evil.dll")]
    public async Task Zip_slip_entries_are_rejected_and_staging_directory_is_cleaned(string maliciousEntryName)
    {
        var zipBytes = CreateZipBytes((maliciousEntryName, Encoding.UTF8.GetBytes("evil")));
        var shaHex = Convert.ToHexStringLower(SHA256.HashData(zipBytes));

        using var httpClient = new HttpClient(new DelegateHandler((req, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(zipBytes) })));

        var downloader = new DualSourceAssetDownloader(httpClient, _tempDir);
        var release = new AssetPackageRelease(1, "1.0.0", shaHex, zipBytes.Length, ["https://github.com/a/evil.zip"]);

        var ex = await Assert.ThrowsAsync<AssetException>(() => downloader.DownloadAndExtractAsync(_jmdictDef, release));
        Assert.Equal(ErrorCodes.AssetVerificationFailed, ex.ErrorCode);

        var stagingRoot = Path.Combine(_tempDir, ".staging");
        Assert.Empty(Directory.Exists(stagingRoot) ? Directory.GetDirectories(stagingRoot) : []);
    }

    [Fact]
    public void Unix_symlink_entry_in_zip_is_rejected()
    {
        var zipPath = Path.Combine(_tempDir, "symlink.zip");
        using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            var entry = archive.CreateEntry("jmdict.db");
            entry.ExternalAttributes = unchecked((int)0xA1FF0000);
            using var writer = new StreamWriter(entry.Open());
            writer.Write("/etc/passwd");
        }

        var stagingDir = Path.Combine(_tempDir, "staging-symlink");
        var ex = Assert.Throws<AssetException>(() =>
            DualSourceAssetDownloader.ExtractArchiveSafely(zipPath, stagingDir, _jmdictDef));
        Assert.Equal(ErrorCodes.AssetVerificationFailed, ex.ErrorCode);
    }

    [Fact]
    public void Missing_required_file_inside_zip_is_rejected()
    {
        var zipPath = Path.Combine(_tempDir, "missing.zip");
        File.WriteAllBytes(zipPath, CreateZipBytes(("other.txt", Encoding.UTF8.GetBytes("hello"))));

        var stagingDir = Path.Combine(_tempDir, "staging-missing");
        var ex = Assert.Throws<AssetException>(() =>
            DualSourceAssetDownloader.ExtractArchiveSafely(zipPath, stagingDir, _jmdictDef));
        Assert.Equal(ErrorCodes.AssetVerificationFailed, ex.ErrorCode);
    }

    [Fact]
    public void Duplicate_case_insensitive_entries_in_zip_are_rejected()
    {
        var zipPath = Path.Combine(_tempDir, "dup.zip");
        File.WriteAllBytes(zipPath, CreateZipBytes(
            ("jmdict.db", Encoding.UTF8.GetBytes("first")),
            ("JMdict.DB", Encoding.UTF8.GetBytes("second"))));

        var stagingDir = Path.Combine(_tempDir, "staging-dup");
        var ex = Assert.Throws<AssetException>(() =>
            DualSourceAssetDownloader.ExtractArchiveSafely(zipPath, stagingDir, _jmdictDef));
        Assert.Equal(ErrorCodes.AssetVerificationFailed, ex.ErrorCode);
    }

    [Fact]
    public void Extracted_size_exceeding_cap_is_rejected()
    {
        var tinyDef = new AssetPackageDefinition(AssetPackageIds.Jmdict, AssetPackageTier.Core, 1, ["jmdict.db"], MaxBytes: 16, LegacyBaselineVersion: "3.6.2");
        var zipPath = Path.Combine(_tempDir, "bomb.zip");
        File.WriteAllBytes(zipPath, CreateZipBytes(("jmdict.db", new byte[128])));

        var stagingDir = Path.Combine(_tempDir, "staging-bomb");
        var ex = Assert.Throws<AssetException>(() =>
            DualSourceAssetDownloader.ExtractArchiveSafely(zipPath, stagingDir, tinyDef));
        Assert.Equal(ErrorCodes.AssetVerificationFailed, ex.ErrorCode);
    }

    [Fact]
    public async Task Corrupt_partial_from_failed_mirror_retries_cleanly_from_zero_on_backup_mirror()
    {
        var zipBytes = CreateZipBytes(("jmdict.db", Encoding.UTF8.GetBytes("healthy-mirror-bytes-0123456789")));
        var shaHex = Convert.ToHexStringLower(SHA256.HashData(zipBytes));

        var partialDir = Path.Combine(_tempDir, ".downloads");
        Directory.CreateDirectory(partialDir);
        var partialPath = Path.Combine(partialDir, "jmdict-1.0.0.partial");
        // Seed a corrupt prefix (same length as prefix of valid zip).
        await File.WriteAllBytesAsync(partialPath, Encoding.UTF8.GetBytes("BADPREFIX!"));
        const int prefixLength = 10;

        var backupGetCount = 0;
        using var httpClient = new HttpClient(new DelegateHandler((req, _) =>
        {
            if (req.Method == HttpMethod.Head)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));

            if (req.RequestUri!.Host == "github.com")
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));

            backupGetCount++;
            var rangeStart = req.Headers.Range?.Ranges.FirstOrDefault()?.From;
            if (rangeStart == prefixLength)
            {
                var content = new ByteArrayContent(zipBytes[prefixLength..]);
                content.Headers.ContentRange = new ContentRangeHeaderValue(prefixLength, zipBytes.Length - 1, zipBytes.Length);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = content });
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(zipBytes) });
        }));

        var downloader = new DualSourceAssetDownloader(httpClient, _tempDir);
        var release = new AssetPackageRelease(1, "1.0.0", shaHex, zipBytes.Length,
            ["https://github.com/a/jmdict.zip", "https://modelscope.cn/a/jmdict.zip"]);

        var result = await downloader.DownloadAndExtractAsync(_jmdictDef, release);
        Assert.Equal("modelscope.cn", result.ActiveSource);
        Assert.Equal(2, backupGetCount);
        Assert.Equal(shaHex, result.Sha256Hex);
    }

    [Fact]
    public async Task Range_416_matching_complete_file_verifies_without_redownload()
    {
        var zipBytes = CreateZipBytes(("jmdict.db", Encoding.UTF8.GetBytes("already-complete-file")));
        var shaHex = Convert.ToHexStringLower(SHA256.HashData(zipBytes));

        var partialDir = Path.Combine(_tempDir, ".downloads");
        Directory.CreateDirectory(partialDir);
        await File.WriteAllBytesAsync(Path.Combine(partialDir, "jmdict-1.0.0.partial"), zipBytes);

        using var httpClient = new HttpClient(new DelegateHandler((req, _) =>
        {
            var resp = new HttpResponseMessage(HttpStatusCode.RequestedRangeNotSatisfiable)
            {
                Content = new ByteArrayContent([]),
            };
            resp.Content.Headers.ContentRange = new ContentRangeHeaderValue(zipBytes.Length);
            return Task.FromResult(resp);
        }));

        var downloader = new DualSourceAssetDownloader(httpClient, _tempDir);
        var release = new AssetPackageRelease(1, "1.0.0", shaHex, zipBytes.Length, ["https://github.com/a/jmdict.zip"]);

        var result = await downloader.DownloadAndExtractAsync(_jmdictDef, release);
        Assert.Equal(shaHex, result.Sha256Hex);
        Assert.True(File.Exists(Path.Combine(result.StagingDirectoryPath, "jmdict.db")));
    }

    [Fact]
    public async Task Unexpected_206_with_mismatched_content_range_restarts_from_zero()
    {
        var zipBytes = CreateZipBytes(("jmdict.db", Encoding.UTF8.GetBytes("restart-after-bad-206")));
        var shaHex = Convert.ToHexStringLower(SHA256.HashData(zipBytes));

        var partialDir = Path.Combine(_tempDir, ".downloads");
        Directory.CreateDirectory(partialDir);
        await File.WriteAllBytesAsync(Path.Combine(partialDir, "jmdict-1.0.0.partial"), zipBytes[..5]);

        var getAttempt = 0;
        using var httpClient = new HttpClient(new DelegateHandler((req, _) =>
        {
            if (req.Method == HttpMethod.Head)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));

            getAttempt++;
            if (getAttempt == 1)
            {
                // Return mismatched Content-Range offset (0 instead of 5).
                var badContent = new ByteArrayContent(zipBytes);
                badContent.Headers.ContentRange = new ContentRangeHeaderValue(0, zipBytes.Length - 1, zipBytes.Length);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = badContent });
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(zipBytes) });
        }));

        var downloader = new DualSourceAssetDownloader(httpClient, _tempDir);
        var release = new AssetPackageRelease(1, "1.0.0", shaHex, zipBytes.Length, ["https://github.com/a/jmdict.zip"]);

        var result = await downloader.DownloadAndExtractAsync(_jmdictDef, release);
        Assert.Equal(2, getAttempt);
        Assert.Equal(shaHex, result.Sha256Hex);
    }

    [Fact]
    public async Task Probe_and_download_attach_default_user_agent_without_duplicating_existing_header()
    {
        var zipBytes = CreateZipBytes(("jmdict.db", Encoding.UTF8.GetBytes("ua-header-test")));
        var shaHex = Convert.ToHexStringLower(SHA256.HashData(zipBytes));

        var bareAgents = new List<(HttpMethod Method, string UserAgent)>();
        using (var bareClient = new HttpClient(new DelegateHandler((req, _) =>
        {
            bareAgents.Add((req.Method, req.Headers.UserAgent.ToString()));
            if (req.Method == HttpMethod.Head)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(zipBytes),
            });
        })))
        {
            var downloader = new DualSourceAssetDownloader(bareClient, _tempDir);
            var release = new AssetPackageRelease(
                1, "1.0.0", shaHex, zipBytes.Length,
                ["https://modelscope.cn/a/jmdict.zip", "https://github.com/a/jmdict.zip"]);
            await downloader.DownloadAndExtractAsync(_jmdictDef, release);
        }

        Assert.Contains(bareAgents, entry => entry.Method == HttpMethod.Head && entry.UserAgent.Contains("KotobaSenpai/", StringComparison.Ordinal));
        Assert.Contains(bareAgents, entry => entry.Method == HttpMethod.Get && entry.UserAgent.Contains("KotobaSenpai/", StringComparison.Ordinal));

        var presetAgents = new List<string>();
        using (var presetClient = new HttpClient(new DelegateHandler((req, _) =>
        {
            presetAgents.Add(req.Headers.UserAgent.ToString());
            if (req.Method == HttpMethod.Head)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(zipBytes),
            });
        })))
        {
            presetClient.DefaultRequestHeaders.UserAgent.ParseAdd("CustomClient/2.0");
            var downloader = new DualSourceAssetDownloader(presetClient, _tempDir);
            var release = new AssetPackageRelease(
                1, "1.0.0", shaHex, zipBytes.Length,
                ["https://modelscope.cn/a/jmdict.zip", "https://github.com/a/jmdict.zip"]);
            await downloader.DownloadAndExtractAsync(_jmdictDef, release);
        }

        Assert.NotEmpty(presetAgents);
        Assert.All(presetAgents, ua => Assert.Equal("CustomClient/2.0", ua));
    }

    private static byte[] CreateZipBytes(params (string Name, byte[] Content)[] entries)
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in entries)
            {
                var entry = archive.CreateEntry(name);
                using var stream = entry.Open();
                stream.Write(content, 0, content.Length);
            }
        }
        return ms.ToArray();
    }

    private sealed class DelegateHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) => handler(request, cancellationToken);
    }
}
