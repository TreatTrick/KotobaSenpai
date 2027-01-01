using System.IO;
using KotobaSenpai.Core.Assets;
using KotobaSenpai.Platform.Windows.Assets;

namespace KotobaSenpai.Platform.Windows.Ocr.NdlocrLite;

/// <summary>Pinned NDLOCR-Lite v2 asset descriptor with download URL, expected SHA-256 hex digest, and maximum download size.</summary>
public sealed record NdlocrLiteModelAsset(
    string FileName,
    string DownloadUrl,
    string Sha256,
    long MaxBytes = NdlocrLiteModelAssets.DefaultMaxModelBytes);

/// <summary>Availability snapshot for optional on-demand NDLOCR-Lite v2 ONNX weights.</summary>
public sealed record NdlocrLiteModelStatus(
    string ModelDirectory,
    bool IsAvailable,
    IReadOnlyList<string> MissingFiles)
{
    public string BuildSetupGuidance()
    {
        if (IsAvailable)
            return $"NDLOCR-Lite models are ready in '{ModelDirectory}'.";

        var missing = string.Join(", ", MissingFiles);
        return $"NDLOCR-Lite vertical OCR model files are missing in '{ModelDirectory}': {missing}. "
            + $"Install them from Settings or download the pinned v2 assets from {NdlocrLiteModelAssets.SourceRepositoryUrl} "
            + $"(or set {NdlocrLiteModelAssets.ModelDirEnvironmentVariable} to their directory). "
            + $"License notice: {NdlocrLiteModelAssets.LicenseSummary}";
    }
}

/// <summary>
/// Pinned NDLOCR-Lite v2 model path and digest contract for vertical Japanese OCR.
/// Binary <c>.onnx</c> weights and <c>NDLmoji.yaml</c> are intentionally never committed to git.
/// </summary>
public static class NdlocrLiteModelAssets
{
    public const string ModelDirEnvironmentVariable = "KOTOBA_NDLOCR_MODEL_DIR";
    public const string SourceRepositoryUrl = "https://github.com/ndl-lab/ndlocr-lite";
    public const string UpstreamCommit = "339d8e458774f8f63b833135df16ccae500eb04a";
    public const string BaseModelUrl = "https://lab.ndl.go.jp/dataset/ndlocr-lite/onnx/v2/";
    public const string LicenseSummary =
        "NDLOCR-Lite is distributed under CC BY 4.0; its layout model is distilled from Meta DINOv3 — "
        + "preserve upstream attribution and downstream license notices when redistributing.";

    public const string DetectionModelFileName = "deim-s-1024x1024-261124.onnx";
    public const string DetectionModelSha256 = "F9A41C8453DD687F370BEE199FD6D47ECF583CC14F1D839A0B416DB39B356E8C";

    public const string RecognitionModel100FileName = "parseq-ndl-24x768-100-tiny-153epoch-261124.onnx";
    public const string RecognitionModel100Sha256 = "06462B0DBD5B0B8508545C8C3D485CF20DBF4FFA652FE145E69C9E7457080602";

    public const string CharsetFileName = "NDLmoji.yaml";
    public const string CharsetDownloadUrl =
        "https://raw.githubusercontent.com/ndl-lab/ndlocr-lite/" + UpstreamCommit + "/src/config/" + CharsetFileName;
    public const string CharsetSha256 = "F6AD5A2DE444B495155866AF811CF1A98309DCAE3225DB802767EA531A2DC529";

    public const string RecognitionModel30FileName = "parseq-ndl-24x256-30-tiny-499epoch-261124.onnx";
    public const string RecognitionModel30Sha256 = "063EC5B3201BCE79D56C3AD73B5726CF76EC6A82F42E11A89466AE683755296C";

    public const string RecognitionModel50FileName = "parseq-ndl-24x384-50-tiny-278epoch-261124.onnx";
    public const string RecognitionModel50Sha256 = "D3DD9E7733AEFF5C9F50687C7DA6E8D01915A0BF07CFBFEFE1D9AC58241C61471";

    public const long DefaultMaxModelBytes = 128L * 1024 * 1024;
    public const long DefaultMaxCharsetBytes = 1L * 1024 * 1024;

