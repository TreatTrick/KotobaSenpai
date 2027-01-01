using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using KotobaSenpai.Core.Assets;
using KotobaSenpai.Core.Errors;

namespace KotobaSenpai.Platform.Windows.Assets;

/// <summary>Result produced after downloading, SHA-256 verifying, and extracting an asset package archive.</summary>
public sealed record DownloadedAssetPackage(
    string StagingDirectoryPath,
    string Sha256Hex,
    long SizeBytes,
    string ActiveSource);

/// <summary>Downloads and safely extracts an asset package archive into a staging directory.</summary>
internal interface IAssetPackageDownloader
{
    Task<DownloadedAssetPackage> DownloadAndExtractAsync(
        AssetPackageDefinition definition,
        AssetPackageRelease release,
        IProgress<AssetInstallProgress>? progress = null,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Dual-source asset downloader implementing concurrent HEAD mirror probing with culture-weighted
/// tie-breaking, automatic mirror failover, HTTP Range resumable downloads, byte limits,
/// streaming SHA-256 verification, and Zip-Slip-safe archive extraction.
/// </summary>
public sealed class DualSourceAssetDownloader : IAssetPackageDownloader
{
    private const int DownloadBufferSize = 64 * 1024;
    private const int UnixFileTypeMask = 0xF000;
    private const int UnixSymbolicLinkType = 0xA000;

    private static readonly TimeSpan DefaultProbeTimeout = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan DefaultTieBreakerWindow = TimeSpan.FromMilliseconds(150);

    private readonly HttpClient _httpClient;
    private readonly string _downloadsDirectory;
    private readonly string _stagingRootDirectory;
    private readonly TimeSpan _probeTimeout;
    private readonly TimeSpan _tieBreakerWindow;
    private readonly CultureInfo? _cultureOverride;

    public DualSourceAssetDownloader(
        HttpClient httpClient,
        string packagesRootDirectory)
        : this(httpClient, packagesRootDirectory, probeTimeout: null, tieBreakerWindow: null, cultureOverride: null)
    {
    }

    internal DualSourceAssetDownloader(
        HttpClient httpClient,
        string packagesRootDirectory,
        TimeSpan? probeTimeout = null,
        TimeSpan? tieBreakerWindow = null,
        CultureInfo? cultureOverride = null)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        ArgumentException.ThrowIfNullOrWhiteSpace(packagesRootDirectory);
        var root = Path.GetFullPath(packagesRootDirectory);
        _downloadsDirectory = Path.Combine(root, ".downloads");
        _stagingRootDirectory = Path.Combine(root, ".staging");
        _probeTimeout = probeTimeout ?? DefaultProbeTimeout;
        _tieBreakerWindow = tieBreakerWindow ?? DefaultTieBreakerWindow;
        _cultureOverride = cultureOverride;
    }

    /// <summary>Probes candidate mirror URLs concurrently and returns them ordered by preference and latency.</summary>
    internal async Task<IReadOnlyList<Uri>> OrderMirrorsAsync(
        IReadOnlyList<string> candidateUrls,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(candidateUrls);

        var validUris = new List<Uri>();
        foreach (var url in candidateUrls)
        {
            if (AssetCatalogDefaults.IsAllowedUrl(url, out var uri) && uri is not null)
                validUris.Add(uri);
        }

        if (validUris.Count <= 1)
            return validUris;

        using var probeCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var remaining = validUris
            .Select((uri, index) => (
                Index: index,
                IsPreferred: AssetCatalogDefaults.IsPreferredHost(uri, _cultureOverride),
                Task: ProbeMirrorAsync(uri, index, probeCts.Token)))
            .ToList();

        var results = new List<MirrorProbeResult>(validUris.Count);
        MirrorProbeResult? firstSuccess = null;

        while (remaining.Count > 0)
        {
            var finished = await Task.WhenAny(remaining.Select(r => r.Task)).ConfigureAwait(false);
            var finishedIndex = remaining.FindIndex(r => ReferenceEquals(r.Task, finished));
            remaining.RemoveAt(finishedIndex);
            var probe = await finished.ConfigureAwait(false);
            results.Add(probe);

            if (probe.Succeeded && firstSuccess is null)
            {
                firstSuccess = probe;
                if (probe.IsPreferredHost)
                    break;

                // Wait briefly only when a preferred-culture mirror probe is still in flight.
                if (!remaining.Any(r => r.IsPreferred))
                    break;

                using var delayCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                var waitTask = Task.Delay(_tieBreakerWindow, delayCts.Token);
                while (remaining.Count > 0)
                {
                    var waitList = remaining.Select(r => (Task)r.Task).Append(waitTask).ToList();
                    var completed = await Task.WhenAny(waitList).ConfigureAwait(false);
                    if (ReferenceEquals(completed, waitTask))
                        break;

                    var extraTask = (Task<MirrorProbeResult>)completed;
                    var extraIndex = remaining.FindIndex(r => ReferenceEquals(r.Task, extraTask));
                    remaining.RemoveAt(extraIndex);
                    var extraProbe = await extraTask.ConfigureAwait(false);
                    results.Add(extraProbe);
                    if (extraProbe.Succeeded && extraProbe.IsPreferredHost)
                    {
                        await delayCts.CancelAsync().ConfigureAwait(false);
                        break;
                    }
                }
                break;
            }
        }

        await probeCts.CancelAsync().ConfigureAwait(false);
        foreach (var unfinished in remaining)
        {
            try
            {
                await unfinished.Task.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }

        var succeeded = results
            .Where(r => r.Succeeded)
            .OrderBy(r => GetEffectiveScore(r, firstSuccess))
            .ThenBy(r => r.IsPreferredHost ? 0 : 1)
            .ThenBy(r => r.Elapsed)
            .Select(r => r.Uri)
            .ToList();

        var probedSuccessSet = succeeded.ToHashSet();
        var fallback = validUris
            .Where(u => !probedSuccessSet.Contains(u))
            .OrderBy(u => AssetCatalogDefaults.IsPreferredHost(u, _cultureOverride) ? 0 : 1);

        succeeded.AddRange(fallback);
        return succeeded;
    }

    private long GetEffectiveScore(MirrorProbeResult result, MirrorProbeResult? firstSuccess)
    {
        if (firstSuccess is not null
            && result.IsPreferredHost
            && result.Elapsed - firstSuccess.Elapsed <= _tieBreakerWindow)
        {
            return 0;
        }
        return result.Elapsed.Ticks + 1;
    }

    private async Task<MirrorProbeResult> ProbeMirrorAsync(Uri uri, int index, CancellationToken cancellationToken)
    {
        var isPreferred = AssetCatalogDefaults.IsPreferredHost(uri, _cultureOverride);
        var stopwatch = Stopwatch.StartNew();
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(_probeTimeout);

            using var request = new HttpRequestMessage(HttpMethod.Head, uri);
            if (_httpClient.DefaultRequestHeaders.UserAgent.Count == 0)
                request.Headers.UserAgent.Add(AssetCatalogDefaults.DefaultUserAgent);
            using var response = await _httpClient.SendAsync(
                request, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token).ConfigureAwait(false);
            stopwatch.Stop();
            return new MirrorProbeResult(uri, index, isPreferred, response.IsSuccessStatusCode, stopwatch.Elapsed);
        }
        catch (Exception)
        {
            stopwatch.Stop();
            return new MirrorProbeResult(uri, index, isPreferred, false, stopwatch.Elapsed);
        }
    }

    public Task<DownloadedAssetPackage> DownloadAndExtractAsync(
        AssetPackageDefinition definition,
        AssetPackageRelease release,
        IProgress<AssetInstallProgress>? progress = null,
        CancellationToken cancellationToken = default)
        => DownloadAndExtractCoreAsync(definition, release, progress, cancellationToken);

    internal async Task<DownloadedAssetPackage> DownloadAndExtractCoreAsync(
        AssetPackageDefinition definition,
        AssetPackageRelease release,
        IProgress<AssetInstallProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(release);

        var expectedHashBytes = ParseSha256Hex(release.Sha256);
        Directory.CreateDirectory(_downloadsDirectory);
        Directory.CreateDirectory(_stagingRootDirectory);

        progress?.Report(new AssetInstallProgress(
            definition.Id, AssetInstallStage.Probing, 0, release.SizeBytes > 0 ? release.SizeBytes : null));

        var orderedMirrors = await OrderMirrorsAsync(release.Urls, cancellationToken).ConfigureAwait(false);
        if (orderedMirrors.Count == 0)
        {
            throw new AssetException(
                ErrorCodes.AssetDownloadFailed,
                $"No valid HTTPS download URLs are available for package '{definition.Id}'.");
        }

        var partialFileName = $"{SanitizeSegment(definition.Id)}-{SanitizeSegment(release.Version)}.partial";
        var partialPath = Path.Combine(_downloadsDirectory, partialFileName);
        Exception? lastError = null;
        var lastErrorCode = ErrorCodes.AssetDownloadFailed;

        foreach (var mirrorUri in orderedMirrors)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var activeSource = mirrorUri.Host;
            for (var attempt = 0; attempt < 2; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    var (fileSize, resumedFromPartial) = await DownloadWithResumeAsync(
                        definition, release, mirrorUri, partialPath, progress, cancellationToken).ConfigureAwait(false);

                    progress?.Report(new AssetInstallProgress(
                        definition.Id, AssetInstallStage.Verifying, fileSize, fileSize, activeSource));

                    var actualHashBytes = await ComputeFileSha256Async(partialPath, cancellationToken).ConfigureAwait(false);
                    if (!CryptographicOperations.FixedTimeEquals(expectedHashBytes, actualHashBytes))
                    {
                        TryDeleteFile(partialPath);
                        if (resumedFromPartial && attempt == 0)
                        {
                            // A pre-existing or cross-mirror partial may have been corrupt; retry cleanly from byte 0.
                            continue;
                        }

                        throw new AssetException(
                            ErrorCodes.AssetVerificationFailed,
                            $"SHA-256 mismatch for package '{definition.Id}' ({release.Version}) downloaded from '{activeSource}'.");
                    }

                    var actualHashHex = Convert.ToHexStringLower(actualHashBytes);
                    var stagingDir = Path.Combine(
                        _stagingRootDirectory,
                        $"{SanitizeSegment(definition.Id)}-{SanitizeSegment(release.Version)}-{Guid.NewGuid():N}");

                    progress?.Report(new AssetInstallProgress(
                        definition.Id, AssetInstallStage.Extracting, fileSize, fileSize, activeSource));

                    try
                    {
                        ExtractArchiveSafely(
                            partialPath,
                            stagingDir,
                            definition,
                            requireAllRequiredFilesAtRoot: true,
                            cancellationToken: cancellationToken);
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        TryDeleteDirectory(stagingDir);
                        throw;
                    }
                    catch (AssetException)
                    {
                        TryDeleteDirectory(stagingDir);
                        TryDeleteFile(partialPath);
                        throw;
                    }
                    catch (Exception exception)
                    {
                        TryDeleteDirectory(stagingDir);
                        TryDeleteFile(partialPath);
                        throw new AssetException(
                            ErrorCodes.AssetVerificationFailed,
                            $"Failed to extract archive for package '{definition.Id}' ({release.Version}).",
                            exception);
                    }

                    TryDeleteFile(partialPath);
                    return new DownloadedAssetPackage(stagingDir, actualHashHex, fileSize, activeSource);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (AssetException exception)
                {
                    lastError = exception;
                    lastErrorCode = exception.ErrorCode;
                    break;
                }
                catch (Exception exception)
                {
                    lastError = exception;
                    lastErrorCode = ErrorCodes.AssetDownloadFailed;
                    break;
                }
            }
        }

        throw new AssetException(
            lastErrorCode,
            $"All download mirrors failed for package '{definition.Id}' ({release.Version}).",
            lastError);
    }

