using System.Numerics;
using KotobaSenpai.Core.Japanese;

namespace KotobaSenpai.Core.Assets;

/// <summary>Distinguishes required core runtime assets from optional on-demand packages.</summary>
public enum AssetPackageTier
{
    Core = 0,
    Optional = 1,
}

/// <summary>Compatibility and installation state of a single asset package.</summary>
public enum AssetPackageState
{
    NotInstalled = 0,
    Installed = 1,
    UpdateAvailable = 2,
    UpgradeRequired = 3,
}

/// <summary>Static compatibility contract owned by the application build for an asset package.</summary>
public sealed record AssetPackageDefinition(
    string Id,
    AssetPackageTier Tier,
    int SupportedFormatVersion,
    IReadOnlyList<string> RequiredFiles,
    long MaxBytes,
    string LegacyBaselineVersion);

/// <summary>A single downloadable release entry published in the signed asset catalog.</summary>
public sealed record AssetPackageRelease(
    int FormatVersion,
    string Version,
    string Sha256,
    long SizeBytes,
    IReadOnlyList<string> Urls,
    string? Notes = null);

/// <summary>Collection of published releases for a single package ID.</summary>
public sealed record AssetCatalogPackage(
    string Id,
    IReadOnlyList<AssetPackageRelease> Releases);

/// <summary>Signed catalog document describing compatible and historical asset package releases.</summary>
public sealed record AssetCatalog(
    int SchemaVersion,
    DateTimeOffset GeneratedAtUtc,
    IReadOnlyList<AssetCatalogPackage> Packages);

/// <summary>
/// Compares dotted numeric asset versions (such as <c>1.10.0 &gt; 1.2.0</c> and <c>2027.04 &gt; 2026.12</c>)
/// with SemVer-compatible pre-release precedence and ordinal tie-breaking.
/// </summary>
public sealed class AssetVersionComparer : IComparer<string>
{
    public static AssetVersionComparer Instance { get; } = new();

    public static int CompareVersions(string? left, string? right) => Instance.Compare(left, right);

    public int Compare(string? x, string? y)
    {
        if (ReferenceEquals(x, y))
            return 0;
        if (x is null)
            return -1;
        if (y is null)
            return 1;

        var leftTrimmed = x.Trim();
        var rightTrimmed = y.Trim();
        if (string.Equals(leftTrimmed, rightTrimmed, StringComparison.Ordinal))
            return 0;

        SplitVersion(leftTrimmed, out var leftCore, out var leftPre);
        SplitVersion(rightTrimmed, out var rightCore, out var rightPre);

        var leftParts = leftCore.Split('.');
        var rightParts = rightCore.Split('.');
        var maxParts = Math.Max(leftParts.Length, rightParts.Length);

        for (var i = 0; i < maxParts; i++)
        {
            var leftToken = i < leftParts.Length ? leftParts[i] : "0";
            var rightToken = i < rightParts.Length ? rightParts[i] : "0";

            var leftIsNumber = TryParseNonNegativeInteger(leftToken, out var leftNumber);
            var rightIsNumber = TryParseNonNegativeInteger(rightToken, out var rightNumber);

            int comparison;
            if (leftIsNumber && rightIsNumber)
                comparison = leftNumber.CompareTo(rightNumber);
            else if (leftIsNumber)
                comparison = -1;
            else if (rightIsNumber)
                comparison = 1;
            else
                comparison = string.CompareOrdinal(leftToken, rightToken);

            if (comparison != 0)
                return comparison;
        }

        // A release without a pre-release suffix ranks higher than one with a suffix.
        if (leftPre.Length == 0 && rightPre.Length == 0)
            return 0;
        if (leftPre.Length == 0)
            return 1;
        if (rightPre.Length == 0)
            return -1;

        return ComparePreRelease(leftPre, rightPre);
    }