    /// <summary>Required pinned assets downloaded and SHA-256 verified by the installer and script.</summary>
    public static readonly IReadOnlyList<NdlocrLiteModelAsset> RequiredAssets =
    [
        new(DetectionModelFileName, BaseModelUrl + DetectionModelFileName, DetectionModelSha256, DefaultMaxModelBytes),
        new(RecognitionModel100FileName, BaseModelUrl + RecognitionModel100FileName, RecognitionModel100Sha256, DefaultMaxModelBytes),
        new(CharsetFileName, CharsetDownloadUrl, CharsetSha256, DefaultMaxCharsetBytes),
    ];

    /// <summary>Optional cascade recognition models auto-detected when present alongside the required files.</summary>
    public static readonly IReadOnlyList<NdlocrLiteModelAsset> OptionalAssets =
    [
        new(RecognitionModel30FileName, BaseModelUrl + RecognitionModel30FileName, RecognitionModel30Sha256, DefaultMaxModelBytes),
        new(RecognitionModel50FileName, BaseModelUrl + RecognitionModel50FileName, RecognitionModel50Sha256, DefaultMaxModelBytes),
    ];

    /// <summary>Required filenames expected inside the resolved NDLOCR-Lite directory.</summary>
    public static readonly IReadOnlyList<string> RequiredModelFiles =
    [
        DetectionModelFileName,
        RecognitionModel100FileName,
        CharsetFileName,
    ];

    public static string BundledDirectory => Path.Combine(AppContext.BaseDirectory, "Models", "ndlocr-lite");

    public static string UserInstallDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "KotobaSenpai",
        "Models",
        "ndlocr-lite");

    public static bool HasRequiredFiles(string? directory)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
            return false;

        return RequiredModelFiles.All(file => File.Exists(Path.Combine(directory, file)));
    }

    /// <summary>
    /// Resolves the NDLOCR-Lite model directory with priority:
    /// explicit directory &gt; <c>KOTOBA_NDLOCR_MODEL_DIR</c> &gt; compatible store package &gt; bundled directory (when complete) &gt; user LocalAppData directory.
    /// </summary>
    public static string ResolveModelDirectory(string? explicitDirectory = null)
        => ResolveModelDirectory(explicitDirectory, store: null);

    public static string ResolveModelDirectory(string? explicitDirectory, IAssetPackageStore? store)
        => ResolveModelDirectory(explicitDirectory, store, BundledDirectory, UserInstallDirectory);

    internal static string ResolveModelDirectory(
        string? explicitDirectory,
        IAssetPackageStore? store,
        string bundledDirectory,
        string userInstallDirectory)
    {
        if (!string.IsNullOrWhiteSpace(explicitDirectory))
            return Path.GetFullPath(explicitDirectory);

        var overrideDir = Environment.GetEnvironmentVariable(ModelDirEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(overrideDir))
            return Path.GetFullPath(overrideDir);

        var fromStore = AssetPathResolution.ResolveCompatiblePackageDirectory(
            store,
            AssetPackageIds.OcrVerticalNdlocr,
            HasRequiredFiles);
        if (fromStore is not null)
            return fromStore;

        // Once managed via migration or explicitly uninstalled, never fall back to stale legacy directories.
        if (store is not null
            && (store.HasBeenMigrated(AssetPackageIds.OcrVerticalNdlocr)
                || store.IsUninstalled(AssetPackageIds.OcrVerticalNdlocr)))
        {
            return Path.Combine(store.RootDirectory, AssetPackageIds.OcrVerticalNdlocr);
        }

        if (HasRequiredFiles(bundledDirectory))
            return bundledDirectory;

        return userInstallDirectory;
    }

    public static NdlocrLiteModelStatus CheckAvailability(string? explicitDirectory = null)
        => CheckAvailability(explicitDirectory, store: null);

    public static NdlocrLiteModelStatus CheckAvailability(string? explicitDirectory, IAssetPackageStore? store)
        => CheckAvailability(explicitDirectory, store, BundledDirectory, UserInstallDirectory);

    internal static NdlocrLiteModelStatus CheckAvailability(
        string? explicitDirectory,
        IAssetPackageStore? store,
        string bundledDirectory,
        string userInstallDirectory)
    {
        var dir = ResolveModelDirectory(explicitDirectory, store, bundledDirectory, userInstallDirectory);
        var missing = RequiredModelFiles
            .Where(file => !File.Exists(Path.Combine(dir, file)))
            .ToArray();
        return new NdlocrLiteModelStatus(dir, missing.Length == 0, missing);
    }
}
