namespace KotobaSenpai.Core.Assets;

/// <summary>
/// Idempotently migrates legacy v1.4.0 assets from application and LocalAppData folders into the versioned store.
/// </summary>
public interface IAssetMigrationService
{
    /// <summary>Migrates eligible legacy assets and returns the IDs of packages migrated during this call.</summary>
    IReadOnlyList<string> MigrateLegacyAssets();
}