    private static void SplitVersion(string version, out string core, out string preRelease)
    {
        var buildIndex = version.IndexOf('+', StringComparison.Ordinal);
        var withoutBuild = buildIndex >= 0 ? version[..buildIndex] : version;

        var preIndex = withoutBuild.IndexOf('-', StringComparison.Ordinal);
        if (preIndex >= 0)
        {
            core = withoutBuild[..preIndex];
            preRelease = withoutBuild[(preIndex + 1)..];
        }
        else
        {
            core = withoutBuild;
            preRelease = string.Empty;
        }
    }

    private static int ComparePreRelease(string left, string right)
    {
        var leftParts = left.Split('.');
        var rightParts = right.Split('.');
        var minParts = Math.Min(leftParts.Length, rightParts.Length);

        for (var i = 0; i < minParts; i++)
        {
            var leftToken = leftParts[i];
            var rightToken = rightParts[i];

            var leftIsNumber = TryParseNonNegativeInteger(leftToken, out var leftNumber);
            var rightIsNumber = TryParseNonNegativeInteger(rightToken, out var rightNumber);

            int comparison;
            if (leftIsNumber && rightIsNumber)
                comparison = leftNumber.CompareTo(rightNumber);
            else if (leftIsNumber)
                comparison = -1;
            else if (rightIsNumber)
                comparison = 1;
            else
                comparison = string.CompareOrdinal(leftToken, rightToken);

            if (comparison != 0)
                return comparison;
        }

        return leftParts.Length.CompareTo(rightParts.Length);
    }

    private static bool TryParseNonNegativeInteger(string token, out BigInteger value)
    {
        value = BigInteger.Zero;
        if (token.Length == 0)
            return false;

        foreach (var ch in token)
        {
            if (ch is < '0' or > '9')
                return false;
        }

        return BigInteger.TryParse(token, System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture, out value);
    }
}

/// <summary>Pinned definitions and compatibility resolution rules for all 10 single-upstream asset packages.</summary>
public static class AssetCatalogRegistry
{
    public const int CurrentSchemaVersion = 1;
    public const int CurrentFormatVersion = 1;

    private static readonly AssetPackageDefinition[] Definitions =
    [
        new(
            AssetPackageIds.UniDic,
            AssetPackageTier.Core,
            CurrentFormatVersion,
            [.. UniDicAssets.RequiredRuntimeFiles, UniDicAssets.DicrcFileName],
            MaxBytes: 1024L * 1024 * 1024,
            LegacyBaselineVersion: "3.1.0"),
        new(
            AssetPackageIds.Jmdict,
            AssetPackageTier.Core,
            CurrentFormatVersion,
            ["jmdict.db"],
            MaxBytes: 256L * 1024 * 1024,
            LegacyBaselineVersion: "3.6.2"),
        new(
            AssetPackageIds.PitchAccentDict,
            AssetPackageTier.Core,
            CurrentFormatVersion,
            ["pitch-accent.db"],
            MaxBytes: 128L * 1024 * 1024,
            LegacyBaselineVersion: "1.0.0"),
        new(
            AssetPackageIds.PitchAccentModel,
            AssetPackageTier.Core,
            CurrentFormatVersion,
            ["pitch-accent.onnx", "vocab.json", "model_config.json"],
            MaxBytes: 128L * 1024 * 1024,
            LegacyBaselineVersion: "1.0.0"),
        new(
            AssetPackageIds.OcrMeikiDetect,
            AssetPackageTier.Core,
            CurrentFormatVersion,
            ["meiki.text.detect.v0.1.960x544.onnx"],
            MaxBytes: 128L * 1024 * 1024,
            LegacyBaselineVersion: "0.1.0"),
        new(
            AssetPackageIds.OcrMeikiRec,
            AssetPackageTier.Core,
            CurrentFormatVersion,
            ["meiki.text.rec.v0.960x32.onnx"],
            MaxBytes: 128L * 1024 * 1024,
            LegacyBaselineVersion: "0.1.0"),
        new(
            AssetPackageIds.OcrPpOcrV5,
            AssetPackageTier.Core,
            CurrentFormatVersion,
            ["ppocrv5_mobile_rec.onnx", "ppocrv5_dict.txt"],
            MaxBytes: 128L * 1024 * 1024,
            LegacyBaselineVersion: "5.0.0"),
        new(
            AssetPackageIds.TtsOpenJtalkDic,
            AssetPackageTier.Optional,
            CurrentFormatVersion,
            ["open_jtalk_dic_utf_8-1.11/sys.dic"],
            MaxBytes: 256L * 1024 * 1024,
            LegacyBaselineVersion: "1.11.1"),
        new(
            AssetPackageIds.TtsVoicevoxNemo,
            AssetPackageTier.Optional,
            CurrentFormatVersion,
            ["n0.vvm"],
            MaxBytes: 256L * 1024 * 1024,
            LegacyBaselineVersion: "0.18.0"),
        new(
            AssetPackageIds.OcrVerticalNdlocr,
            AssetPackageTier.Optional,
            CurrentFormatVersion,
            [
                "deim-s-1024x1024-261124.onnx",
                "parseq-ndl-24x768-100-tiny-153epoch-261124.onnx",
                "NDLmoji.yaml",
            ],
            MaxBytes: 256L * 1024 * 1024,
            LegacyBaselineVersion: "2.0.0"),
    ];