    private async Task<(long FileSize, bool ResumedFromPartial)> DownloadWithResumeAsync(
        AssetPackageDefinition definition,
        AssetPackageRelease release,
        Uri mirrorUri,
        string partialPath,
        IProgress<AssetInstallProgress>? progress,
        CancellationToken cancellationToken)
    {
        var maxBytes = definition.MaxBytes;
        var activeSource = mirrorUri.Host;

        for (var attempt = 0; attempt < 2; attempt++)
        {
            long existingBytes = 0;
            if (File.Exists(partialPath))
            {
                existingBytes = new FileInfo(partialPath).Length;
                if (existingBytes > maxBytes)
                {
                    TryDeleteFile(partialPath);
                    existingBytes = 0;
                }
            }

            using var request = new HttpRequestMessage(HttpMethod.Get, mirrorUri);
            if (_httpClient.DefaultRequestHeaders.UserAgent.Count == 0)
                request.Headers.UserAgent.Add(AssetCatalogDefaults.DefaultUserAgent);
            if (existingBytes > 0)
                request.Headers.Range = new RangeHeaderValue(existingBytes, null);

            using var response = await _httpClient.SendAsync(
                request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);

            if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
            {
                var contentRange = response.Content.Headers.ContentRange;
                if (existingBytes > 0 && contentRange?.Length is long totalLen && totalLen == existingBytes)
                    return (existingBytes, true);
                if (existingBytes > 0 && release.SizeBytes > 0 && existingBytes == release.SizeBytes)
                    return (existingBytes, true);

                TryDeleteFile(partialPath);
                continue;
            }

            response.EnsureSuccessStatusCode();

            var isPartial = response.StatusCode == HttpStatusCode.PartialContent;
            long startOffset = 0;
            long? totalExpectedBytes = release.SizeBytes > 0 ? release.SizeBytes : null;

            if (isPartial)
            {
                var contentRange = response.Content.Headers.ContentRange;
                if (existingBytes == 0
                    || contentRange is null
                    || !string.Equals(contentRange.Unit, "bytes", StringComparison.OrdinalIgnoreCase)
                    || contentRange.From != existingBytes
                    || (contentRange.To is long rangeEnd && rangeEnd < existingBytes))
                {
                    // Server sent an unexpected or mismatched 206 range; restart cleanly from zero.
                    TryDeleteFile(partialPath);
                    continue;
                }
                startOffset = existingBytes;
                if (contentRange.Length is long rangeTotal)
                    totalExpectedBytes = rangeTotal;
            }
            else if (response.Content.Headers.ContentLength is long contentLength)
            {
                totalExpectedBytes = contentLength;
            }

            if (totalExpectedBytes is long knownTotal && knownTotal > maxBytes)
            {
                TryDeleteFile(partialPath);
                throw new AssetException(
                    ErrorCodes.AssetVerificationFailed,
                    $"Package '{definition.Id}' exceeds maximum allowed size of {maxBytes} bytes.");
            }

            await using var remoteStream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            var mode = isPartial ? FileMode.Append : FileMode.Create;
            await using var fileStream = new FileStream(
                partialPath, mode, FileAccess.Write, FileShare.None, DownloadBufferSize, useAsync: true);

            var buffer = new byte[DownloadBufferSize];
            var totalReceived = startOffset;
            progress?.Report(new AssetInstallProgress(
                definition.Id, AssetInstallStage.Downloading, totalReceived, totalExpectedBytes, activeSource));

            while (true)
            {
                var read = await remoteStream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                if (read == 0)
                    break;

                if (totalReceived + read > maxBytes)
                {
                    fileStream.Close();
                    TryDeleteFile(partialPath);
                    throw new AssetException(
                        ErrorCodes.AssetVerificationFailed,
                        $"Package '{definition.Id}' download exceeded maximum allowed size of {maxBytes} bytes.");
                }

                await fileStream.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                totalReceived += read;
                progress?.Report(new AssetInstallProgress(
                    definition.Id, AssetInstallStage.Downloading, totalReceived, totalExpectedBytes, activeSource));
            }

            return (totalReceived, isPartial);
        }

        throw new AssetException(
            ErrorCodes.AssetDownloadFailed,
            $"Could not negotiate a valid download range from '{mirrorUri.Host}' for package '{definition.Id}'.");
    }

