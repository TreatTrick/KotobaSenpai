using KotobaSenpai.Core.Assets;
using KotobaSenpai.Core.Errors;
using KotobaSenpai.Platform.Windows.Assets;

namespace KotobaSenpai.Platform.Windows.Tests.Assets;

public sealed class VersionedAssetPackageStoreTests : IDisposable
{
    private readonly string _tempDir;
    private readonly VersionedAssetPackageStore _store;

    public VersionedAssetPackageStoreTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"ks-store-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _store = new VersionedAssetPackageStore(_tempDir, $@"Local\KotobaSenpai.Test.{Guid.NewGuid():N}");
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    [Fact]
    public void Commit_creates_versioned_directory_metadata_and_atomic_pointer()
    {
        var staging = CreateStagingDir("v1", ("jmdict.db", "content-v1"));
        _store.CommitStagedPackage(AssetPackageIds.Jmdict, 1, "1.0.0", new string('a', 64), 10, staging);

        var installed = _store.GetInstalled(AssetPackageIds.Jmdict);
        Assert.NotNull(installed);
        Assert.Equal("1.0.0", installed.Version);
        Assert.Equal(1, installed.FormatVersion);
        Assert.True(File.Exists(Path.Combine(installed.DirectoryPath, "jmdict.db")));
        Assert.True(File.Exists(Path.Combine(installed.DirectoryPath, VersionedAssetPackageStore.InstalledMetadataFileName)));
        Assert.True(File.Exists(Path.Combine(_tempDir, AssetPackageIds.Jmdict, VersionedAssetPackageStore.CurrentPointerFileName)));
    }

    [Fact]
    public void Failed_commit_preserves_active_version()
    {
        var staging = CreateStagingDir("v1", ("jmdict.db", "content-v1"));
        _store.CommitStagedPackage(AssetPackageIds.Jmdict, 1, "1.0.0", new string('a', 64), 10, staging);

        var ex = Assert.Throws<AssetException>(() =>
            _store.CommitStagedPackage(
                AssetPackageIds.Jmdict,
                1,
                "1.1.0",
                new string('b', 64),
                20,
                Path.Combine(_tempDir, "non-existent-staging")));
        Assert.Equal(ErrorCodes.AssetInstallFailed, ex.ErrorCode);

        var installed = _store.GetInstalled(AssetPackageIds.Jmdict);
        Assert.NotNull(installed);
        Assert.Equal("1.0.0", installed.Version);
        Assert.Equal("content-v1", File.ReadAllText(Path.Combine(installed.DirectoryPath, "jmdict.db")));
    }

    [Fact]
    public void CleanupInactiveVersions_removes_old_versions_and_stale_staging_while_keeping_active()
    {
        _store.CommitStagedPackage(
            AssetPackageIds.Jmdict, 1, "1.0.0", new string('a', 64), 10,
            CreateStagingDir("v1", ("jmdict.db", "v1")));
        _store.CommitStagedPackage(
            AssetPackageIds.Jmdict, 1, "1.1.0", new string('b', 64), 10,
            CreateStagingDir("v2", ("jmdict.db", "v2")));

        var staleStaging = Path.Combine(_tempDir, ".staging", "leftover-1");
        var staleTmp = Path.Combine(_tempDir, AssetPackageIds.Jmdict, ".tmp-old-abc");
        Directory.CreateDirectory(staleStaging);
        Directory.CreateDirectory(staleTmp);

        var removed = _store.CleanupInactiveVersions();
        Assert.True(removed >= 3);
        Assert.False(Directory.Exists(Path.Combine(_tempDir, AssetPackageIds.Jmdict, "1.0.0")));
        Assert.False(Directory.Exists(staleStaging));
        Assert.False(Directory.Exists(staleTmp));

        var active = _store.GetInstalled(AssetPackageIds.Jmdict);
        Assert.NotNull(active);
        Assert.Equal("1.1.0", active.Version);
        Assert.Equal("v2", File.ReadAllText(Path.Combine(active.DirectoryPath, "jmdict.db")));
    }

    [Fact]
    public void Corrupt_current_pointer_is_treated_as_not_installed()
    {
        var packageDir = Path.Combine(_tempDir, AssetPackageIds.Jmdict);
        Directory.CreateDirectory(packageDir);
        File.WriteAllText(Path.Combine(packageDir, VersionedAssetPackageStore.CurrentPointerFileName), "{corrupt");

        Assert.Null(_store.GetInstalled(AssetPackageIds.Jmdict));
        Assert.Empty(_store.GetAllInstalled());
    }

    [Fact]
    public void DeletePackage_removes_pointer_and_directory()
    {
        _store.CommitStagedPackage(
            AssetPackageIds.OcrVerticalNdlocr, 1, "1.0.0", new string('c', 64), 10,
            CreateStagingDir("ndlocr", ("NDLmoji.yaml", "chars")));

        Assert.NotNull(_store.GetInstalled(AssetPackageIds.OcrVerticalNdlocr));
        _store.DeletePackage(AssetPackageIds.OcrVerticalNdlocr);
        Assert.Null(_store.GetInstalled(AssetPackageIds.OcrVerticalNdlocr));
        Assert.False(Directory.Exists(Path.Combine(_tempDir, AssetPackageIds.OcrVerticalNdlocr)));
    }

    [Theory]
    [InlineData(".. ")]
    [InlineData(" ..")]
    [InlineData("...")]
    [InlineData("foo.")]
    [InlineData(".downloads")]
    [InlineData(".staging")]
    [InlineData("a:b")]
    public void Invalid_segments_are_rejected_before_touching_filesystem(string invalidSegment)
    {
        Assert.Throws<ArgumentException>(() => _store.GetInstalled(invalidSegment));
        Assert.Throws<ArgumentException>(() => _store.DeletePackage(invalidSegment));
        Assert.Throws<ArgumentException>(() =>
            _store.CommitStagedPackage(invalidSegment, 1, "1.0.0", new string('a', 64), 10, CreateStagingDir($"s-{Guid.NewGuid():N}")));
    }

    [Fact]
    public void Missing_or_mismatched_installed_metadata_invalidates_active_package()
    {
        var staging = CreateStagingDir("meta-check", ("jmdict.db", "content"));
        _store.CommitStagedPackage(AssetPackageIds.Jmdict, 1, "1.0.0", new string('a', 64), 7, staging);
        var active = _store.GetInstalled(AssetPackageIds.Jmdict)!;

        var metaPath = Path.Combine(active.DirectoryPath, VersionedAssetPackageStore.InstalledMetadataFileName);
        File.WriteAllText(metaPath, "{\"id\":\"other\",\"formatVersion\":1,\"version\":\"1.0.0\"}");
        Assert.Null(_store.GetInstalled(AssetPackageIds.Jmdict));

        File.Delete(metaPath);
        Assert.Null(_store.GetInstalled(AssetPackageIds.Jmdict));
    }

    [Fact]
    public void CleanupInactiveVersions_ignores_unknown_dot_prefixed_directories()
    {
        var customDotDir = Path.Combine(_tempDir, ".custom-reserved", "nested");
        Directory.CreateDirectory(customDotDir);

        _store.CleanupInactiveVersions();
        Assert.True(Directory.Exists(customDotDir));
    }

    private string CreateStagingDir(string name, params (string FileName, string Content)[] files)
    {
        var dir = Path.Combine(_tempDir, ".staging", name);
        Directory.CreateDirectory(dir);
        foreach (var (fileName, content) in files)
        {
            var fullPath = Path.Combine(dir, fileName);
            Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
            File.WriteAllText(fullPath, content);
        }
        return dir;
    }
}
