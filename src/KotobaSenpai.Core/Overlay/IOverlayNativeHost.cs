using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.Logging;
using KotobaSenpai.Core.TargetWindow;

namespace KotobaSenpai.Core.Overlay;

/// <summary>Native hosting seam for overlay windows so WPF presentation stays independent of Win32 adapters.</summary>
public interface IOverlayNativeHost
{
    ScreenRect DesktopBounds { get; }

    void PositionOverDesktop(WindowHandle handle);

    double ReadDpiScale(WindowHandle handle);

    bool TryReadDpiScale(WindowHandle handle, out double scale);

    void ConfigureInput(WindowHandle handle, bool clickThrough);

    void PositionAboveTarget(WindowHandle handle, WindowTarget target, int edgePaddingPixels = 0, ILogger? logger = null);

    bool TryGetCursorPosition(out int x, out int y);

    uint ReadDpi(WindowHandle handle);

    bool TryGetWindowBounds(WindowHandle handle, out ScreenRect bounds);

    bool TryGetWorkArea(ScreenRect anchor, out ScreenRect workArea, out int error);

    bool TrySetWindowPosition(WindowHandle handle, ScreenRect placement, out int error);

    void LogDiagnostics(
        ILogger logger,
        WindowHandle handle,
        WindowHandle ownerHandle,
        string reason,
        string sessionId,
        bool isVisible,
        string visibility,
        string windowState);
}
