using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.Logging;

namespace KotobaSenpai.Core.TargetWindow;

/// <summary>Active native window-picking session owned by the platform adapter.</summary>
public interface IWindowPickingSession
{
    event EventHandler<WindowPickHover>? HoverChanged;

    bool IsActive { get; }

    WindowTarget? LastBlockedElevatedTarget { get; }

    Task<WindowTarget?> RunAsync();

    void Fail(Exception exception);
}

/// <summary>Native seam for window-picking candidate queries and input sessions.</summary>
public interface IWindowPickerNativeHost
{
    WindowPickerCandidate? ReadCandidate(
        WindowHandle handle,
        int excludedProcessId,
        IOverlayWindowRegistry? windowRegistry = null);

    bool HasSameIdentity(WindowHandle handle, uint threadId, uint processId);

    ScreenRect GetWorkAreaAt(int x, int y, ScreenRect fallback);

    IWindowPickingSession CreateSession(
        ILogger logger,
        CancellationToken cancellationToken,
        IOverlayWindowRegistry? windowRegistry = null);
}
