using KotobaSenpai.Core.Assets;
using KotobaSenpai.Core.Errors;

namespace KotobaSenpai.Core.Tests.Assets;

public sealed class AssetVersionAndStatusTests
{
    [Fact]
    public void Registry_defines_seven_core_and_three_optional_packages()
    {
        Assert.Equal(10, AssetPackageIds.AllPackageIds.Count);
        Assert.Equal(7, AssetPackageIds.CorePackageIds.Count);
        Assert.Equal(3, AssetPackageIds.OptionalPackageIds.Count);
        Assert.Equal(2, AssetPackageIds.VoicePackPackageIds.Count);
        Assert.Single(AssetPackageIds.VerticalOcrPackageIds);
        Assert.Equal(10, AssetCatalogRegistry.All.Count);
        Assert.Equal(7, AssetCatalogRegistry.Core.Count);
        Assert.Equal(3, AssetCatalogRegistry.Optional.Count);

        Assert.Equal(AssetPackageIds.CorePackageIds, AssetCatalogRegistry.Core.Select(d => d.Id).ToArray());
        Assert.Equal(AssetPackageIds.OptionalPackageIds, AssetCatalogRegistry.Optional.Select(d => d.Id).ToArray());
        Assert.Equal(AssetPackageIds.AllPackageIds, AssetCatalogRegistry.All.Select(d => d.Id).ToArray());

        Assert.True(AssetPackageIds.IsCore(AssetPackageIds.UniDic));
        Assert.True(AssetPackageIds.IsCore(AssetPackageIds.Jmdict));
        Assert.True(AssetPackageIds.IsCore(AssetPackageIds.PitchAccentDict));
        Assert.True(AssetPackageIds.IsCore(AssetPackageIds.PitchAccentModel));
        Assert.True(AssetPackageIds.IsCore(AssetPackageIds.OcrMeikiDetect));
        Assert.True(AssetPackageIds.IsCore(AssetPackageIds.OcrMeikiRec));
        Assert.True(AssetPackageIds.IsCore(AssetPackageIds.OcrPpOcrV5));
        Assert.True(AssetPackageIds.IsOptional(AssetPackageIds.TtsOpenJtalkDic));
        Assert.True(AssetPackageIds.IsOptional(AssetPackageIds.TtsVoicevoxNemo));
        Assert.True(AssetPackageIds.IsOptional(AssetPackageIds.OcrVerticalNdlocr));

        var expectedBaselines = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [AssetPackageIds.UniDic] = "3.1.0",
            [AssetPackageIds.Jmdict] = "3.6.2",
            [AssetPackageIds.PitchAccentDict] = "1.0.0",
            [AssetPackageIds.PitchAccentModel] = "1.0.0",
            [AssetPackageIds.OcrMeikiDetect] = "0.1.0",
            [AssetPackageIds.OcrMeikiRec] = "0.1.0",
            [AssetPackageIds.OcrPpOcrV5] = "5.0.0",
            [AssetPackageIds.TtsOpenJtalkDic] = "1.11.1",
            [AssetPackageIds.TtsVoicevoxNemo] = "0.18.0",
            [AssetPackageIds.OcrVerticalNdlocr] = "2.0.0",
        };

