using System.IO;
using KotobaSenpai.Platform.Windows.Ocr.MeikiOcr;
using KotobaSenpai.Platform.Windows.Ocr.NdlocrLite;
using KotobaSenpai.Platform.Windows.Speech;

namespace KotobaSenpai.Platform.Windows.Tests;

[Flags]
internal enum TestAssetRequirement
{
    None = 0,
    UniDic = 1 << 0,
    Jmdict = 1 << 1,
    PitchAccent = 1 << 2,
    MeikiOcr = 1 << 3,
    PpOcrV5 = 1 << 4,
    PitchAccentModel = 1 << 5,
    PitchTrainerParityFixtures = 1 << 6,
    PitchTrainerGalgameEval = 1 << 7,
    VoicevoxNemo = 1 << 8,
    NdlocrLite = 1 << 9,

    DictionaryPipeline = UniDic | Jmdict | PitchAccent,
}

internal static class TestAssetLocator
{
    private const string MeikiDetectModelFileName = "meiki.text.detect.v0.1.960x544.onnx";
    private const string MeikiRecognitionModelFileName = "meiki.text.rec.v0.960x32.onnx";
    private const string PitchAccentModelFileName = "pitch-accent.onnx";
    private const string PitchAccentVocabFileName = "vocab.json";
    private const string PitchAccentConfigFileName = "model_config.json";

    private const TestAssetRequirement LocalTrainerOnlyAssets =
        TestAssetRequirement.PitchAccentModel
        | TestAssetRequirement.PitchTrainerParityFixtures
        | TestAssetRequirement.PitchTrainerGalgameEval;

    internal static string? TryResolveUniDic()
    {
        var env = Environment.GetEnvironmentVariable("KOTOBA_UNIDIC_DIR");
        if (!string.IsNullOrWhiteSpace(env))
        {
            var fullPath = Path.GetFullPath(env);
            if (HasUniDicFiles(fullPath))
                return fullPath;
        }

        var localAppData = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "KotobaSenpai",
            "UniDic",
            "dicdir");
        if (HasUniDicFiles(localAppData))
            return localAppData;

