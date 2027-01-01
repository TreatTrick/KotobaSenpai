namespace KotobaSenpai.Core.Assets;

/// <summary>Metadata persisted for an installed version of an asset package.</summary>
public sealed record InstalledAssetPackage(
    string Id,
    int FormatVersion,
    string Version,
    string Sha256,
    long SizeBytes,
    DateTimeOffset InstalledAtUtc,
    string DirectoryPath);

/// <summary>Resolved runtime status of a single asset package combining local state and catalog metadata.</summary>
public sealed record AssetPackageStatus(
    AssetPackageDefinition Definition,
    AssetPackageState State,
    InstalledAssetPackage? Installed,
    AssetPackageRelease? LatestCompatibleRelease);

/// <summary>Installation pipeline stage reported during download and activation.</summary>
public enum AssetInstallStage
{
    Probing = 0,
    Downloading = 1,
    Verifying = 2,
    Extracting = 3,
    Installing = 4,
    Completed = 5,
}

/// <summary>Progress snapshot for installing or upgrading a single asset package.</summary>
public sealed record AssetInstallProgress(
    string PackageId,
    AssetInstallStage Stage,
    long BytesReceived,
    long? TotalBytes,
    string? ActiveSource = null);

/// <summary>Byte-weighted aggregate progress snapshot for installing or updating the core bundle.</summary>
public sealed record CoreBundleInstallProgress(
    int CompletedPackages,
    int TotalPackages,
    string? CurrentPackageId,
    AssetInstallStage Stage,
    long AggregateBytesReceived,
    long AggregateTotalBytes);

/// <summary>Target section identifier for deep-linking into asset settings.</summary>
public enum SettingsSection
{
    Assets = 0,
    SpeechVoicePack = 1,
    VerticalOcr = 2,
}
