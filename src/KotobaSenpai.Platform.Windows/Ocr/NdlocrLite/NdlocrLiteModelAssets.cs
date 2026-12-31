using System.IO;

namespace KotobaSenpai.Platform.Windows.Ocr.NdlocrLite;

/// <summary>Availability snapshot for optional on-demand NDLOCR-Lite ONNX weights.</summary>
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
            + $"Download the optional ONNX weights from {NdlocrLiteModelAssets.SourceRepositoryUrl} "
            + $"(or set {NdlocrLiteModelAssets.ModelDirEnvironmentVariable} to their directory). "
            + $"License notice: {NdlocrLiteModelAssets.LicenseSummary}";
    }
}

/// <summary>
/// On-demand model path contract for NDLOCR-Lite vertical Japanese OCR.
/// Binary <c>.onnx</c> weights are intentionally never committed to git.
/// </summary>
public static class NdlocrLiteModelAssets
{
    public const string ModelDirEnvironmentVariable = "KOTOBA_NDLOCR_MODEL_DIR";
    public const string SourceRepositoryUrl = "https://github.com/ndl-lab/ndlocr-lite";
    public const string LicenseSummary =
        "NDLOCR-Lite is distributed under CC BY 4.0; its layout model is distilled from Meta DINOv3 — "
        + "preserve upstream attribution and downstream license notices when redistributing.";

    /// <summary>Required ONNX model filenames expected inside the resolved NDLOCR-Lite directory.</summary>
    public static readonly IReadOnlyList<string> RequiredModelFiles =
    [
        "deim-s-1024x1024.onnx",
        "parseq-ndl-16x256-30-tiny-192epoch-tegaki3.onnx",
    ];

    public static string ResolveModelDirectory(string? explicitDirectory = null)
    {
        if (!string.IsNullOrWhiteSpace(explicitDirectory))
            return Path.GetFullPath(explicitDirectory);

        var overrideDir = Environment.GetEnvironmentVariable(ModelDirEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(overrideDir))
            return Path.GetFullPath(overrideDir);

        return Path.Combine(AppContext.BaseDirectory, "Models", "ndlocr-lite");
    }

    public static NdlocrLiteModelStatus CheckAvailability(string? explicitDirectory = null)
    {
        var dir = ResolveModelDirectory(explicitDirectory);
        var missing = RequiredModelFiles
            .Where(file => !File.Exists(Path.Combine(dir, file)))
            .ToArray();
        return new NdlocrLiteModelStatus(dir, missing.Length == 0, missing);
    }
}
