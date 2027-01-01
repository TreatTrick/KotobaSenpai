using KotobaSenpai.Core.Geometry;
namespace KotobaSenpai.Core.TargetWindow;

/// <summary>The current state of a tracked target window.</summary>
public sealed record TargetWindowSnapshot(
    WindowHandle Handle,
    string Title,
    ScreenRect Bounds,
    double DpiScale,
    bool IsVisible,
    bool IsMinimized,
    bool IsForeground,
    bool IsOccluded = false,
    bool IsValid = true)
{
    public WindowTarget Target => new(Handle, Title, Bounds);

    public bool IsCapturable => IsValid && IsVisible && !IsMinimized;

    public bool IsRenderable => IsCapturable && !IsOccluded;
}
