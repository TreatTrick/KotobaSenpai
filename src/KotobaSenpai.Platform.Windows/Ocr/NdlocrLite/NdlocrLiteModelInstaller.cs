using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using KotobaSenpai.Core.Assets;
using KotobaSenpai.Core.Logging;
using KotobaSenpai.Core.Ocr;

namespace KotobaSenpai.Platform.Windows.Ocr.NdlocrLite;

/// <summary>
/// Downloads, SHA-256-verifies, and atomically installs the 3 pinned NDLOCR-Lite v2 required files
/// into <see cref="NdlocrLiteModelAssets.ModelDirEnvironmentVariable"/> when set,
/// <see cref="NdlocrLiteModelAssets.UserInstallDirectory"/> otherwise, or an explicit target directory for testing.
/// Serializes installs both in-process and across processes using a lock scoped to the destination directory.
/// </summary>
public sealed class NdlocrLiteModelInstaller : INdlocrLiteModelInstaller, IDisposable
{
    private const string DownloadDirPrefix = "ndlocr-download-";
    private const string StagingDirPrefix = "ndlocr-staging-";
    private const string BackupDirPrefix = "ndlocr-backup-";
    private const string DefaultInstallDirectoryName = "ndlocr-lite";
    private static readonly string[] TempDirPrefixes = [DownloadDirPrefix, StagingDirPrefix, BackupDirPrefix];
    private static readonly TimeSpan MutexWaitTimeout = TimeSpan.FromMinutes(5);

    private readonly HttpClient? _httpClient;
    private readonly IAssetPackageManager? _packageManager;
    private readonly NdlocrLiteModelAvailability _availability;
    private readonly ILogger? _logger;
    private readonly string? _targetDirectory;
    private readonly IReadOnlyList<NdlocrLiteModelAsset> _requiredAssets;
    private readonly object _lifecycleGate = new();
    private readonly CancellationTokenSource _disposeCts = new();
    private readonly SemaphoreSlim _inProcessLock = new(1, 1);
    private int _activeCallers;
    private bool _disposed;

    public NdlocrLiteModelInstaller(
        HttpClient httpClient,
        NdlocrLiteModelAvailability availability,
        ILogger? logger = null,
        string? targetDirectory = null)
        : this(httpClient, availability, logger, targetDirectory, NdlocrLiteModelAssets.RequiredAssets)
    {
    }

    /// <summary>
    /// Bridges <see cref="INdlocrLiteModelInstaller"/> to <see cref="IAssetPackageManager"/>
    /// for the <c>ocr-vertical-ndlocr</c> package and forwards <c>PackageChanged</c> notifications.
    /// </summary>
    public NdlocrLiteModelInstaller(
        IAssetPackageManager packageManager,
        NdlocrLiteModelAvailability availability,
        ILogger? logger = null)
    {
        _packageManager = packageManager ?? throw new ArgumentNullException(nameof(packageManager));
        _availability = availability ?? throw new ArgumentNullException(nameof(availability));
        _logger = logger;
        _requiredAssets = NdlocrLiteModelAssets.RequiredAssets;
        _packageManager.PackageChanged += OnPackageChanged;
    }