        const string dokiDir = @"C:\Program Files (x86)\DokiDokiDict\_internal\unidic\dicdir";
        return HasUniDicFiles(dokiDir) ? dokiDir : null;
    }

    internal static string? TryResolveDictionaryAsset(string fileName)
    {
        var besideAssembly = Path.Combine(AppContext.BaseDirectory, fileName);
        if (File.Exists(besideAssembly))
            return besideAssembly;

        return TryFindRepoRelativeFile("src", "KotobaSenpai.App", "Assets", "Dictionary", fileName);
    }

    internal static string? TryResolveMeikiModelDirectory()
        => ResolveModelDirectoryMatching(HasMeikiModels);

    internal static string? TryResolvePpOcrV5ModelDirectory()
        => ResolveModelDirectoryMatching(HasPpOcrV5Assets);

    internal static string? TryResolveNdlocrLiteModelDirectory()
    {
        var env = Environment.GetEnvironmentVariable(NdlocrLiteModelAssets.ModelDirEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(env))
        {
            var fullPath = Path.GetFullPath(env);
            if (NdlocrLiteModelAssets.HasRequiredFiles(fullPath))
                return fullPath;
        }

        if (NdlocrLiteModelAssets.HasRequiredFiles(NdlocrLiteModelAssets.BundledDirectory))
            return NdlocrLiteModelAssets.BundledDirectory;

        var repoDir = TryFindRepoRelativeDirectory("src", "KotobaSenpai.Platform.Windows", "Models", "ndlocr-lite");
        return NdlocrLiteModelAssets.HasRequiredFiles(repoDir) ? repoDir : null;
    }

    internal static bool HasMeikiModels(string? directory)
        => !string.IsNullOrWhiteSpace(directory)
            && File.Exists(Path.Combine(directory, MeikiDetectModelFileName))
            && File.Exists(Path.Combine(directory, MeikiRecognitionModelFileName));

    internal static bool HasPpOcrV5Assets(string? directory)
        => !string.IsNullOrWhiteSpace(directory)
            && File.Exists(Path.Combine(directory, PpOcrV5LineRecognizer.ModelFileName))
            && File.Exists(Path.Combine(directory, PpOcrV5LineRecognizer.DictionaryFileName));

    internal static string? TryResolvePitchModelDir()
    {
        var besideAssembly = Path.Combine(AppContext.BaseDirectory, "Models", "pitch-accent");
        if (HasPitchAccentModelFiles(besideAssembly))
            return besideAssembly;

        var repoDir = TryFindRepoRelativeDirectory("src", "KotobaSenpai.Platform.Windows", "Models", "pitch-accent");
        return HasPitchAccentModelFiles(repoDir) ? repoDir : null;
    }

    internal static string? TryResolveVoicevoxNemoDir()
    {
        if (VoicevoxAssetPaths.TryResolveAvailableDirectory(null, out var resolved))
            return resolved;

        var repoDir = TryFindRepoRelativeDirectory("src", "KotobaSenpai.Platform.Windows", "Models", "tts");
        return VoicevoxAssetPaths.HasRequiredAssets(repoDir) ? repoDir : null;
    }

    internal static string? TryFindRepoRelativeFile(params string[] segments)
    {
        var root = FindRepositoryRoot();
        if (root is null)
            return null;

        var candidate = Path.Combine([root, .. segments]);
        return File.Exists(candidate) ? candidate : null;
    }

    internal static string? TryFindRepoRelativeDirectory(params string[] segments)
    {
        var root = FindRepositoryRoot();
        if (root is null)
            return null;

        var candidate = Path.Combine([root, .. segments]);
        return Directory.Exists(candidate) ? candidate : null;
    }

    internal static string? GetSkipReason(TestAssetRequirement required)
    {
        var missing = new List<string>();

        if (required.HasFlag(TestAssetRequirement.UniDic) && TryResolveUniDic() is null)
            missing.Add("UniDic");
        if (required.HasFlag(TestAssetRequirement.Jmdict) && TryResolveDictionaryAsset("jmdict.db") is null)
            missing.Add("jmdict.db");
        if (required.HasFlag(TestAssetRequirement.PitchAccent) && TryResolveDictionaryAsset("pitch-accent.db") is null)
            missing.Add("pitch-accent.db");
        if (required.HasFlag(TestAssetRequirement.MeikiOcr) && TryResolveMeikiModelDirectory() is null)
            missing.Add("MeikiOcr");
        if (required.HasFlag(TestAssetRequirement.PpOcrV5) && TryResolvePpOcrV5ModelDirectory() is null)
            missing.Add("PpOcrV5");
        if (required.HasFlag(TestAssetRequirement.PitchAccentModel) && TryResolvePitchModelDir() is null)
            missing.Add("PitchAccentModel");
        if (required.HasFlag(TestAssetRequirement.PitchTrainerParityFixtures)
            && TryFindRepoRelativeFile("tools", "PitchAccentModelTrainer", "artifacts", "export", "parity_fixtures.json") is null)
            missing.Add("PitchTrainerParityFixtures");
        if (required.HasFlag(TestAssetRequirement.PitchTrainerGalgameEval)
            && TryFindRepoRelativeFile("tools", "PitchAccentModelTrainer", "data", "processed", "galgame_eval_150.jsonl") is null)
            missing.Add("PitchTrainerGalgameEval");
        if (required.HasFlag(TestAssetRequirement.VoicevoxNemo) && TryResolveVoicevoxNemoDir() is null)
            missing.Add("VoicevoxNemo");
        if (required.HasFlag(TestAssetRequirement.NdlocrLite) && TryResolveNdlocrLiteModelDirectory() is null)
            missing.Add("NdlocrLite");

        if (missing.Count == 0)
            return null;

        // In CI asset-backed jobs, force CI-preparable tests to execute and fail hard if asset staging broke.
        if (IsCiAssetEnforcementEnabled() && (required & LocalTrainerOnlyAssets) == TestAssetRequirement.None)
            return null;

        return $"Missing required test assets: {string.Join(", ", missing)}. Run scripts/Prepare-*.ps1 or set KOTOBA_UNIDIC_DIR / KOTOBA_MEIKIOCR_MODEL_DIR / KOTOBA_NDLOCR_MODEL_DIR.";
    }

    private static string? ResolveModelDirectoryMatching(Func<string?, bool> predicate)
    {
        var env = Environment.GetEnvironmentVariable("KOTOBA_MEIKIOCR_MODEL_DIR");
        if (!string.IsNullOrWhiteSpace(env))
        {
            var fullPath = Path.GetFullPath(env);
            if (predicate(fullPath))
                return fullPath;
        }

        var besideAssembly = Path.Combine(AppContext.BaseDirectory, "Models");
        if (predicate(besideAssembly))
            return besideAssembly;

        var repoDir = TryFindRepoRelativeDirectory("src", "KotobaSenpai.Platform.Windows", "Models");
        return predicate(repoDir) ? repoDir : null;
    }

    private static string? FindRepositoryRoot()
    {
        // Stop at the first ancestor containing a .git directory or worktree pointer file so a worktree
        // never leaks outward into the enclosing repository checkout.
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var gitPath = Path.Combine(dir.FullName, ".git");
            if (Directory.Exists(gitPath) || File.Exists(gitPath))
                return dir.FullName;
        }
        return null;
    }

    private static bool IsCiAssetEnforcementEnabled()
    {
        var value = Environment.GetEnvironmentVariable("KOTOBA_REQUIRE_CI_ASSETS");
        return string.Equals(value, "1", StringComparison.Ordinal)
            || string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
    }

    private static bool HasUniDicFiles(string directory)
        => Directory.Exists(directory)
            && (File.Exists(Path.Combine(directory, "dicrc")) || File.Exists(Path.Combine(directory, "sys.dic")));

    private static bool HasPitchAccentModelFiles(string? directory)
        => !string.IsNullOrWhiteSpace(directory)
            && File.Exists(Path.Combine(directory, PitchAccentModelFileName))
            && File.Exists(Path.Combine(directory, PitchAccentVocabFileName))
            && File.Exists(Path.Combine(directory, PitchAccentConfigFileName));
}

internal sealed class RequiresAssetsFactAttribute : FactAttribute
{
    public RequiresAssetsFactAttribute(TestAssetRequirement required)
    {
        Skip = TestAssetLocator.GetSkipReason(required);
    }
}

internal sealed class RequiresAssetsTheoryAttribute : TheoryAttribute
{
    public RequiresAssetsTheoryAttribute(TestAssetRequirement required)
    {
        Skip = TestAssetLocator.GetSkipReason(required);
    }
}