    private static readonly Dictionary<string, AssetPackageDefinition> DefinitionsById =
        Definitions.ToDictionary(d => d.Id, StringComparer.Ordinal);

    public static IReadOnlyList<AssetPackageDefinition> All => Definitions;

    public static IReadOnlyList<AssetPackageDefinition> Core { get; } =
        Definitions.Where(d => d.Tier == AssetPackageTier.Core).ToArray();

    public static IReadOnlyList<AssetPackageDefinition> Optional { get; } =
        Definitions.Where(d => d.Tier == AssetPackageTier.Optional).ToArray();

    public static bool TryGetDefinition(string packageId, out AssetPackageDefinition? definition) =>
        DefinitionsById.TryGetValue(packageId, out definition);

    public static AssetPackageDefinition GetDefinition(string packageId) =>
        DefinitionsById.TryGetValue(packageId, out var definition)
            ? definition
            : throw new ArgumentException($"Unknown asset package id '{packageId}'.", nameof(packageId));

    /// <summary>
    /// Selects the highest-versioned release matching <see cref="AssetPackageDefinition.SupportedFormatVersion"/>.
    /// Releases with a different format version (older or newer) are ignored.
    /// </summary>
    public static AssetPackageRelease? SelectLatestCompatibleRelease(
        AssetPackageDefinition definition,
        AssetCatalog? catalog)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (catalog?.Packages is null)
            return null;

        var entry = catalog.Packages.FirstOrDefault(p =>
            p is not null && string.Equals(p.Id, definition.Id, StringComparison.Ordinal));
        if (entry?.Releases is null || entry.Releases.Count == 0)
            return null;

        AssetPackageRelease? best = null;
        foreach (var release in entry.Releases)
        {
            if (release is null
                || release.FormatVersion != definition.SupportedFormatVersion
                || string.IsNullOrWhiteSpace(release.Version))
            {
                continue;
            }

            if (best is null || AssetVersionComparer.CompareVersions(release.Version, best.Version) > 0)
                best = release;
        }

        return best;
    }

    /// <summary>Resolves the effective state and latest compatible release for a package.</summary>
    public static AssetPackageStatus ResolveStatus(
        AssetPackageDefinition definition,
        InstalledAssetPackage? installed,
        AssetCatalog? catalog)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var latest = SelectLatestCompatibleRelease(definition, catalog);

        AssetPackageState state;
        if (installed is null)
        {
            state = AssetPackageState.NotInstalled;
        }
        else if (installed.FormatVersion != definition.SupportedFormatVersion)
        {
            state = AssetPackageState.UpgradeRequired;
        }
        else if (latest is not null && AssetVersionComparer.CompareVersions(latest.Version, installed.Version) > 0)
        {
            state = AssetPackageState.UpdateAvailable;
        }
        else
        {
            state = AssetPackageState.Installed;
        }

        return new AssetPackageStatus(definition, state, installed, latest);
    }
}
