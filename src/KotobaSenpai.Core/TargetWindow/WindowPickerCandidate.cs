using KotobaSenpai.Core.Geometry;

namespace KotobaSenpai.Core.TargetWindow;

/// <summary>Observed candidate window returned by native window picking.</summary>
public sealed record WindowPickerCandidate(
    WindowTarget Target,
    ScreenRect FrameBounds,
    uint ProcessId,
    uint ThreadId,
    uint Dpi,
    bool RequiresElevation = false);

/// <summary>Immutable hover observation emitted by a native window-picking session.</summary>
public sealed record WindowPickHover(WindowPickerCandidate? Candidate, int X, int Y);
