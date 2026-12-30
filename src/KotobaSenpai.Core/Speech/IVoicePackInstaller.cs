namespace KotobaSenpai.Core.Speech;

public enum VoicePackInstallStage
{
    Downloading,
    Verifying,
    Extracting,
    Completed,
}

public sealed record VoicePackInstallProgress(
    VoicePackInstallStage Stage,
    double? ProgressPercent);

/// <summary>Port for installing verified VOICEVOX Nemo TTS assets into user local app data when absent.</summary>
public interface IVoicePackInstaller
{
    bool IsInstalled { get; }

    Task InstallAsync(IProgress<VoicePackInstallProgress>? progress, CancellationToken cancellationToken = default);
}
