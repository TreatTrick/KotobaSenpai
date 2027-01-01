using System.Security.Cryptography;
using System.Text;
using KotobaSenpai.Core.Assets;
using KotobaSenpai.Core.Japanese;
using KotobaSenpai.Platform.Windows.Speech;

namespace KotobaSenpai.Platform.Windows.Assets;

/// <summary>
/// Idempotently migrates verified v1.4.0 assets from <c>AppContext.BaseDirectory</c> and legacy
/// <c>%LocalAppData%\KotobaSenpai\</c> folders into the versioned package store.
/// Never deletes files from <c>AppContext.BaseDirectory</c> and leaves bundled VOICEVOX native DLLs untouched.
/// </summary>
public sealed class LegacyAssetMigrator : IAssetMigrationService
{
    private const int LegacyFormatVersion = 1;

    private static readonly HashSet<string> ExcludedVoicevoxNativeDlls = new(StringComparer.OrdinalIgnoreCase)
    {
        VoicevoxAssetPaths.CoreDllFileName,
        VoicevoxAssetPaths.OnnxRuntimeDllFileName,
    };

    private readonly IAssetPackageStore _store;
    private readonly string _appBaseDirectory;
    private readonly string _legacyLocalAppDataDirectory;
    private readonly string _expectedUniDicZipSha256;

    public LegacyAssetMigrator(IAssetPackageStore store)
        : this(store, appBaseDirectory: null, legacyLocalAppDataDirectory: null)
    {
    }

    public LegacyAssetMigrator(
        IAssetPackageStore store,
        string? appBaseDirectory,
        string? legacyLocalAppDataDirectory)
        : this(store, appBaseDirectory, legacyLocalAppDataDirectory, UniDicAssets.Sha256)
    {
    }

