using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using KotobaSenpai.Core.Assets;
using KotobaSenpai.Core.Logging;
using KotobaSenpai.Core.Speech;

namespace KotobaSenpai.Platform.Windows.Speech;

/// <summary>
/// Installer for VOICEVOX Nemo TTS assets. Bridges to <see cref="IAssetPackageManager"/>
/// for the decoupled <c>tts-openjtalk-dic</c> and <c>tts-voicevox-nemo</c> packages when supplied;
/// retains the legacy direct-download path for standalone callers and tests.
/// </summary>
public sealed class VoicevoxVoicePackInstaller : IVoicePackInstaller, IDisposable
{
    private readonly HttpClient? _httpClient;
    private readonly IAssetPackageManager? _packageManager;
    private readonly VoicevoxNemoSynthesizer _synthesizer;
    private readonly ILogger? _logger;
    private bool _disposed;

    public VoicevoxVoicePackInstaller(
        HttpClient httpClient,
        VoicevoxNemoSynthesizer synthesizer,
        ILogger? logger = null)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _synthesizer = synthesizer ?? throw new ArgumentNullException(nameof(synthesizer));
        _logger = logger;
    }

    /// <summary>
    /// Bridges <see cref="IVoicePackInstaller"/> to <see cref="IAssetPackageManager"/> for
    /// <c>tts-openjtalk-dic</c> and <c>tts-voicevox-nemo</c> and refreshes the synthesizer when either package changes.
    /// </summary>
    public VoicevoxVoicePackInstaller(
        IAssetPackageManager packageManager,
        VoicevoxNemoSynthesizer synthesizer,
        ILogger? logger = null)
    {
        _packageManager = packageManager ?? throw new ArgumentNullException(nameof(packageManager));
        _synthesizer = synthesizer ?? throw new ArgumentNullException(nameof(synthesizer));
        _logger = logger;
        _packageManager.PackageChanged += OnPackageChanged;
    }

    public bool IsInstalled => _packageManager is not null
        ? _synthesizer.IsAvailable
        : VoicevoxAssetPaths.TryResolveAvailableDirectory(null, out _);

    public async Task InstallAsync(IProgress<VoicePackInstallProgress>? progress, CancellationToken cancellationToken = default)
    {
        if (_packageManager is not null)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            cancellationToken.ThrowIfCancellationRequested();

            var pending = AssetPackageIds.VoicePackPackageIds
                .Select(_packageManager.GetStatus)
                .Where(s => s.State != AssetPackageState.Installed)
                .ToArray();

            if (pending.Length == 0)
            {
                _synthesizer.RefreshAvailability();
                progress?.Report(new VoicePackInstallProgress(VoicePackInstallStage.Completed, 100));
                return;
            }

            var totalExpected = pending.Sum(s => Math.Max(0L, s.LatestCompatibleRelease?.SizeBytes ?? 0L));
            long completedBytes = 0;

            for (var i = 0; i < pending.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var member = pending[i];
                var memberExpected = Math.Max(0L, member.LatestCompatibleRelease?.SizeBytes ?? 0L);
                var memberIndex = i;
                var memberCount = pending.Length;
                var offsetBytes = completedBytes;

                IProgress<AssetInstallProgress>? bridged = progress is null
                    ? null
                    : new SynchronousProgress<AssetInstallProgress>(p =>
                    {
                        if (p.Stage == AssetInstallStage.Completed)
                            return;
                        progress.Report(MapAggregateProgress(p, memberIndex, memberCount, offsetBytes, memberExpected, totalExpected));
                    });

                await _packageManager.InstallOrUpgradePackageAsync(
                    member.Definition.Id,
                    bridged,
                    cancellationToken).ConfigureAwait(false);
                completedBytes += memberExpected;
            }

            _synthesizer.RefreshAvailability();
            progress?.Report(new VoicePackInstallProgress(VoicePackInstallStage.Completed, 100));
            return;
        }

        if (IsInstalled)
        {
            _synthesizer.RefreshAvailability();
            progress?.Report(new VoicePackInstallProgress(VoicePackInstallStage.Completed, 100));
            return;
        }

        var targetRoot = VoicevoxAssetPaths.UserInstallDirectory;
        var parentDir = Path.GetDirectoryName(targetRoot)
            ?? throw new InvalidOperationException("Unable to determine parent directory for TTS assets.");
        Directory.CreateDirectory(parentDir);

        var token = Guid.NewGuid().ToString("N");
        var tempRoot = Path.Combine(parentDir, $"tts-download-{token}");
        var stagingDir = Path.Combine(parentDir, $"tts-staging-{token}");
        var backupDir = Path.Combine(parentDir, $"tts-backup-{token}");

        Directory.CreateDirectory(tempRoot);
        Directory.CreateDirectory(stagingDir);

        try
        {
            var downloads = new[]
            {
                (Name: "voicevox_core.zip", Url: VoicevoxAssetPaths.VoicevoxCoreUrl, Sha256: VoicevoxAssetPaths.VoicevoxCoreSha256),
                (Name: "voicevox_onnxruntime.tgz", Url: VoicevoxAssetPaths.VoicevoxOnnxRuntimeUrl, Sha256: VoicevoxAssetPaths.VoicevoxOnnxRuntimeSha256),
                (Name: "open_jtalk_dic.tar.gz", Url: VoicevoxAssetPaths.OpenJtalkDicUrl, Sha256: VoicevoxAssetPaths.OpenJtalkDicSha256),
                (Name: VoicevoxAssetPaths.NemoVvmFileName, Url: VoicevoxAssetPaths.NemoVvmUrl, Sha256: VoicevoxAssetPaths.NemoVvmSha256),
            };

            for (var i = 0; i < downloads.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var item = downloads[i];
                var destination = Path.Combine(tempRoot, item.Name);
                var sliceStart = i * 22.0;
                var sliceWidth = 22.0;

                await DownloadFileAsync(item.Url, destination, sliceStart, sliceWidth, progress, cancellationToken).ConfigureAwait(false);
                progress?.Report(new VoicePackInstallProgress(VoicePackInstallStage.Verifying, sliceStart + sliceWidth));
                VerifySha256(destination, item.Sha256, item.Name);
            }

            progress?.Report(new VoicePackInstallProgress(VoicePackInstallStage.Extracting, 90));
            cancellationToken.ThrowIfCancellationRequested();

            ExtractVoicevoxCore(Path.Combine(tempRoot, "voicevox_core.zip"), stagingDir);
            ExtractTarGz(Path.Combine(tempRoot, "voicevox_onnxruntime.tgz"), Path.Combine(tempRoot, "ort"));
            CopyRequiredFile(
                FindSingleFile(Path.Combine(tempRoot, "ort"), VoicevoxAssetPaths.OnnxRuntimeDllFileName),
                Path.Combine(stagingDir, VoicevoxAssetPaths.OnnxRuntimeDllFileName));
            var termsFile = Directory.EnumerateFiles(Path.Combine(tempRoot, "ort"), "TERMS.txt", SearchOption.AllDirectories).FirstOrDefault();
            if (termsFile is not null)
                File.Copy(termsFile, Path.Combine(stagingDir, VoicevoxAssetPaths.OnnxRuntimeTermsFileName), overwrite: true);

            ExtractTarGz(Path.Combine(tempRoot, "open_jtalk_dic.tar.gz"), Path.Combine(tempRoot, "dic"));
            var dicSentinel = FindSingleFile(Path.Combine(tempRoot, "dic"), VoicevoxAssetPaths.OpenJtalkSentinelFileName);
            var dicSourceDir = Path.GetDirectoryName(dicSentinel)!;
            CopyDirectory(dicSourceDir, Path.Combine(stagingDir, VoicevoxAssetPaths.OpenJtalkDicDirectoryName));

            File.Copy(
                Path.Combine(tempRoot, VoicevoxAssetPaths.NemoVvmFileName),
                Path.Combine(stagingDir, VoicevoxAssetPaths.NemoVvmFileName),
                overwrite: true);

            if (!VoicevoxAssetPaths.HasRequiredAssets(stagingDir))
                throw new InvalidDataException("Staged VOICEVOX Nemo TTS assets are incomplete.");

            if (Directory.Exists(targetRoot))
                Directory.Move(targetRoot, backupDir);
            Directory.Move(stagingDir, targetRoot);
            if (Directory.Exists(backupDir))
                Directory.Delete(backupDir, recursive: true);

            _synthesizer.RefreshAvailability();
            _logger?.LogInformation("Installed VOICEVOX Nemo TTS voice pack to '{0}'.", targetRoot);
            progress?.Report(new VoicePackInstallProgress(VoicePackInstallStage.Completed, 100));
        }
        catch
        {
            if (!Directory.Exists(targetRoot) && Directory.Exists(backupDir))
            {
                try { Directory.Move(backupDir, targetRoot); }
                catch { /* Keep best-effort cleanup. */ }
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
        IProgress<VoicePackInstallProgress>? progress,
        CancellationToken cancellationToken)
    {
        using var response = await _httpClient!.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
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
                progress?.Report(new VoicePackInstallProgress(VoicePackInstallStage.Downloading, pct));
            }
            else
            {
                progress?.Report(new VoicePackInstallProgress(VoicePackInstallStage.Downloading, null));
            }
        }
    }

    private static void ExtractVoicevoxCore(string zipPath, string stagingDir)
    {
        using var zip = ZipFile.OpenRead(zipPath);
        var dllEntry = zip.Entries.FirstOrDefault(entry =>
            string.Equals(entry.Name, VoicevoxAssetPaths.CoreDllFileName, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidDataException($"'{VoicevoxAssetPaths.CoreDllFileName}' was not found in the VOICEVOX Core archive.");
        dllEntry.ExtractToFile(Path.Combine(stagingDir, VoicevoxAssetPaths.CoreDllFileName), overwrite: true);
    }

    private static void ExtractTarGz(string tarGzPath, string destinationDir)
    {
        Directory.CreateDirectory(destinationDir);
        using var fileStream = File.OpenRead(tarGzPath);
        using var gzipStream = new GZipStream(fileStream, CompressionMode.Decompress);
        TarFile.ExtractToDirectory(gzipStream, destinationDir, overwriteFiles: true);
    }

    private static string FindSingleFile(string rootDir, string fileName)
        => Directory.EnumerateFiles(rootDir, fileName, SearchOption.AllDirectories).FirstOrDefault()
            ?? throw new InvalidDataException($"Expected file '{fileName}' was not found after extraction.");

    private static void CopyRequiredFile(string source, string destination)
        => File.Copy(source, destination, overwrite: true);

    private static void CopyDirectory(string sourceDir, string destinationDir)
    {
        Directory.CreateDirectory(destinationDir);
        foreach (var file in Directory.EnumerateFiles(sourceDir))
        {
            var target = Path.Combine(destinationDir, Path.GetFileName(file));
            File.Copy(file, target, overwrite: true);
        }
    }

    private static void VerifySha256(string filePath, string expectedHex, string label)
    {
        using var stream = File.OpenRead(filePath);
        var actualHex = Convert.ToHexString(SHA256.HashData(stream));
        if (!string.Equals(actualHex, expectedHex, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"SHA-256 mismatch for '{label}' (got {actualHex}, expected {expectedHex}).");
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        if (_packageManager is not null)
            _packageManager.PackageChanged -= OnPackageChanged;
    }

    private void OnPackageChanged(object? sender, string packageId)
    {
        if (string.Equals(packageId, AssetPackageIds.TtsVoicevoxNemo, StringComparison.Ordinal)
            || string.Equals(packageId, AssetPackageIds.TtsOpenJtalkDic, StringComparison.Ordinal))
        {
            _synthesizer.RefreshAvailability();
        }
    }

    private sealed class SynchronousProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }

    private static VoicePackInstallProgress MapAggregateProgress(
        AssetInstallProgress progress,
        int memberIndex,
        int memberCount,
        long offsetBytes,
        long memberExpectedBytes,
        long totalExpectedBytes)
    {
        var stage = progress.Stage switch
        {
            AssetInstallStage.Probing => VoicePackInstallStage.Downloading,
            AssetInstallStage.Downloading => VoicePackInstallStage.Downloading,
            AssetInstallStage.Verifying => VoicePackInstallStage.Verifying,
            AssetInstallStage.Extracting => VoicePackInstallStage.Extracting,
            AssetInstallStage.Installing => VoicePackInstallStage.Extracting,
            AssetInstallStage.Completed => VoicePackInstallStage.Completed,
            _ => VoicePackInstallStage.Downloading,
        };

        if (totalExpectedBytes > 0)
        {
            var memberProgress = progress.Stage switch
            {
                AssetInstallStage.Downloading => progress.TotalBytes is > 0
                    ? 0.88 * Math.Clamp((double)progress.BytesReceived / progress.TotalBytes.Value, 0.0, 1.0)
                    : 0.0,
                AssetInstallStage.Verifying => 0.90,
                AssetInstallStage.Extracting => 0.95,
                AssetInstallStage.Installing => 0.97,
                _ => 0.0,
            };
            var effectiveCurrent = memberExpectedBytes > 0
                ? memberExpectedBytes * memberProgress
                : 0.0;
            var pct = 100.0 * Math.Clamp((offsetBytes + effectiveCurrent) / totalExpectedBytes, 0.0, 1.0);
            return new VoicePackInstallProgress(stage, pct);
        }

        var localFraction = progress.Stage switch
        {
            AssetInstallStage.Downloading => progress.TotalBytes is > 0
                ? 0.88 * Math.Clamp((double)progress.BytesReceived / progress.TotalBytes.Value, 0.0, 1.0)
                : (double?)null,
            AssetInstallStage.Verifying => 0.90,
            AssetInstallStage.Extracting => 0.95,
            AssetInstallStage.Installing => 0.97,
            _ => 0.0,
        };
        if (localFraction is null)
            return new VoicePackInstallProgress(stage, null);

        var sliceWidth = 100.0 / Math.Max(1, memberCount);
        var aggregatePct = sliceWidth * (memberIndex + localFraction.Value);
        return new VoicePackInstallProgress(stage, aggregatePct);
    }

    private static void TryDeleteDirectory(string path)
    {
        if (!Directory.Exists(path))
            return;
        try { Directory.Delete(path, recursive: true); }
        catch { /* Best effort cleanup. */ }
    }
}
