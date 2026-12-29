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

    public void PositionOverDesktop(nint handle) => DesktopOverlayNativeHost.PositionOverDesktop(handle);

    public double ReadDpiScale(nint handle) => OverlayWindowNativeHost.ReadDpiScale(handle);

    public bool TryReadDpiScale(nint handle, out double scale) => OverlayWindowNativeHost.TryReadDpiScale(handle, out scale);

    public void ConfigureInput(nint handle, bool clickThrough) => OverlayWindowNativeHost.ConfigureInput(handle, clickThrough);

    public void PositionAboveTarget(nint handle, WindowTarget target, int edgePaddingPixels = 0, ILogger? logger = null)
        => OverlayWindowNativeHost.PositionAboveTarget(handle, target, edgePaddingPixels, logger);

    public bool TryGetCursorPosition(out int x, out int y) => OverlayWindowNativeHost.TryGetCursorPosition(out x, out y);

    public uint ReadDpi(nint handle) => PhrasePopupNativeHost.ReadDpi(handle);

    public bool TryGetWindowBounds(nint handle, out ScreenRect bounds) => PhrasePopupNativeHost.TryGetWindowBounds(handle, out bounds);

    public bool TryGetWorkArea(ScreenRect anchor, out ScreenRect workArea, out int error)
        => PhrasePopupNativeHost.TryGetWorkArea(anchor, out workArea, out error);

    public bool TrySetWindowPosition(nint handle, ScreenRect placement, out int error)
        => PhrasePopupNativeHost.TrySetWindowPosition(handle, placement, out error);

    public void LogDiagnostics(
        ILogger logger,
        nint handle,
        nint ownerHandle,
        string reason,
        string sessionId,
        bool isVisible,
        string visibility,
        string windowState)
        => OverlayWindowNativeHost.LogDiagnostics(logger, handle, ownerHandle, reason, sessionId, isVisible, visibility, windowState);
}