    internal LegacyAssetMigrator(
        IAssetPackageStore store,
        string? appBaseDirectory,
        string? legacyLocalAppDataDirectory,
        string expectedUniDicZipSha256)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _appBaseDirectory = string.IsNullOrWhiteSpace(appBaseDirectory)
            ? AppContext.BaseDirectory
            : Path.GetFullPath(appBaseDirectory);
        _legacyLocalAppDataDirectory = string.IsNullOrWhiteSpace(legacyLocalAppDataDirectory)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KotobaSenpai")
            : Path.GetFullPath(legacyLocalAppDataDirectory);
        _expectedUniDicZipSha256 = expectedUniDicZipSha256;
    }

    public IReadOnlyList<string> MigrateLegacyAssets()
    {
        var migrated = new List<string>();

        if (TryMigrateIfNeeded(AssetPackageIds.UniDic, TryStageUniDic))
            migrated.Add(AssetPackageIds.UniDic);
        if (TryMigrateIfNeeded(AssetPackageIds.Jmdict, TryStageJmdict))
            migrated.Add(AssetPackageIds.Jmdict);
        if (TryMigrateIfNeeded(AssetPackageIds.PitchAccentDict, TryStagePitchAccentDict))
            migrated.Add(AssetPackageIds.PitchAccentDict);
        if (TryMigrateIfNeeded(AssetPackageIds.PitchAccentModel, TryStagePitchAccentModel))
            migrated.Add(AssetPackageIds.PitchAccentModel);
        if (TryMigrateIfNeeded(AssetPackageIds.OcrMeikiDetect, TryStageOcrModelsFromAppBase))
            migrated.Add(AssetPackageIds.OcrMeikiDetect);
        if (TryMigrateIfNeeded(AssetPackageIds.OcrMeikiRec, TryStageOcrModelsFromAppBase))
            migrated.Add(AssetPackageIds.OcrMeikiRec);
        if (TryMigrateIfNeeded(AssetPackageIds.OcrPpOcrV5, TryStageOcrModelsFromAppBase))
            migrated.Add(AssetPackageIds.OcrPpOcrV5);
        if (TryMigrateIfNeeded(AssetPackageIds.TtsOpenJtalkDic, TryStageOpenJtalkDic))
            migrated.Add(AssetPackageIds.TtsOpenJtalkDic);
        if (TryMigrateIfNeeded(AssetPackageIds.TtsVoicevoxNemo, TryStageVoicevoxNemoVvm))
            migrated.Add(AssetPackageIds.TtsVoicevoxNemo);
        if (TryMigrateIfNeeded(AssetPackageIds.OcrVerticalNdlocr, TryStageNdlocrLite))
            migrated.Add(AssetPackageIds.OcrVerticalNdlocr);

        return migrated;
    }

    private bool TryMigrateIfNeeded(
        string packageId,
        Func<AssetPackageDefinition, string, bool> stageAction)
    {
        var definition = AssetCatalogRegistry.GetDefinition(packageId);
        if (definition.SupportedFormatVersion != LegacyFormatVersion)
            return false;

        var existing = _store.GetInstalled(packageId);
        if (existing is not null && existing.FormatVersion == LegacyFormatVersion)
            return false;

        // Never resurrect packages that were already migrated once or explicitly uninstalled by the user.
        if (_store.HasBeenMigrated(packageId) || _store.IsUninstalled(packageId))
            return false;

        var stagingRoot = Path.Combine(_store.RootDirectory, ".staging");
        Directory.CreateDirectory(stagingRoot);
        var stagingDir = Path.Combine(stagingRoot, $"migrate-{packageId}-{Guid.NewGuid():N}");

        try
        {
            if (!stageAction(definition, stagingDir))
            {
                TryDeleteDirectory(stagingDir);
                return false;
            }

            if (!HasAllRequiredFiles(stagingDir, definition.RequiredFiles))
            {
                TryDeleteDirectory(stagingDir);
                return false;
            }

            var (sha256, sizeBytes) = ComputeDirectoryDigestAndSize(stagingDir);
            _store.CommitStagedPackage(
                definition.Id,
                LegacyFormatVersion,
                definition.LegacyBaselineVersion,
                sha256,
                sizeBytes,
                stagingDir);
            _store.MarkMigrated(definition.Id);
            return true;
        }
        catch (Exception)
        {
            TryDeleteDirectory(stagingDir);
            return false;
        }
    }

    private bool TryStageUniDic(AssetPackageDefinition definition, string stagingDir)
    {
        var legacyDicDir = Path.Combine(_legacyLocalAppDataDirectory, "unidic", "dicdir");
        if (HasAllRequiredFiles(legacyDicDir, definition.RequiredFiles))
        {
            CopyDirectoryRecursive(legacyDicDir, stagingDir, excludedFileNames: null);
            return true;
        }

        var bundledZip = Path.Combine(_appBaseDirectory, "Assets", "UniDic", UniDicAssets.ArchiveFileName);
        if (!File.Exists(bundledZip))
            return false;

        string actualHash;
        using (var zipStream = File.OpenRead(bundledZip))
        {
            actualHash = Convert.ToHexStringLower(SHA256.HashData(zipStream));
        }

        if (!string.Equals(actualHash, _expectedUniDicZipSha256, StringComparison.OrdinalIgnoreCase))
            return false;

        // Real unidic-3.1.0.zip nests files under a unidic/ subdirectory; extract safely and locate the dict root.
        var extractDir = $"{stagingDir}.extract";
        try
        {
            DualSourceAssetDownloader.ExtractArchiveSafely(
                bundledZip,
                extractDir,
                definition,
                requireAllRequiredFilesAtRoot: false,
                cancellationToken: CancellationToken.None);

            var dicRoot = LocateRequiredFilesDirectory(extractDir, definition.RequiredFiles);
            if (dicRoot is null)
                return false;

            if (string.Equals(
                    Path.GetFullPath(dicRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                    Path.GetFullPath(extractDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                    StringComparison.OrdinalIgnoreCase))
            {
                Directory.Move(extractDir, stagingDir);
            }
            else
            {
                Directory.Move(dicRoot, stagingDir);
            }
            return true;
        }
        finally
        {
            TryDeleteDirectory(extractDir);
        }
    }

    private static string? LocateRequiredFilesDirectory(string extractDir, IReadOnlyList<string> requiredFiles)
    {
        if (HasAllRequiredFiles(extractDir, requiredFiles))
            return extractDir;

        foreach (var subDir in Directory.EnumerateDirectories(extractDir))
        {
            if (HasAllRequiredFiles(subDir, requiredFiles))
                return subDir;
        }
        return null;
    }

    private bool TryStageJmdict(AssetPackageDefinition definition, string stagingDir)
    {
        var sourceDb = Path.Combine(_appBaseDirectory, "jmdict.db");
        if (!File.Exists(sourceDb))
            return false;

        Directory.CreateDirectory(stagingDir);
        File.Copy(sourceDb, Path.Combine(stagingDir, "jmdict.db"), overwrite: true);

        CopyOptionalFile(Path.Combine(_appBaseDirectory, "Assets", "Dictionary", "JMdict-NOTICE.txt"), stagingDir);
        CopyOptionalFile(Path.Combine(_appBaseDirectory, "Assets", "Dictionary", "JMdict-LICENSE.txt"), stagingDir);
        CopyOptionalFile(Path.Combine(_appBaseDirectory, "JMdict-NOTICE.txt"), stagingDir);
        CopyOptionalFile(Path.Combine(_appBaseDirectory, "JMdict-LICENSE.txt"), stagingDir);
        return true;
    }

    private bool TryStagePitchAccentDict(AssetPackageDefinition definition, string stagingDir)
    {
        var sourceDb = Path.Combine(_appBaseDirectory, "pitch-accent.db");
        if (!File.Exists(sourceDb))
            return false;

        Directory.CreateDirectory(stagingDir);
        File.Copy(sourceDb, Path.Combine(stagingDir, "pitch-accent.db"), overwrite: true);

        CopyOptionalFile(Path.Combine(_appBaseDirectory, "Assets", "Dictionary", "Kanjium-NOTICE.txt"), stagingDir);
        CopyOptionalFile(Path.Combine(_appBaseDirectory, "Assets", "Dictionary", "Kanjium-LICENSE.txt"), stagingDir);
        CopyOptionalFile(Path.Combine(_appBaseDirectory, "Kanjium-NOTICE.txt"), stagingDir);
        CopyOptionalFile(Path.Combine(_appBaseDirectory, "Kanjium-LICENSE.txt"), stagingDir);
        return true;
    }

    private bool TryStagePitchAccentModel(AssetPackageDefinition definition, string stagingDir)
    {
        var modelDir = Path.Combine(_appBaseDirectory, "Models", "pitch-accent");
        if (!HasAllRequiredFiles(modelDir, definition.RequiredFiles))
            return false;

        Directory.CreateDirectory(stagingDir);
        foreach (var fileName in definition.RequiredFiles)
        {
            File.Copy(
                Path.Combine(modelDir, fileName),
                Path.Combine(stagingDir, fileName),
                overwrite: true);
        }

        CopyOptionalFile(Path.Combine(_appBaseDirectory, "Assets", "Dictionary", "Kanjium-NOTICE.txt"), stagingDir);
        CopyOptionalFile(Path.Combine(_appBaseDirectory, "Assets", "Dictionary", "Kanjium-LICENSE.txt"), stagingDir);
        CopyOptionalFile(Path.Combine(_appBaseDirectory, "Kanjium-NOTICE.txt"), stagingDir);
        CopyOptionalFile(Path.Combine(_appBaseDirectory, "Kanjium-LICENSE.txt"), stagingDir);
        return true;
    }

    private bool TryStageOcrModelsFromAppBase(AssetPackageDefinition definition, string stagingDir)
    {
        var modelsDir = Path.Combine(_appBaseDirectory, "Models");
        if (!HasAllRequiredFiles(modelsDir, definition.RequiredFiles))
            return false;

        Directory.CreateDirectory(stagingDir);
        foreach (var fileName in definition.RequiredFiles)
        {
            File.Copy(
                Path.Combine(modelsDir, fileName),
                Path.Combine(stagingDir, fileName),
                overwrite: true);
        }
        return true;
    }

    private bool TryStageOpenJtalkDic(AssetPackageDefinition definition, string stagingDir)
    {
        var legacyUserDir = Path.Combine(_legacyLocalAppDataDirectory, "tts");
        if (HasAllRequiredFiles(legacyUserDir, definition.RequiredFiles))
        {
            CopyOpenJtalkDicDirectory(legacyUserDir, stagingDir);
            return true;
        }

        var bundledDir = Path.Combine(_appBaseDirectory, "Models", "tts");
        if (HasAllRequiredFiles(bundledDir, definition.RequiredFiles))
        {
            CopyOpenJtalkDicDirectory(bundledDir, stagingDir);
            return true;
        }

        return false;
    }

    private static void CopyOpenJtalkDicDirectory(string sourceDir, string stagingDir)
    {
        Directory.CreateDirectory(stagingDir);
        var dicSource = Path.Combine(sourceDir, VoicevoxAssetPaths.OpenJtalkDicDirectoryName);
        if (Directory.Exists(dicSource))
        {
            CopyDirectoryRecursive(
                dicSource,
                Path.Combine(stagingDir, VoicevoxAssetPaths.OpenJtalkDicDirectoryName),
                ExcludedVoicevoxNativeDlls);
        }
    }

    private bool TryStageVoicevoxNemoVvm(AssetPackageDefinition definition, string stagingDir)
    {
        var legacyUserDir = Path.Combine(_legacyLocalAppDataDirectory, "tts");
        if (HasAllRequiredFiles(legacyUserDir, definition.RequiredFiles))
        {
            CopyVoicevoxNemoFiles(legacyUserDir, stagingDir);
            return true;
        }

        var bundledDir = Path.Combine(_appBaseDirectory, "Models", "tts");
        if (HasAllRequiredFiles(bundledDir, definition.RequiredFiles))
        {
            CopyVoicevoxNemoFiles(bundledDir, stagingDir);
            return true;
        }

        return false;
    }

    private static void CopyVoicevoxNemoFiles(string sourceDir, string stagingDir)
    {
        Directory.CreateDirectory(stagingDir);
        var vvmSource = Path.Combine(sourceDir, VoicevoxAssetPaths.NemoVvmFileName);
        if (File.Exists(vvmSource))
            File.Copy(vvmSource, Path.Combine(stagingDir, VoicevoxAssetPaths.NemoVvmFileName), overwrite: true);

        CopyOptionalFile(Path.Combine(sourceDir, VoicevoxAssetPaths.OnnxRuntimeTermsFileName), stagingDir);
    }

    private bool TryStageNdlocrLite(AssetPackageDefinition definition, string stagingDir)
    {
        var legacyUserDir = Path.Combine(_legacyLocalAppDataDirectory, "Models", "ndlocr-lite");
        if (HasAllRequiredFiles(legacyUserDir, definition.RequiredFiles))
        {
            CopyDirectoryRecursive(legacyUserDir, stagingDir, excludedFileNames: null);
            return true;
        }

        var bundledDir = Path.Combine(_appBaseDirectory, "Models", "ndlocr-lite");
        if (HasAllRequiredFiles(bundledDir, definition.RequiredFiles))
        {
            CopyDirectoryRecursive(bundledDir, stagingDir, excludedFileNames: null);
            return true;
        }

        return false;
    }

    private static bool HasAllRequiredFiles(string directory, IReadOnlyList<string> requiredFiles)
    {
        if (!Directory.Exists(directory))
            return false;

        foreach (var file in requiredFiles)
        {
            var path = Path.Combine(directory, file.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(path))
                return false;
        }
        return true;
    }

    private static void CopyOptionalFile(string sourcePath, string destinationDir)
    {
        if (!File.Exists(sourcePath))
            return;

        File.Copy(sourcePath, Path.Combine(destinationDir, Path.GetFileName(sourcePath)), overwrite: true);
    }

    private static void CopyDirectoryRecursive(
        string sourceDir,
        string destinationDir,
        HashSet<string>? excludedFileNames)
    {
        Directory.CreateDirectory(destinationDir);
        foreach (var file in Directory.EnumerateFiles(sourceDir))
        {
            var fileName = Path.GetFileName(file);
            if (excludedFileNames is not null && excludedFileNames.Contains(fileName))
                continue;

            File.Copy(file, Path.Combine(destinationDir, fileName), overwrite: true);
        }

        foreach (var subDir in Directory.EnumerateDirectories(sourceDir))
        {
            CopyDirectoryRecursive(
                subDir,
                Path.Combine(destinationDir, Path.GetFileName(subDir)),
                excludedFileNames);
        }
    }

    private static (string Sha256Hex, long TotalBytes) ComputeDirectoryDigestAndSize(string directory)
    {
        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long totalBytes = 0;

        var files = Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
            .Select(full => (FullPath: full, Relative: Path.GetRelativePath(directory, full).Replace('\\', '/')))
            .OrderBy(item => item.Relative, StringComparer.Ordinal);

        var buffer = new byte[64 * 1024];
        foreach (var (fullPath, relative) in files)
        {
            var nameBytes = Encoding.UTF8.GetBytes(relative + "\n");
            hasher.AppendData(nameBytes);

            using var stream = File.OpenRead(fullPath);
            int read;
            while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                hasher.AppendData(buffer.AsSpan(0, read));
                totalBytes += read;
            }
        }

        return (Convert.ToHexStringLower(hasher.GetHashAndReset()), totalBytes);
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
}
