using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.Logging;
using KotobaSenpai.Core.Overlay;
using KotobaSenpai.Core.TargetWindow;

namespace KotobaSenpai.Platform.Windows.Overlay;

/// <summary>Win32 implementation of <see cref="IOverlayNativeHost"/> delegating to the existing static hosts.</summary>
public sealed class Win32OverlayNativeHost : IOverlayNativeHost
{
    public static Win32OverlayNativeHost Instance { get; } = new();

    public ScreenRect DesktopBounds => DesktopOverlayNativeHost.DesktopBounds;

    public void PositionOverDesktop(WindowHandle handle) => DesktopOverlayNativeHost.PositionOverDesktop(handle.Value);

    public double ReadDpiScale(WindowHandle handle) => OverlayWindowNativeHost.ReadDpiScale(handle.Value);

    public bool TryReadDpiScale(WindowHandle handle, out double scale) => OverlayWindowNativeHost.TryReadDpiScale(handle.Value, out scale);

    public void ConfigureInput(WindowHandle handle, bool clickThrough) => OverlayWindowNativeHost.ConfigureInput(handle.Value, clickThrough);

    public void PositionAboveTarget(WindowHandle handle, WindowTarget target, int edgePaddingPixels = 0, ILogger? logger = null)
        => OverlayWindowNativeHost.PositionAboveTarget(handle.Value, target, edgePaddingPixels, logger);

    public bool TryGetCursorPosition(out int x, out int y) => OverlayWindowNativeHost.TryGetCursorPosition(out x, out y);

    public uint ReadDpi(WindowHandle handle) => PhrasePopupNativeHost.ReadDpi(handle.Value);

    public bool TryGetWindowBounds(WindowHandle handle, out ScreenRect bounds) => PhrasePopupNativeHost.TryGetWindowBounds(handle.Value, out bounds);

    public bool TryGetWorkArea(ScreenRect anchor, out ScreenRect workArea, out int error)
        => PhrasePopupNativeHost.TryGetWorkArea(anchor, out workArea, out error);

    public bool TrySetWindowPosition(WindowHandle handle, ScreenRect placement, out int error)
        => PhrasePopupNativeHost.TrySetWindowPosition(handle.Value, placement, out error);

    public void LogDiagnostics(
        ILogger logger,
        WindowHandle handle,
        WindowHandle ownerHandle,
        string reason,
        string sessionId,
        bool isVisible,
        string visibility,
        string windowState)
        => OverlayWindowNativeHost.LogDiagnostics(logger, handle.Value, ownerHandle.Value, reason, sessionId, isVisible, visibility, windowState);
}
