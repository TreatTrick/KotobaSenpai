using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using KotobaSenpai.Core.Logging;
using KotobaSenpai.Core.Ocr;

namespace KotobaSenpai.Platform.Windows.Ocr.NdlocrLite;

/// <summary>
/// Downloads, SHA-256-verifies, and atomically installs the 3 pinned NDLOCR-Lite v2 required files
/// into <see cref="NdlocrLiteModelAssets.UserInstallDirectory"/> (or an explicit target directory for testing).
/// </summary>
public sealed class NdlocrLiteModelInstaller(
    HttpClient httpClient,
    NdlocrLiteModelAvailability availability,
    ILogger? logger = null,
    string? targetDirectory = null) : INdlocrLiteModelInstaller
{
    private readonly HttpClient _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
    private readonly NdlocrLiteModelAvailability _availability = availability ?? throw new ArgumentNullException(nameof(availability));
    private readonly string? _targetDirectory = targetDirectory;

    public event EventHandler? AvailabilityChanged
    {
        add => _availability.AvailabilityChanged += value;
        remove => _availability.AvailabilityChanged -= value;
    }

    public bool IsInstalled => string.IsNullOrWhiteSpace(_targetDirectory)
        ? _availability.RefreshAvailability().IsAvailable
        : NdlocrLiteModelAssets.HasRequiredFiles(_targetDirectory);

    public async Task InstallAsync(IProgress<NdlocrLiteInstallProgress>? progress, CancellationToken cancellationToken = default)
    {
        var destinationDir = string.IsNullOrWhiteSpace(_targetDirectory)
            ? NdlocrLiteModelAssets.UserInstallDirectory
            : Path.GetFullPath(_targetDirectory);

        if (NdlocrLiteModelAssets.HasRequiredFiles(destinationDir))
        {
            _availability.RefreshAvailability();
            progress?.Report(new NdlocrLiteInstallProgress(NdlocrLiteInstallStage.Completed, 100));
            return;
        }

        var parentDir = Path.GetDirectoryName(destinationDir)
            ?? throw new InvalidOperationException("Unable to determine parent directory for NDLOCR-Lite assets.");
        Directory.CreateDirectory(parentDir);

        var token = Guid.NewGuid().ToString("N");
        var tempRoot = Path.Combine(parentDir, $"ndlocr-download-{token}");
        var stagingDir = Path.Combine(parentDir, $"ndlocr-staging-{token}");
        var backupDir = Path.Combine(parentDir, $"ndlocr-backup-{token}");

        Directory.CreateDirectory(tempRoot);
        Directory.CreateDirectory(stagingDir);

        try
        {
            var assets = NdlocrLiteModelAssets.RequiredAssets;
            var sliceWidth = 90.0 / assets.Count;
            for (var i = 0; i < assets.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var asset = assets[i];
                var downloadedPath = Path.Combine(tempRoot, asset.FileName);
                var sliceStart = i * sliceWidth;

                await DownloadFileAsync(asset.DownloadUrl, downloadedPath, sliceStart, sliceWidth, progress, cancellationToken)
                    .ConfigureAwait(false);
                progress?.Report(new NdlocrLiteInstallProgress(NdlocrLiteInstallStage.Verifying, sliceStart + sliceWidth));
                VerifySha256(downloadedPath, asset.Sha256, asset.FileName);
                File.Move(downloadedPath, Path.Combine(stagingDir, asset.FileName), overwrite: true);
            }

            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(new NdlocrLiteInstallProgress(NdlocrLiteInstallStage.Installing, 95));

            if (!NdlocrLiteModelAssets.HasRequiredFiles(stagingDir))
                throw new InvalidDataException("Staged NDLOCR-Lite assets are incomplete.");

            if (Directory.Exists(destinationDir))
                Directory.Move(destinationDir, backupDir);
            Directory.Move(stagingDir, destinationDir);
            if (Directory.Exists(backupDir))
                Directory.Delete(backupDir, recursive: true);

            _availability.RefreshAvailability();
            logger?.LogInformation("Installed NDLOCR-Lite v2 vertical OCR models to '{0}'.", destinationDir);
            progress?.Report(new NdlocrLiteInstallProgress(NdlocrLiteInstallStage.Completed, 100));
        }
        catch
        {
            if (!Directory.Exists(destinationDir) && Directory.Exists(backupDir))
            {
                try { Directory.Move(backupDir, destinationDir); }
                catch { /* Best-effort rollback. */ }
            }
            throw;
        }
        finally
        {
            TryDeleteDirectory(tempRoot);
            TryDeleteDirectory(stagingDir);
            TryDeleteDirectory(backupDir);
        }
    }

    private async Task DownloadFileAsync(
        string url,
        string destinationPath,
        double sliceStart,
        double sliceWidth,
        IProgress<NdlocrLiteInstallProgress>? progress,
        CancellationToken cancellationToken)
    {
        using var response = await _httpClient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        var totalBytes = response.Content.Headers.ContentLength;
        await using var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using var output = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);

        var buffer = new byte[81920];
        long readTotal = 0;
        while (true)
        {
            var read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read == 0)
                break;

            await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            readTotal += read;
            if (totalBytes is > 0)
            {
                var pct = sliceStart + sliceWidth * Math.Clamp((double)readTotal / totalBytes.Value, 0, 1);
                progress?.Report(new NdlocrLiteInstallProgress(NdlocrLiteInstallStage.Downloading, pct));
            }
            else
            {
                progress?.Report(new NdlocrLiteInstallProgress(NdlocrLiteInstallStage.Downloading, null));
            }
        }
    }

    private static void VerifySha256(string filePath, string expectedHex, string label)
    {
        using var stream = File.OpenRead(filePath);
        var actualHex = Convert.ToHexString(SHA256.HashData(stream));
        if (!string.Equals(actualHex, expectedHex, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"SHA-256 mismatch for '{label}' (got {actualHex}, expected {expectedHex}).");
    }

    private static void TryDeleteDirectory(string path)
    {
        if (!Directory.Exists(path))
            return;
        try { Directory.Delete(path, recursive: true); }
        catch { /* Best-effort cleanup. */ }
    }
}
