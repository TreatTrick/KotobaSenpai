namespace KotobaSenpai.Core.Assets;

/// <summary>
/// Manages versioned on-disk asset package directories, atomic active-version pointers, and startup GC.
/// </summary>
public interface IAssetPackageStore
{
    string RootDirectory { get; }

    InstalledAssetPackage? GetInstalled(string packageId);

    IReadOnlyDictionary<string, InstalledAssetPackage> GetAllInstalled();

    string? ResolveActiveDirectory(string packageId);

    void CommitStagedPackage(
        string packageId,
        int formatVersion,
        string version,
        string sha256,
        long sizeBytes,
        string stagingDirectoryPath);

    void DeletePackage(string packageId);

    int CleanupInactiveVersions();

    bool HasBeenMigrated(string packageId) => false;

    bool IsUninstalled(string packageId) => false;

    void MarkMigrated(string packageId) { }
}
