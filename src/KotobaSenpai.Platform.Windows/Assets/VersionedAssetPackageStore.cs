using System.Text.Json;
using KotobaSenpai.Core.Assets;
using KotobaSenpai.Core.Errors;

namespace KotobaSenpai.Platform.Windows.Assets;

/// <summary>
/// Manages versioned asset package directories (<c>&lt;root&gt;\&lt;packageId&gt;\&lt;version&gt;\</c>),
/// atomic <c>current.json</c> pointer swaps guarded by a named mutex, and startup garbage collection.
/// </summary>
public sealed class VersionedAssetPackageStore : IAssetPackageStore
{
    public const string DefaultMutexName = @"Local\KotobaSenpai.Assets.Store";
    public const string CurrentPointerFileName = "current.json";
    public const string InstalledMetadataFileName = "installed.json";
    public const string PackageStateFileName = ".package-state.json";

    private readonly string _rootDirectory;
    private readonly string _mutexName;

    public VersionedAssetPackageStore()
        : this(ResolveDefaultRootDirectory(), DefaultMutexName)
    {
    }

    public VersionedAssetPackageStore(string rootDirectory)
        : this(rootDirectory, DefaultMutexName)
    {
    }

    internal VersionedAssetPackageStore(string rootDirectory, string mutexName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(mutexName);
        _rootDirectory = Path.GetFullPath(rootDirectory);
        _mutexName = mutexName;
    }

    public string RootDirectory => _rootDirectory;

