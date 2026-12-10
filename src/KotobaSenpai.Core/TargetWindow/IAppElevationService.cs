namespace KotobaSenpai.Core.TargetWindow;

/// <summary>Result of requesting an elevated restart of the application.</summary>
public enum ElevationRestartOutcome
{
    Started,
    CancelledByUser,
}

/// <summary>Detects process elevation and restarts the application with Administrator privileges on demand.</summary>
public interface IAppElevationService
{
    bool IsCurrentProcessElevated { get; }

    ElevationRestartOutcome RestartAsAdministrator();
}
