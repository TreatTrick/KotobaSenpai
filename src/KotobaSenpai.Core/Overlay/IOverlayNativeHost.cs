using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.Logging;
using KotobaSenpai.Core.TargetWindow;

namespace KotobaSenpai.Core.Overlay;

/// <summary>Native hosting seam for overlay windows so WPF presentation stays independent of Win32 adapters.</summary>
public interface IOverlayNativeHost
{
    ScreenRect DesktopBounds { get; }

    void PositionOverDesktop(nint handle);

    double ReadDpiScale(nint handle);

    bool TryReadDpiScale(nint handle, out double scale);

    void ConfigureInput(nint handle, bool clickThrough);

    void PositionAboveTarget(nint handle, WindowTarget target, int edgePaddingPixels = 0, ILogger? logger = null);

    bool TryGetCursorPosition(out int x, out int y);

    uint ReadDpi(nint handle);

    bool TryGetWindowBounds(nint handle, out ScreenRect bounds);

    bool TryGetWorkArea(ScreenRect anchor, out ScreenRect workArea, out int error);

    bool TrySetWindowPosition(nint handle, ScreenRect placement, out int error);

    void LogDiagnostics(
        ILogger logger,
        nint handle,
        nint ownerHandle,
        string reason,
        string sessionId,
        bool isVisible,
        string visibility,
        string windowState);
}