    public static string ResolveDefaultRootDirectory()
    {
        var envOverride = Environment.GetEnvironmentVariable(AssetCatalogDefaults.PackagesDirEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(envOverride))
            return Path.GetFullPath(envOverride);

        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "KotobaSenpai",
            "Packages");
    }

    public InstalledAssetPackage? GetInstalled(string packageId)
    {
        ValidateSegment(packageId, nameof(packageId));
        return ReadActivePackageUnlocked(packageId);
    }

    public IReadOnlyDictionary<string, InstalledAssetPackage> GetAllInstalled()
    {
        var result = new Dictionary<string, InstalledAssetPackage>(StringComparer.Ordinal);
        if (!Directory.Exists(_rootDirectory))
            return result;

        foreach (var packageDir in Directory.EnumerateDirectories(_rootDirectory))
        {
            var id = Path.GetFileName(packageDir);
            if (IsReservedRootDirectoryName(id))
                continue;

            var installed = ReadActivePackageUnlocked(id);
            if (installed is not null)
                result[id] = installed;
        }

        return result;
    }

    public string? ResolveActiveDirectory(string packageId) => GetInstalled(packageId)?.DirectoryPath;

    public void CommitStagedPackage(
        string packageId,
        int formatVersion,
        string version,
        string sha256,
        long sizeBytes,
        string stagingDirectoryPath)
    {
        ValidateSegment(packageId, nameof(packageId));
        ValidateSegment(version, nameof(version));
        ArgumentException.ThrowIfNullOrWhiteSpace(stagingDirectoryPath);

        var normalizedStaging = Path.GetFullPath(stagingDirectoryPath);
        if (!Directory.Exists(normalizedStaging))
        {
            throw new AssetException(
                ErrorCodes.AssetInstallFailed,
                $"Staging directory '{normalizedStaging}' does not exist.");
        }

        WithMutex(() =>
        {
            string? displacedDir = null;
            string? targetDir = null;
            try
            {
                var packageRoot = CombineStrictChild(_rootDirectory, packageId);
                Directory.CreateDirectory(packageRoot);

                targetDir = CombineStrictChild(packageRoot, version);
                var installedAt = DateTimeOffset.UtcNow;
                var pointer = new PackagePointer(
                    packageId,
                    formatVersion,
                    version,
                    sha256,
                    sizeBytes,
                    installedAt);

                var metadataJson = JsonSerializer.SerializeToUtf8Bytes(pointer, AssetCatalogDefaults.JsonOptions);
                WriteFileAtomically(Path.Combine(normalizedStaging, InstalledMetadataFileName), metadataJson);

                if (Directory.Exists(targetDir))
                {
                    displacedDir = Path.Combine(packageRoot, $".tmp-old-{Guid.NewGuid():N}");
                    Directory.Move(targetDir, displacedDir);
                }

                MoveDirectoryReplacingTarget(normalizedStaging, targetDir, packageRoot);
                WriteFileAtomically(Path.Combine(packageRoot, CurrentPointerFileName), metadataJson);
                UpdatePackageStateUnlocked(packageId, uninstalled: false, migrated: null);

                if (displacedDir is not null)
                    TryDeleteDirectory(displacedDir);
            }
            catch (AssetException)
            {
                TryRestoreDisplacedDirectory(displacedDir, targetDir);
                throw;
            }
            catch (Exception exception)
            {
                TryRestoreDisplacedDirectory(displacedDir, targetDir);
                throw new AssetException(
                    ErrorCodes.AssetInstallFailed,
                    $"Failed to commit asset package '{packageId}' version '{version}'.",
                    exception);
            }
        });
    }

    public void DeletePackage(string packageId)
    {
        ValidateSegment(packageId, nameof(packageId));
        WithMutex(() =>
        {
            var packageRoot = Path.Combine(_rootDirectory, packageId);
            if (Directory.Exists(packageRoot))
            {
                var pointerPath = Path.Combine(packageRoot, CurrentPointerFileName);
                TryDeleteFile(pointerPath);
                TryDeleteDirectory(packageRoot);
            }

            // Record an explicit uninstall so legacy fallback paths and startup migration do not resurrect the pack.
            UpdatePackageStateUnlocked(packageId, uninstalled: true, migrated: null);
        });
    }

    public bool HasBeenMigrated(string packageId)
    {
        ValidateSegment(packageId, nameof(packageId));
        var state = ReadPackageStateUnlocked();
        return state.TryGetValue(packageId, out var entry) && entry.Migrated;
    }

    public bool IsUninstalled(string packageId)
    {
        ValidateSegment(packageId, nameof(packageId));
        var state = ReadPackageStateUnlocked();
        return state.TryGetValue(packageId, out var entry) && entry.Uninstalled;
    }

    public void MarkMigrated(string packageId)
    {
        ValidateSegment(packageId, nameof(packageId));
        WithMutex(() => UpdatePackageStateUnlocked(packageId, uninstalled: null, migrated: true));
    }

    public int CleanupInactiveVersions()
    {
        var removedCount = 0;
        WithMutex(() =>
        {
            if (!Directory.Exists(_rootDirectory))
                return;

            foreach (var dir in Directory.EnumerateDirectories(_rootDirectory))
            {
                var name = Path.GetFileName(dir);
                if (string.Equals(name, ".staging", StringComparison.OrdinalIgnoreCase))
                {
                    foreach (var stagingChild in Directory.EnumerateDirectories(dir))
                    {
                        if (TryDeleteDirectory(stagingChild))
                            removedCount++;
                    }
                    continue;
                }

                if (string.Equals(name, ".downloads", StringComparison.OrdinalIgnoreCase))
                    continue;

                if (name.StartsWith(".tmp-", StringComparison.OrdinalIgnoreCase)
                    || name.StartsWith(".staging-", StringComparison.OrdinalIgnoreCase))
                {
                    if (TryDeleteDirectory(dir))
                        removedCount++;
                    continue;
                }

                if (IsReservedRootDirectoryName(name))
                    continue;

                var active = ReadActivePackageUnlocked(name);
                var activeVersion = active?.Version;

                foreach (var child in Directory.EnumerateDirectories(dir))
                {
                    var childName = Path.GetFileName(child);
                    if (activeVersion is not null
                        && string.Equals(childName, activeVersion, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (TryDeleteDirectory(child))
                        removedCount++;
                }
            }
        });
        return removedCount;
    }

    private InstalledAssetPackage? ReadActivePackageUnlocked(string packageId)
    {
        var packageRoot = CombineStrictChild(_rootDirectory, packageId);
        var pointerPath = Path.Combine(packageRoot, CurrentPointerFileName);
        if (!File.Exists(pointerPath))
            return null;

        PackagePointer? pointer;
        try
        {
            var bytes = ReadFileSharedBytes(pointerPath);
            pointer = JsonSerializer.Deserialize<PackagePointer>(bytes, AssetCatalogDefaults.JsonOptions);
        }
        catch (Exception)
        {
            return null;
        }

        if (pointer is null
            || pointer.FormatVersion <= 0
            || !string.Equals(pointer.Id, packageId, StringComparison.Ordinal)
            || !IsSafeSegment(pointer.Version))
        {
            return null;
        }

        var versionDir = CombineStrictChild(packageRoot, pointer.Version);
        if (!Directory.Exists(versionDir))
            return null;

        var metadataPath = Path.Combine(versionDir, InstalledMetadataFileName);
        if (!File.Exists(metadataPath))
            return null;

        PackagePointer? metadata;
        try
        {
            var metadataBytes = ReadFileSharedBytes(metadataPath);
            metadata = JsonSerializer.Deserialize<PackagePointer>(metadataBytes, AssetCatalogDefaults.JsonOptions);
        }
        catch (Exception)
        {
            return null;
        }

        if (metadata is null
            || metadata.FormatVersion != pointer.FormatVersion
            || !string.Equals(metadata.Id, packageId, StringComparison.Ordinal)
            || !string.Equals(metadata.Version, pointer.Version, StringComparison.Ordinal))
        {
            return null;
        }

        return new InstalledAssetPackage(
            Id: pointer.Id,
            FormatVersion: pointer.FormatVersion,
            Version: pointer.Version,
            Sha256: pointer.Sha256 ?? string.Empty,
            SizeBytes: pointer.SizeBytes,
            InstalledAtUtc: pointer.InstalledAtUtc,
            DirectoryPath: versionDir);
    }

    private static byte[] ReadFileSharedBytes(string path)
    {
        using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }

    private static void TryRestoreDisplacedDirectory(string? displacedDir, string? targetDir)
    {
        if (displacedDir is null || targetDir is null)
            return;
        try
        {
            if (Directory.Exists(displacedDir) && !Directory.Exists(targetDir))
                Directory.Move(displacedDir, targetDir);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private void WithMutex(Action action)
    {
        using var mutex = new Mutex(initiallyOwned: false, _mutexName);
        var acquired = false;
        try
        {
            try
            {
                acquired = mutex.WaitOne(TimeSpan.FromSeconds(30));
            }
            catch (AbandonedMutexException)
            {
                acquired = true;
            }

            if (!acquired)
                throw new AssetException(ErrorCodes.AssetInstallFailed, "Timed out waiting for the asset package store lock.");

            action();
        }
        finally
        {
            if (acquired)
                mutex.ReleaseMutex();
        }
    }

    private static void MoveDirectoryReplacingTarget(string sourceDir, string targetDir, string packageRoot)
    {
        var sourceRoot = Path.GetPathRoot(sourceDir);
        var targetRoot = Path.GetPathRoot(targetDir);

        if (string.Equals(sourceRoot, targetRoot, StringComparison.OrdinalIgnoreCase))
        {
            Directory.Move(sourceDir, targetDir);
            return;
        }

        var tempCopyDir = Path.Combine(packageRoot, $".tmp-copy-{Guid.NewGuid():N}");
        try
        {
            CopyDirectoryRecursive(sourceDir, tempCopyDir);
            Directory.Move(tempCopyDir, targetDir);
            TryDeleteDirectory(sourceDir);
        }
        catch
        {
            TryDeleteDirectory(tempCopyDir);
            throw;
        }
    }

    private static void CopyDirectoryRecursive(string sourceDir, string destinationDir)
    {
        var sourceInfo = new DirectoryInfo(sourceDir);
        if ((sourceInfo.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new AssetException(ErrorCodes.AssetVerificationFailed, $"Directory '{sourceDir}' is a reparse point.");

        Directory.CreateDirectory(destinationDir);
        foreach (var file in Directory.EnumerateFiles(sourceDir))
        {
            var attrs = File.GetAttributes(file);
            if ((attrs & FileAttributes.ReparsePoint) != 0)
                throw new AssetException(ErrorCodes.AssetVerificationFailed, $"File '{file}' is a reparse point.");

            var destFile = Path.Combine(destinationDir, Path.GetFileName(file));
            File.Copy(file, destFile, overwrite: true);
        }
        foreach (var subDir in Directory.EnumerateDirectories(sourceDir))
        {
            var destSubDir = Path.Combine(destinationDir, Path.GetFileName(subDir));
            CopyDirectoryRecursive(subDir, destSubDir);
        }
    }

    private static void WriteFileAtomically(string destinationPath, byte[] bytes)
    {
        var dir = Path.GetDirectoryName(destinationPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var tempPath = $"{destinationPath}.tmp-{Guid.NewGuid():N}";
        try
        {
            File.WriteAllBytes(tempPath, bytes);
            File.Move(tempPath, destinationPath, overwrite: true);
        }
        catch
        {
            TryDeleteFile(tempPath);
            throw;
        }
    }

    private static bool IsReservedRootDirectoryName(string name) =>
        name.StartsWith('.');

    private static bool IsSafeSegment(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return false;
        if (char.IsWhiteSpace(value[0]) || char.IsWhiteSpace(value[^1]))
            return false;
        if (value.StartsWith('.') || value.EndsWith('.'))
            return false;
        if (value.Contains(':', StringComparison.Ordinal))
            return false;
        if (value.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            return false;
        if (value.Contains(Path.DirectorySeparatorChar) || value.Contains(Path.AltDirectorySeparatorChar))
            return false;

        var trimmed = value.TrimEnd('.', ' ');
        return trimmed.Length > 0 && trimmed is not ("." or "..");
    }

    private static string CombineStrictChild(string parentDir, string segment)
    {
        var normalizedParent = Path.GetFullPath(parentDir)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var combined = Path.GetFullPath(Path.Combine(normalizedParent, segment))
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var actualParent = Path.GetDirectoryName(combined)
            ?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        if (!string.Equals(actualParent, normalizedParent, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"Path segment '{segment}' escapes '{parentDir}'.", nameof(segment));

        return combined;
    }

    private static void ValidateSegment(string value, string paramName)
    {
        if (!IsSafeSegment(value))
            throw new ArgumentException($"Invalid path segment '{value}'.", paramName);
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

    private static bool TryDeleteDirectory(string path)
    {
        try
        {
            if (!Directory.Exists(path))
                return false;
            Directory.Delete(path, recursive: true);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    private Dictionary<string, PackageStateEntry> ReadPackageStateUnlocked()
    {
        var statePath = Path.Combine(_rootDirectory, PackageStateFileName);
        if (!File.Exists(statePath))
            return new Dictionary<string, PackageStateEntry>(StringComparer.Ordinal);

        try
        {
            var bytes = ReadFileSharedBytes(statePath);
            var parsed = JsonSerializer.Deserialize<Dictionary<string, PackageStateEntry>>(bytes, AssetCatalogDefaults.JsonOptions);
            return parsed is null
                ? new Dictionary<string, PackageStateEntry>(StringComparer.Ordinal)
                : new Dictionary<string, PackageStateEntry>(parsed, StringComparer.Ordinal);
        }
        catch (Exception)
        {
            return new Dictionary<string, PackageStateEntry>(StringComparer.Ordinal);
        }
    }

    private void UpdatePackageStateUnlocked(string packageId, bool? uninstalled, bool? migrated)
    {
        var state = ReadPackageStateUnlocked();
        state.TryGetValue(packageId, out var existing);
        var next = new PackageStateEntry(
            Migrated: migrated ?? existing?.Migrated ?? false,
            Uninstalled: uninstalled ?? existing?.Uninstalled ?? false);

        if (existing == next)
            return;

        Directory.CreateDirectory(_rootDirectory);
        state[packageId] = next;
        var json = JsonSerializer.SerializeToUtf8Bytes(state, AssetCatalogDefaults.JsonOptions);
        WriteFileAtomically(Path.Combine(_rootDirectory, PackageStateFileName), json);
    }

    private sealed record PackagePointer(
        string Id,
        int FormatVersion,
        string Version,
        string? Sha256,
        long SizeBytes,
        DateTimeOffset InstalledAtUtc);

    private sealed record PackageStateEntry(
        bool Migrated,
        bool Uninstalled);
}
