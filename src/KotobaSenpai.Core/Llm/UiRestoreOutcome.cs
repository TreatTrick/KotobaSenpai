namespace KotobaSenpai.Core.Llm;

/// <summary>
/// Outcome of restoring the desktop GUI after a configuration command closed it. The wire value
/// (see <see cref="UiRestoreOutcomes.ToWire"/>) is part of the agent CLI contract and must stay stable.
/// </summary>
public enum UiRestoreOutcome
{
    /// <summary>The GUI was not closed, so no restoration was needed.</summary>
    NotNeeded,

    /// <summary>A GUI instance was already running when restoration was attempted.</summary>
    AlreadyRunning,

    /// <summary>Restoration was deferred because another process held the settings ownership lock.</summary>
    Deferred,

    /// <summary>The GUI was started and surfaced a main window handle.</summary>
    Restored,

    /// <summary>Restoring the GUI failed or timed out.</summary>
    Failed,
}

public static class UiRestoreOutcomes
{
    /// <summary>Wire value emitted in the agent CLI JSON payload.</summary>
    public static string ToWire(this UiRestoreOutcome outcome) => outcome switch
    {
        UiRestoreOutcome.NotNeeded => "not_needed",
        UiRestoreOutcome.AlreadyRunning => "already_running",
        UiRestoreOutcome.Deferred => "deferred",
        UiRestoreOutcome.Restored => "restored",
        UiRestoreOutcome.Failed => "failed",
        _ => throw new ArgumentOutOfRangeException(nameof(outcome), outcome, "Unmapped UI restore outcome."),
    };

    /// <summary>Parses a wire value; unknown values return null so callers can surface their own error.</summary>
    public static UiRestoreOutcome? TryParseWire(string? wire) => wire switch
    {
        "not_needed" => UiRestoreOutcome.NotNeeded,
        "already_running" => UiRestoreOutcome.AlreadyRunning,
        "deferred" => UiRestoreOutcome.Deferred,
        "restored" => UiRestoreOutcome.Restored,
        "failed" => UiRestoreOutcome.Failed,
        _ => null,
    };
}