    internal static void ExtractArchiveSafely(
        string archivePath,
        string stagingDirectory,
        AssetPackageDefinition definition,
        bool requireAllRequiredFilesAtRoot = true,
        CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(stagingDirectory);
        var normalizedRoot = Path.GetFullPath(stagingDirectory)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var rootPrefix = normalizedRoot + Path.DirectorySeparatorChar;
        var maxExtractedBytes = Math.Max(definition.MaxBytes * 4L, definition.MaxBytes);
        long totalExtractedBytes = 0;
        var seenFilePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        using var archive = ZipFile.OpenRead(archivePath);
        foreach (var entry in archive.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ValidateZipEntrySafety(entry);

            var relative = entry.FullName.Replace('/', Path.DirectorySeparatorChar);
            var targetPath = Path.GetFullPath(Path.Combine(normalizedRoot, relative));

            var isDirectoryEntry = entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\');
            if (isDirectoryEntry)
            {
                var trimmedDir = targetPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (!trimmedDir.Equals(normalizedRoot, StringComparison.OrdinalIgnoreCase)
                    && !trimmedDir.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    throw new AssetException(
                        ErrorCodes.AssetVerificationFailed,
                        $"Archive entry '{entry.FullName}' escapes the staging directory.");
                }

                Directory.CreateDirectory(targetPath);
                continue;
            }

            if (!targetPath.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
            {
                throw new AssetException(
                    ErrorCodes.AssetVerificationFailed,
                    $"Archive entry '{entry.FullName}' escapes the staging directory.");
            }

            if (!seenFilePaths.Add(targetPath))
            {
                throw new AssetException(
                    ErrorCodes.AssetVerificationFailed,
                    $"Archive contains duplicate path entry '{entry.FullName}'.");
            }

            var parentDir = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrEmpty(parentDir))
                Directory.CreateDirectory(parentDir);

            using var entryStream = entry.Open();
            using var outputStream = new FileStream(
                targetPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, DownloadBufferSize);

            var buffer = new byte[DownloadBufferSize];
            int read;
            while ((read = entryStream.Read(buffer, 0, buffer.Length)) > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                totalExtractedBytes += read;
                if (totalExtractedBytes > maxExtractedBytes)
                {
                    throw new AssetException(
                        ErrorCodes.AssetVerificationFailed,
                        $"Extracted contents of package '{definition.Id}' exceed maximum allowed size of {maxExtractedBytes} bytes.");
                }
                outputStream.Write(buffer, 0, read);
            }
        }

        if (requireAllRequiredFilesAtRoot)
        {
            foreach (var requiredFile in definition.RequiredFiles)
            {
                var requiredPath = Path.Combine(normalizedRoot, requiredFile.Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(requiredPath))
                {
                    throw new AssetException(
                        ErrorCodes.AssetVerificationFailed,
                        $"Extracted archive for package '{definition.Id}' is missing required file '{requiredFile}'.");
                }
            }
        }
    }

