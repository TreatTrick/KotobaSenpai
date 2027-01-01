using System.IO;
using KotobaSenpai.Core.Assets;

namespace KotobaSenpai.Platform.Windows.Assets;

/// <summary>
/// Unified runtime asset resolution helper enforcing precedence:
/// explicit override &gt; environment variable &gt; compatible store package &gt; legacy fallback directory.
/// </summary>
internal static class AssetPathResolution
{
    public static string? ResolveCompatiblePackageDirectory(
        IAssetPackageStore? store,
        string packageId,
        Func<string, bool>? validator = null)
    {
        if (store is null)
            return null;

        var installed = store.GetInstalled(packageId);
        if (installed is null)
            return null;

        if (!AssetCatalogRegistry.TryGetDefinition(packageId, out var definition)
            || definition is null
            || installed.FormatVersion != definition.SupportedFormatVersion)
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(installed.DirectoryPath) || !Directory.Exists(installed.DirectoryPath))
            return null;

        if (validator is not null && !validator(installed.DirectoryPath))
            return null;

        return installed.DirectoryPath;
    }

    public static string? ResolveDirectory(
        string? explicitDirectory,
        string? environmentVariableName,
        IAssetPackageStore? store,
        string packageId,
        Func<string, bool>? validator = null,
        string? legacyFallbackDirectory = null)
    {
        if (!string.IsNullOrWhiteSpace(explicitDirectory))
            return Path.GetFullPath(explicitDirectory);

        if (!string.IsNullOrWhiteSpace(environmentVariableName))
        {
            var env = Environment.GetEnvironmentVariable(environmentVariableName);
            if (!string.IsNullOrWhiteSpace(env))
                return Path.GetFullPath(env);
        }

        var fromStore = ResolveCompatiblePackageDirectory(store, packageId, validator);
        if (fromStore is not null)
            return fromStore;

        if (!string.IsNullOrWhiteSpace(legacyFallbackDirectory)
            && Directory.Exists(legacyFallbackDirectory)
            && (validator is null || validator(legacyFallbackDirectory)))
        {
            return Path.GetFullPath(legacyFallbackDirectory);
        }

        return legacyFallbackDirectory;
    }

    public static string? ResolvePackageFilePath(
        string? explicitFilePath,
        IAssetPackageStore? store,
        string packageId,
        string fileName,
        string? legacyFallbackFilePath = null)
    {
        if (!string.IsNullOrWhiteSpace(explicitFilePath))
            return Path.GetFullPath(explicitFilePath);

        var packageDir = ResolveCompatiblePackageDirectory(
            store,
            packageId,
            dir => File.Exists(Path.Combine(dir, fileName)));
        if (packageDir is not null)
            return Path.Combine(packageDir, fileName);

        return legacyFallbackFilePath;
    }
}