    internal NdlocrLiteModelInstaller(
        HttpClient httpClient,
        NdlocrLiteModelAvailability availability,
        ILogger? logger,
        string? targetDirectory,
        IReadOnlyList<NdlocrLiteModelAsset> requiredAssets)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _availability = availability ?? throw new ArgumentNullException(nameof(availability));
        _logger = logger;
        _targetDirectory = targetDirectory;
        _requiredAssets = requiredAssets ?? throw new ArgumentNullException(nameof(requiredAssets));
    }

    private void OnPackageChanged(object? sender, string packageId)
    {
        if (string.Equals(packageId, AssetPackageIds.OcrVerticalNdlocr, StringComparison.Ordinal))
            _availability.RefreshAvailability();
    }

    public event EventHandler? AvailabilityChanged
    {
        add => _availability.AvailabilityChanged += value;
        remove => _availability.AvailabilityChanged -= value;
    }

    public bool IsInstalled => _availability.IsAvailable;

    public async Task InstallAsync(IProgress<NdlocrLiteInstallProgress>? progress, CancellationToken cancellationToken = default)
    {
        if (_packageManager is not null)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            cancellationToken.ThrowIfCancellationRequested();
            IProgress<AssetInstallProgress>? bridged = progress is null
                ? null
                : new SynchronousProgress<AssetInstallProgress>(p => progress.Report(MapProgress(p)));
            await _packageManager.InstallOrUpgradePackageAsync(
                AssetPackageIds.OcrVerticalNdlocr,
                bridged,
                cancellationToken).ConfigureAwait(false);
            _availability.RefreshAvailability();
            return;
        }

        lock (_lifecycleGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _activeCallers++;
        }

        CancellationTokenSource? linkedCts = null;
        var lockAcquired = false;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _disposeCts.Token);
            var effectiveToken = linkedCts.Token;

            var destinationDir = ResolveInstallDirectory(_targetDirectory);
            var parentDir = Path.GetDirectoryName(destinationDir)
                ?? throw new InvalidOperationException("Unable to determine parent directory for NDLOCR-Lite assets.");
            var dirHashPrefix = ComputeDirectoryHashPrefix(destinationDir);

            await _inProcessLock.WaitAsync(effectiveToken).ConfigureAwait(false);
            lockAcquired = true;

            effectiveToken.ThrowIfCancellationRequested();

            // Run the named Mutex wait and critical section on a dedicated thread so Wait and ReleaseMutex
            // always execute on the exact same OS thread without blocking the thread pool.
            await Task.Factory.StartNew(
                () => RunWithCrossProcessMutex(destinationDir, parentDir, dirHashPrefix, progress, effectiveToken),
                CancellationToken.None,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default).ConfigureAwait(false);
        }
        finally
        {
            if (lockAcquired)
                _inProcessLock.Release();
            linkedCts?.Dispose();
            ReleaseLifecycleRef();
        }
    }

    public void Dispose()
    {
        if (_packageManager is not null)
            _packageManager.PackageChanged -= OnPackageChanged;

        lock (_lifecycleGate)
        {
            if (_disposed)
                return;
            _disposed = true;
            _activeCallers++;
        }

        try
        {
            _disposeCts.Cancel();
        }
        finally
        {
            ReleaseLifecycleRef();
        }
    }

    private void ReleaseLifecycleRef()
    {
        bool shouldDisposeResources;
        lock (_lifecycleGate)
        {
            _activeCallers--;
            shouldDisposeResources = _disposed && _activeCallers == 0;
        }

        if (shouldDisposeResources)
        {
            _inProcessLock.Dispose();
            _disposeCts.Dispose();
        }
    }

    private void RunWithCrossProcessMutex(
        string destinationDir,
        string parentDir,
        string dirHashPrefix,
        IProgress<NdlocrLiteInstallProgress>? progress,
        CancellationToken cancellationToken)
    {
        using var mutex = new Mutex(initiallyOwned: false, BuildMutexName(dirHashPrefix));
        var mutexAcquired = false;
        try
        {
            AcquireInstallMutex(mutex, cancellationToken, destinationDir);
            mutexAcquired = true;

            cancellationToken.ThrowIfCancellationRequested();
            InstallLockedAsync(destinationDir, parentDir, dirHashPrefix, progress, cancellationToken)
                .GetAwaiter()
                .GetResult();
        }
        finally
        {
            if (mutexAcquired)
                mutex.ReleaseMutex();
        }
    }

    private static void AcquireInstallMutex(Mutex mutex, CancellationToken cancellationToken, string destinationDir)
    {
        try
        {
            if (cancellationToken.CanBeCanceled)
            {
                var waitIndex = WaitHandle.WaitAny([mutex, cancellationToken.WaitHandle], MutexWaitTimeout);
                if (waitIndex == 1)
                    throw new OperationCanceledException(cancellationToken);
                if (waitIndex == WaitHandle.WaitTimeout)
                    throw new TimeoutException($"Timed out waiting for NDLOCR-Lite install lock for '{destinationDir}'.");
            }
            else if (!mutex.WaitOne(MutexWaitTimeout))
            {
                throw new TimeoutException($"Timed out waiting for NDLOCR-Lite install lock for '{destinationDir}'.");
            }
        }
        catch (AbandonedMutexException ex) when (!cancellationToken.CanBeCanceled || ex.MutexIndex == 0)
        {
            // Prior process exited while holding the mutex; ownership is now transferred to this thread.
        }
    }

    private async Task InstallLockedAsync(
        string destinationDir,
        string parentDir,
        string dirHashPrefix,
        IProgress<NdlocrLiteInstallProgress>? progress,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(parentDir);

        // Reconcile any interrupted swap before downloading so a verified backup is restored cleanly
        // and already-installed files are hashed only once.
        if (await TryRecoverFromBackupAsync(destinationDir, parentDir, dirHashPrefix, cancellationToken)
                .ConfigureAwait(false))
        {
            SweepOrphanedTempDirectories(parentDir, destinationDir, dirHashPrefix);
            _availability.RefreshAvailability();
            progress?.Report(new NdlocrLiteInstallProgress(NdlocrLiteInstallStage.Completed, 100));
            return;
        }

        SweepOrphanedTempDirectories(parentDir, destinationDir, dirHashPrefix);

        var token = Guid.NewGuid().ToString("N");
        var tempRoot = Path.Combine(parentDir, $"{DownloadDirPrefix}{dirHashPrefix}-{token}");
        var stagingDir = Path.Combine(parentDir, $"{StagingDirPrefix}{dirHashPrefix}-{token}");
        var backupDir = Path.Combine(parentDir, $"{BackupDirPrefix}{dirHashPrefix}-{token}");

        Directory.CreateDirectory(tempRoot);
        Directory.CreateDirectory(stagingDir);

        try
        {
            var sliceWidth = 90.0 / _requiredAssets.Count;
            for (var i = 0; i < _requiredAssets.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var asset = _requiredAssets[i];
                var downloadedPath = Path.Combine(tempRoot, asset.FileName);
                var sliceStart = i * sliceWidth;

                await DownloadFileAsync(asset, downloadedPath, sliceStart, sliceWidth, progress, cancellationToken)
                    .ConfigureAwait(false);
                progress?.Report(new NdlocrLiteInstallProgress(NdlocrLiteInstallStage.Verifying, sliceStart + sliceWidth));
                await VerifySha256Async(downloadedPath, asset.Sha256, asset.FileName, cancellationToken)
                    .ConfigureAwait(false);
                File.Move(downloadedPath, Path.Combine(stagingDir, asset.FileName), overwrite: true);
            }

            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(new NdlocrLiteInstallProgress(NdlocrLiteInstallStage.Installing, 95));

            if (!HasRequiredFiles(stagingDir))
                throw new InvalidDataException("Staged NDLOCR-Lite assets are incomplete.");

            if (Directory.Exists(destinationDir))
            {
                PreserveOptionalAssets(destinationDir, stagingDir);
                Directory.Move(destinationDir, backupDir);
            }
            Directory.Move(stagingDir, destinationDir);
            TryDeleteDirectory(backupDir);

            _availability.RefreshAvailability();
            _logger?.LogInformation("Installed NDLOCR-Lite v2 vertical OCR models to '{0}'.", destinationDir);
            progress?.Report(new NdlocrLiteInstallProgress(NdlocrLiteInstallStage.Completed, 100));
        }
        catch
        {
            if (!Directory.Exists(destinationDir) && Directory.Exists(backupDir))
            {
                try { Directory.Move(backupDir, destinationDir); }
                catch (IOException) { /* Best-effort rollback. */ }
                catch (UnauthorizedAccessException) { /* Best-effort rollback. */ }
            }
            throw;
        }
        finally
        {
            TryDeleteDirectory(tempRoot);
            TryDeleteDirectory(stagingDir);
            if (Directory.Exists(destinationDir))
                TryDeleteDirectory(backupDir);
        }
    }

    private async Task<bool> TryRecoverFromBackupAsync(
        string destinationDir,
        string parentDir,
        string dirHashPrefix,
        CancellationToken cancellationToken)
    {
        if (await HasVerifiedRequiredFilesAsync(destinationDir, cancellationToken).ConfigureAwait(false))
            return true;

        string[] candidates;
        try
        {
            candidates = Directory.EnumerateDirectories(parentDir, $"{BackupDirPrefix}*")
                .Where(dir => IsOwnedTempDir(dir, BackupDirPrefix, destinationDir, dirHashPrefix))
                .OrderByDescending(GetLastWriteTimeUtcSafe)
                .ThenByDescending(static dir => dir, StringComparer.Ordinal)
                .ToArray();
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }

        foreach (var candidate in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            bool verified;
            try
            {
                verified = await HasVerifiedRequiredFilesAsync(candidate, cancellationToken).ConfigureAwait(false);
            }
            catch (IOException)
            {
                continue;
            }
            catch (UnauthorizedAccessException)
            {
                continue;
            }

            if (!verified)
                continue;

            string? displacedDir = null;
            try
            {
                if (Directory.Exists(destinationDir))
                {
                    displacedDir = Path.Combine(parentDir, $"{StagingDirPrefix}{dirHashPrefix}-{Guid.NewGuid():N}");
                    Directory.Move(destinationDir, displacedDir);
                }

                Directory.Move(candidate, destinationDir);
                _logger?.LogInformation("Recovered NDLOCR-Lite v2 models to '{0}' from backup '{1}'.", destinationDir, candidate);
                if (displacedDir is not null)
                    TryDeleteDirectory(displacedDir);
                return true;
            }
            catch (IOException)
            {
                RestoreDisplacedDirectory(displacedDir, destinationDir);
            }
            catch (UnauthorizedAccessException)
            {
                RestoreDisplacedDirectory(displacedDir, destinationDir);
            }
        }

        return false;
    }

    private static void RestoreDisplacedDirectory(string? displacedDir, string destinationDir)
    {
        if (displacedDir is null || !Directory.Exists(displacedDir) || Directory.Exists(destinationDir))
            return;
        try { Directory.Move(displacedDir, destinationDir); }
        catch (IOException) { /* Best-effort rollback. */ }
        catch (UnauthorizedAccessException) { /* Best-effort rollback. */ }
    }

    // Strict allowlist cleanup: only sweeps temp dirs carrying this destination's 16-hex hash prefix
    // (plus legacy unhashed 32-hex GUID dirs solely for the default 'ndlocr-lite' directory name).
    // Never touches destinationDir itself, non-GUID sibling directories, or another target's hashed dirs.
    private static void SweepOrphanedTempDirectories(string parentDir, string destinationDir, string dirHashPrefix)
    {
        if (!Directory.Exists(parentDir))
            return;

        foreach (var prefix in TempDirPrefixes)
        {
            IEnumerable<string> matches;
            try
            {
                matches = Directory.EnumerateDirectories(parentDir, $"{prefix}*").ToArray();
            }
            catch (IOException)
            {
                continue;
            }
            catch (UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var dir in matches)
            {
                if (!IsOwnedTempDir(dir, prefix, destinationDir, dirHashPrefix))
                    continue;
                TryDeleteDirectory(dir);
            }
        }
    }

    private static bool IsOwnedTempDir(string dirPath, string prefix, string destinationDir, string ourDirHashPrefix)
    {
        var normalizedDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dirPath));
        if (string.Equals(normalizedDir, destinationDir, StringComparison.OrdinalIgnoreCase))
            return false;

        var dirName = Path.GetFileName(normalizedDir);
        if (!dirName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            return false;

        var suffix = dirName.AsSpan(prefix.Length);
        // Current temp directory format: <16-hex-target-hash>-<32-hex-guid>
        if (suffix.Length == 16 + 1 + 32 && suffix[16] == '-'
            && IsHex(suffix[..16]) && IsHex(suffix[17..]))
        {
            return suffix[..16].Equals(ourDirHashPrefix.AsSpan(), StringComparison.OrdinalIgnoreCase);
        }

        // Legacy unhashed temp directory format (<32-hex-guid>) is scoped strictly to the default install dir name.
        if (suffix.Length == 32 && IsHex(suffix))
        {
            return string.Equals(
                Path.GetFileName(destinationDir),
                DefaultInstallDirectoryName,
                StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }

    private static bool IsHex(ReadOnlySpan<char> value)
    {
        foreach (var ch in value)
        {
            if (!Uri.IsHexDigit(ch))
                return false;
        }
        return true;
    }

    private static DateTime GetLastWriteTimeUtcSafe(string path)
    {
        try { return Directory.GetLastWriteTimeUtc(path); }
        catch (IOException) { return DateTime.MinValue; }
        catch (UnauthorizedAccessException) { return DateTime.MinValue; }
    }

    private static string ComputeDirectoryHashPrefix(string destinationDir)
    {
        var normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destinationDir)).ToUpperInvariant();
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(normalized));
        return Convert.ToHexString(hash)[..16];
    }

    private static string BuildMutexName(string dirHashPrefix)
        => $@"Local\KotobaSenpai.NdlocrLite.Install.{dirHashPrefix}";

    private static string ResolveInstallDirectory(string? targetDirectory)
    {
        if (!string.IsNullOrWhiteSpace(targetDirectory))
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(targetDirectory));

        var overrideDir = Environment.GetEnvironmentVariable(NdlocrLiteModelAssets.ModelDirEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(overrideDir))
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(overrideDir));

        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(NdlocrLiteModelAssets.UserInstallDirectory));
    }

    private bool HasRequiredFiles(string directory)
        => Directory.Exists(directory)
            && _requiredAssets.All(asset => File.Exists(Path.Combine(directory, asset.FileName)));

    private async Task<bool> HasVerifiedRequiredFilesAsync(string directory, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!Directory.Exists(directory))
            return false;

        foreach (var asset in _requiredAssets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var path = Path.Combine(directory, asset.FileName);
            if (!File.Exists(path) || !await MatchesSha256Async(path, asset.Sha256, cancellationToken).ConfigureAwait(false))
                return false;
        }

        return true;
    }

    private static void PreserveOptionalAssets(string sourceDir, string stagingDir)
    {
        foreach (var optional in NdlocrLiteModelAssets.OptionalAssets)
        {
            var sourcePath = Path.Combine(sourceDir, optional.FileName);
            if (File.Exists(sourcePath))
                File.Copy(sourcePath, Path.Combine(stagingDir, optional.FileName), overwrite: true);
        }
    }

    private async Task DownloadFileAsync(
        NdlocrLiteModelAsset asset,
        string destinationPath,
        double sliceStart,
        double sliceWidth,
        IProgress<NdlocrLiteInstallProgress>? progress,
        CancellationToken cancellationToken)
    {
        using var response = await _httpClient!.GetAsync(asset.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        var totalBytes = response.Content.Headers.ContentLength;
        if (totalBytes is long declaredLength && declaredLength > asset.MaxBytes)
            throw new InvalidDataException($"Download for '{asset.FileName}' exceeds maximum allowed size ({declaredLength} > {asset.MaxBytes} bytes).");

        await using var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using var output = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);

        var buffer = new byte[81920];
        long readTotal = 0;
        while (true)
        {
            var read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read == 0)
                break;

            readTotal += read;
            if (readTotal > asset.MaxBytes)
                throw new InvalidDataException($"Download for '{asset.FileName}' exceeded maximum allowed size ({asset.MaxBytes} bytes).");

            await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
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

    private static async Task<bool> MatchesSha256Async(string filePath, string expectedHex, CancellationToken cancellationToken)
    {
        var actualHex = await ComputeSha256HexAsync(filePath, cancellationToken).ConfigureAwait(false);
        return string.Equals(actualHex, expectedHex, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task VerifySha256Async(string filePath, string expectedHex, string label, CancellationToken cancellationToken)
    {
        var actualHex = await ComputeSha256HexAsync(filePath, cancellationToken).ConfigureAwait(false);
        if (!string.Equals(actualHex, expectedHex, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"SHA-256 mismatch for '{label}' (got {actualHex}, expected {expectedHex}).");
    }

    private static async Task<string> ComputeSha256HexAsync(string filePath, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        var hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        return Convert.ToHexString(hash);
    }

    private sealed class SynchronousProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }

    private static NdlocrLiteInstallProgress MapProgress(AssetInstallProgress progress)
    {
        var (stage, fallbackPercent) = progress.Stage switch
        {
            AssetInstallStage.Probing => (NdlocrLiteInstallStage.Downloading, 0.0),
            AssetInstallStage.Downloading => (NdlocrLiteInstallStage.Downloading, 0.0),
            AssetInstallStage.Verifying => (NdlocrLiteInstallStage.Verifying, 90.0),
            AssetInstallStage.Extracting => (NdlocrLiteInstallStage.Installing, 95.0),
            AssetInstallStage.Installing => (NdlocrLiteInstallStage.Installing, 97.0),
            AssetInstallStage.Completed => (NdlocrLiteInstallStage.Completed, 100.0),
            _ => (NdlocrLiteInstallStage.Downloading, 0.0),
        };

        double? percent = fallbackPercent;
        if (progress.Stage == AssetInstallStage.Downloading)
        {
            percent = progress.TotalBytes is > 0
                ? 90.0 * Math.Clamp((double)progress.BytesReceived / progress.TotalBytes.Value, 0.0, 1.0)
                : null;
        }

        return new NdlocrLiteInstallProgress(stage, percent);
    }

    private static void TryDeleteDirectory(string path)
    {
        if (!Directory.Exists(path))
            return;
        try { Directory.Delete(path, recursive: true); }
        catch (IOException) { /* Best-effort cleanup; ignore locked/active directories. */ }
        catch (UnauthorizedAccessException) { /* Best-effort cleanup; ignore restricted directories. */ }
    }
}