    private static void ValidateZipEntrySafety(ZipArchiveEntry entry)
    {
        var name = entry.FullName;
        if (string.IsNullOrEmpty(name) || name.Contains('\0', StringComparison.Ordinal))
        {
            throw new AssetException(
                ErrorCodes.AssetVerificationFailed,
                "Archive contains an empty or invalid entry path.");
        }

        if (name.StartsWith('/') || name.StartsWith('\\') || Path.IsPathRooted(name))
        {
            throw new AssetException(
                ErrorCodes.AssetVerificationFailed,
                $"Archive contains an absolute path entry '{name}'.");
        }

        // Reject drive letters and NTFS Alternate Data Streams (any colon anywhere in the path).
        if (name.Contains(':', StringComparison.Ordinal))
        {
            throw new AssetException(
                ErrorCodes.AssetVerificationFailed,
                $"Archive entry '{name}' contains a disallowed colon character.");
        }

        var isDirectoryEntry = name.EndsWith('/') || name.EndsWith('\\');
        var trimmed = isDirectoryEntry ? name.TrimEnd('/', '\\') : name;
        if (trimmed.Length == 0 && isDirectoryEntry)
            return;

        var invalidFileNameChars = Path.GetInvalidFileNameChars();
        var segments = trimmed.Split(['/', '\\']);
        foreach (var segment in segments)
        {
            if (segment.Length == 0)
            {
                throw new AssetException(
                    ErrorCodes.AssetVerificationFailed,
                    $"Archive entry '{name}' contains an empty path segment.");
            }

            if (segment.IndexOfAny(invalidFileNameChars) >= 0)
            {
                throw new AssetException(
                    ErrorCodes.AssetVerificationFailed,
                    $"Archive entry '{name}' contains invalid filename characters.");
            }

            if (char.IsWhiteSpace(segment[0]) || char.IsWhiteSpace(segment[^1]) || segment.EndsWith('.'))
            {
                throw new AssetException(
                    ErrorCodes.AssetVerificationFailed,
                    $"Archive entry '{name}' contains a trailing dot or leading/trailing whitespace segment.");
            }

            var normalizedSegment = segment.TrimEnd('.', ' ');
            if (normalizedSegment.Length == 0 || normalizedSegment is "." or "..")
            {
                throw new AssetException(
                    ErrorCodes.AssetVerificationFailed,
                    $"Archive entry '{name}' contains a parent-directory or dot traversal segment.");
            }
        }

        // Reject Windows reparse points and Unix symbolic links.
        if ((entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0)
        {
            throw new AssetException(
                ErrorCodes.AssetVerificationFailed,
                $"Archive entry '{name}' is marked as a reparse point or symbolic link.");
        }

        var unixMode = (entry.ExternalAttributes >> 16) & UnixFileTypeMask;
        if (unixMode == UnixSymbolicLinkType)
        {
            throw new AssetException(
                ErrorCodes.AssetVerificationFailed,
                $"Archive entry '{name}' is a symbolic link and cannot be extracted.");
        }
    }

    private static byte[] ParseSha256Hex(string sha256)
    {
        if (string.IsNullOrWhiteSpace(sha256) || sha256.Length != 64)
        {
            throw new AssetException(
                ErrorCodes.AssetVerificationFailed,
                "Expected a 64-character hexadecimal SHA-256 digest in catalog release metadata.");
        }

        try
        {
            return Convert.FromHexString(sha256);
        }
        catch (FormatException exception)
        {
            throw new AssetException(
                ErrorCodes.AssetVerificationFailed,
                "Catalog release SHA-256 digest is not valid hexadecimal.",
                exception);
        }
    }

    private static async Task<byte[]> ComputeFileSha256Async(string filePath, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(
            filePath, FileMode.Open, FileAccess.Read, FileShare.Read, DownloadBufferSize, useAsync: true);
        return await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
    }

    private static string SanitizeSegment(string value)
    {
        var invalid = Path.GetInvalidFileNameChars().ToHashSet();
        var chars = value.Select(c => invalid.Contains(c) ? '_' : c).ToArray();
        return new string(chars);
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private sealed record MirrorProbeResult(
        Uri Uri,
        int Index,
        bool IsPreferredHost,
        bool Succeeded,
        TimeSpan Elapsed);
}
