namespace KotobaSenpai.Core.Ocr;

public enum NdlocrLiteInstallStage
{
    Downloading,
    Verifying,
    Installing,
    Completed,
}

public sealed record NdlocrLiteInstallProgress(
    NdlocrLiteInstallStage Stage,
    double? ProgressPercent);

/// <summary>Port for downloading and SHA-256-verifying required NDLOCR-Lite v2 vertical OCR assets.</summary>
public interface INdlocrLiteModelInstaller
{
    event EventHandler? AvailabilityChanged;

    bool IsInstalled { get; }

    Task InstallAsync(IProgress<NdlocrLiteInstallProgress>? progress, CancellationToken cancellationToken = default);
}
