using System.IO.Compression;
using System.Security.Cryptography;
using KotobaSenpai.Core.Assets;
using KotobaSenpai.Core.Japanese;
using KotobaSenpai.Platform.Windows.Assets;
using KotobaSenpai.Platform.Windows.Speech;

namespace KotobaSenpai.Platform.Windows.Tests.Assets;

public sealed class LegacyAssetMigratorTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _packagesDir;
    private readonly string _appBaseDir;
    private readonly string _legacyLocalDir;
    private readonly VersionedAssetPackageStore _store;

    public LegacyAssetMigratorTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"ks-mig-test-{Guid.NewGuid():N}");
        _packagesDir = Path.Combine(_tempDir, "Packages");
        _appBaseDir = Path.Combine(_tempDir, "App");
        _legacyLocalDir = Path.Combine(_tempDir, "LegacyLocal");
        Directory.CreateDirectory(_packagesDir);
        Directory.CreateDirectory(_appBaseDir);
        Directory.CreateDirectory(_legacyLocalDir);
        _store = new VersionedAssetPackageStore(_packagesDir, $@"Local\KotobaSenpai.MigTest.{Guid.NewGuid():N}");
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    [Fact]
    public void Migrates_all_legacy_packages_idempotently_and_excludes_voicevox_native_dlls()
    {
        // UniDic legacy dicdir
        WriteFiles(Path.Combine(_legacyLocalDir, "unidic", "dicdir"),
            "char.bin", "matrix.bin", "sys.dic", "unk.dic", "dicrc");

        // JMdict in app dir
        WriteFiles(_appBaseDir, "jmdict.db");

        // Pitch accent db + onnx files in app dir
        WriteFiles(_appBaseDir, "pitch-accent.db");
        WriteFiles(Path.Combine(_appBaseDir, "Models", "pitch-accent"),
            "pitch-accent.onnx", "vocab.json", "model_config.json");

        // OCR core models in app dir
        WriteFiles(Path.Combine(_appBaseDir, "Models"),
            "meiki.text.detect.v0.1.960x544.onnx",
            "meiki.text.rec.v0.960x32.onnx",
            "ppocrv5_mobile_rec.onnx",
            "ppocrv5_dict.txt");

        // VOICEVOX bundled files including native DLLs that must remain untouched in app dir.
        var ttsAppDir = Path.Combine(_appBaseDir, "Models", "tts");
        WriteFiles(ttsAppDir,
            VoicevoxAssetPaths.CoreDllFileName,
            VoicevoxAssetPaths.OnnxRuntimeDllFileName,
            VoicevoxAssetPaths.NemoVvmFileName,
            Path.Combine(VoicevoxAssetPaths.OpenJtalkDicDirectoryName, VoicevoxAssetPaths.OpenJtalkSentinelFileName));

        // NDLOCR-Lite in legacy LocalAppData
        WriteFiles(Path.Combine(_legacyLocalDir, "Models", "ndlocr-lite"),
            "deim-s-1024x1024-261124.onnx",
            "parseq-ndl-24x768-100-tiny-153epoch-261124.onnx",
            "NDLmoji.yaml");

        var migrator = new LegacyAssetMigrator(_store, _appBaseDir, _legacyLocalDir);
        var migrated = migrator.MigrateLegacyAssets();

        Assert.Equal(6, migrated.Count);
        foreach (var id in AssetPackageIds.AllPackageIds)
        {
            var installed = _store.GetInstalled(id);
            Assert.NotNull(installed);
            Assert.Equal(LegacyAssetMigrator.LegacyMigratedVersion, installed.Version);
        }

        // Bundled native DLLs must NOT be copied into the package store and must remain in app dir.
        var ttsDir = _store.ResolveActiveDirectory(AssetPackageIds.TtsVoicevoxNemo)!;
        Assert.False(File.Exists(Path.Combine(ttsDir, VoicevoxAssetPaths.CoreDllFileName)));
        Assert.False(File.Exists(Path.Combine(ttsDir, VoicevoxAssetPaths.OnnxRuntimeDllFileName)));
        Assert.True(File.Exists(Path.Combine(ttsDir, VoicevoxAssetPaths.NemoVvmFileName)));
        Assert.True(File.Exists(Path.Combine(ttsAppDir, VoicevoxAssetPaths.CoreDllFileName)));
        Assert.True(File.Exists(Path.Combine(ttsAppDir, VoicevoxAssetPaths.OnnxRuntimeDllFileName)));
        Assert.True(File.Exists(Path.Combine(_appBaseDir, "jmdict.db")));

        // Second run must be a no-op.
        var secondRun = migrator.MigrateLegacyAssets();
        Assert.Empty(secondRun);
    }

    [Fact]
    public void Extracts_bundled_unidic_zip_when_hash_matches_and_rejects_mismatch()
    {
        var uniDicZipPath = Path.Combine(_appBaseDir, "Assets", "UniDic", UniDicAssets.ArchiveFileName);
        Directory.CreateDirectory(Path.GetDirectoryName(uniDicZipPath)!);
        using (var archive = ZipFile.Open(uniDicZipPath, ZipArchiveMode.Create))
        {
            // Match real unidic-3.1.0.zip layout with files nested under a unidic/ subdirectory.
            foreach (var name in new[] { "char.bin", "matrix.bin", "sys.dic", "unk.dic", "dicrc" })
            {
                var entry = archive.CreateEntry($"unidic/{name}");
                using var writer = new StreamWriter(entry.Open());
                writer.Write($"data-{name}");
            }
        }

        var goodHash = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(uniDicZipPath)));
        var badMigrator = new LegacyAssetMigrator(_store, _appBaseDir, _legacyLocalDir, new string('0', 64));
        Assert.Empty(badMigrator.MigrateLegacyAssets());
        Assert.Null(_store.GetInstalled(AssetPackageIds.UniDic));

        var goodMigrator = new LegacyAssetMigrator(_store, _appBaseDir, _legacyLocalDir, goodHash);
        var migrated = goodMigrator.MigrateLegacyAssets();
        Assert.Equal([AssetPackageIds.UniDic], migrated);
        Assert.True(File.Exists(uniDicZipPath));
    }

    [Fact]
    public void Skips_packages_already_installed_at_compatible_format_version()
    {
        var existingDir = Path.Combine(_packagesDir, ".staging", "existing");
        Directory.CreateDirectory(existingDir);
        File.WriteAllText(Path.Combine(existingDir, "jmdict.db"), "newer-version");
        _store.CommitStagedPackage(AssetPackageIds.Jmdict, 1, "2.0.0", new string('a', 64), 13, existingDir);

        WriteFiles(_appBaseDir, "jmdict.db");
        var migrator = new LegacyAssetMigrator(_store, _appBaseDir, _legacyLocalDir);
        var migrated = migrator.MigrateLegacyAssets();

        Assert.DoesNotContain(AssetPackageIds.Jmdict, migrated);
        Assert.Equal("2.0.0", _store.GetInstalled(AssetPackageIds.Jmdict)?.Version);
    }

    private static void WriteFiles(string root, params string[] relativePaths)
    {
        foreach (var relative in relativePaths)
        {
            var full = Path.Combine(root, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, $"fixture-{relative}");
        }
    }
}