        foreach (var def in AssetCatalogRegistry.All)
        {
            Assert.Equal(1, def.SupportedFormatVersion);
            Assert.NotEmpty(def.RequiredFiles);
            Assert.True(def.MaxBytes > 0, $"Package '{def.Id}' must have a positive MaxBytes limit.");
            Assert.Equal(expectedBaselines[def.Id], def.LegacyBaselineVersion);
        }
    }

    [Fact]
    public void GetDefinition_throws_for_unknown_package_id()
    {
        Assert.Throws<ArgumentException>(() => AssetCatalogRegistry.GetDefinition("does-not-exist"));
        Assert.False(AssetCatalogRegistry.TryGetDefinition("does-not-exist", out var definition));
        Assert.Null(definition);
    }

    [Theory]
    [InlineData("1.10.0", "1.2.0", 1)]
    [InlineData("2027.04", "2026.12", 1)]
    [InlineData("1.0", "1.0.0", 0)]
    [InlineData("1.0.0", "1.0.0-beta.1", 1)]
    [InlineData("1.0.0-beta.10", "1.0.0-beta.2", 1)]
    [InlineData("1.0.0-alpha.1", "1.0.0-beta.1", -1)]
    [InlineData("2.0.0", "1.99.99", 1)]
    [InlineData("1.2.3", "1.2.3", 0)]
    [InlineData(null, "1.0.0", -1)]
    [InlineData("1.0.0", null, 1)]
    [InlineData(null, null, 0)]
    public void Version_comparer_orders_dotted_numeric_and_prerelease_versions(string? left, string? right, int expectedSign)
    {
        var actual = Math.Sign(AssetVersionComparer.CompareVersions(left, right));
        Assert.Equal(expectedSign, actual);
    }

    [Fact]
    public void SelectLatestCompatibleRelease_ignores_incompatible_format_versions()
    {
        var definition = new AssetPackageDefinition(
            AssetPackageIds.Jmdict,
            AssetPackageTier.Core,
            SupportedFormatVersion: 1,
            RequiredFiles: ["jmdict.db"],
            MaxBytes: 1024,
            LegacyBaselineVersion: "3.6.2");

        var catalog = new AssetCatalog(
            SchemaVersion: 1,
            GeneratedAtUtc: DateTimeOffset.UtcNow,
            Packages:
            [
                new AssetCatalogPackage(
                    AssetPackageIds.Jmdict,
                    [
                        new AssetPackageRelease(0, "9.9.9", new string('a', 64), 100, ["https://example.com/old.zip"]),
                        new AssetPackageRelease(1, "   ", new string('e', 64), 100, ["https://example.com/blank.zip"]),
                        new AssetPackageRelease(1, "1.2.0", new string('b', 64), 100, ["https://example.com/v1.2.zip"]),
                        new AssetPackageRelease(1, "1.10.0", new string('c', 64), 100, ["https://example.com/v1.10.zip"]),
                        new AssetPackageRelease(2, "2.0.0", new string('d', 64), 100, ["https://example.com/v2.0.zip"]),
                    ]),
            ]);

        var selected = AssetCatalogRegistry.SelectLatestCompatibleRelease(definition, catalog);
        Assert.NotNull(selected);
        Assert.Equal(1, selected.FormatVersion);
        Assert.Equal("1.10.0", selected.Version);
    }

    [Fact]
    public void ResolveStatus_handles_all_four_states()
    {
        var definition = new AssetPackageDefinition(
            AssetPackageIds.UniDic,
            AssetPackageTier.Core,
            SupportedFormatVersion: 2,
            RequiredFiles: ["sys.dic"],
            MaxBytes: 1024,
            LegacyBaselineVersion: "3.1.0");

        var catalog = new AssetCatalog(
            SchemaVersion: 1,
            GeneratedAtUtc: DateTimeOffset.UtcNow,
            Packages:
            [
                new AssetCatalogPackage(
                    AssetPackageIds.UniDic,
                    [
                        new AssetPackageRelease(1, "9.0.0", new string('a', 64), 100, ["https://example.com/old.zip"]),
                        new AssetPackageRelease(2, "1.1.0", new string('b', 64), 100, ["https://example.com/new.zip"]),
                    ]),
            ]);

        var notInstalled = AssetCatalogRegistry.ResolveStatus(definition, null, catalog);
        Assert.Equal(AssetPackageState.NotInstalled, notInstalled.State);
        Assert.Equal("1.1.0", notInstalled.LatestCompatibleRelease?.Version);

        var upgradeRequired = AssetCatalogRegistry.ResolveStatus(
            definition,
            new InstalledAssetPackage(AssetPackageIds.UniDic, 1, "1.0.0", new string('0', 64), 50, DateTimeOffset.UtcNow, "C:\\pkg"),
            catalog);
        Assert.Equal(AssetPackageState.UpgradeRequired, upgradeRequired.State);

        var updateAvailable = AssetCatalogRegistry.ResolveStatus(
            definition,
            new InstalledAssetPackage(AssetPackageIds.UniDic, 2, "1.0.0", new string('0', 64), 50, DateTimeOffset.UtcNow, "C:\\pkg"),
            catalog);
        Assert.Equal(AssetPackageState.UpdateAvailable, updateAvailable.State);
        Assert.Equal("1.1.0", updateAvailable.LatestCompatibleRelease?.Version);

        var upToDate = AssetCatalogRegistry.ResolveStatus(
            definition,
            new InstalledAssetPackage(AssetPackageIds.UniDic, 2, "1.1.0", new string('b', 64), 100, DateTimeOffset.UtcNow, "C:\\pkg"),
            catalog);
        Assert.Equal(AssetPackageState.Installed, upToDate.State);
    }

    [Fact]
    public void UniDic_max_bytes_accommodates_full_release_archive()
    {
        var uniDic = AssetCatalogRegistry.GetDefinition(AssetPackageIds.UniDic);
        Assert.True(uniDic.MaxBytes >= 1024L * 1024 * 1024,
            "UniDic MaxBytes must accommodate the full ~526 MB archive and headroom.");
    }

    [Fact]
    public void Version_comparer_is_transitive_for_mixed_numeric_and_alphanumeric_segments()
    {
        Assert.True(AssetVersionComparer.CompareVersions("1.2", "1.10") < 0);
        Assert.True(AssetVersionComparer.CompareVersions("1.10", "1.1a") < 0);
        Assert.True(AssetVersionComparer.CompareVersions("1.2", "1.1a") < 0);
    }

    [Fact]
    public void AssetException_implements_user_facing_exception_with_error_code()
    {
        var ex = new AssetException(ErrorCodes.AssetUninstallNotAllowed, "Cannot uninstall core package.");
        Assert.IsAssignableFrom<IUserFacingException>(ex);
        Assert.Equal(ErrorCodes.AssetUninstallNotAllowed, ex.ErrorCode);
    }
}
