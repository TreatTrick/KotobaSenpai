using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.Logging;
using KotobaSenpai.Core.Overlay;
using KotobaSenpai.Core.TargetWindow;

namespace KotobaSenpai.Presentation.Wpf.Overlay;

/// <summary>No-op native host used when standalone WPF surfaces are constructed without a Win32 adapter.</summary>
internal sealed class NullOverlayNativeHost : IOverlayNativeHost
{
    public static NullOverlayNativeHost Instance { get; } = new();

    public ScreenRect DesktopBounds { get; } = new(0, 0, 1920, 1080);

    public void PositionOverDesktop(WindowHandle handle) { }

    public double ReadDpiScale(WindowHandle handle) => 1d;

    public bool TryReadDpiScale(WindowHandle handle, out double scale)
    {
        scale = 1d;
        return false;
    }

    public void ConfigureInput(WindowHandle handle, bool clickThrough) { }

    public void PositionAboveTarget(WindowHandle handle, WindowTarget target, int edgePaddingPixels = 0, ILogger? logger = null) { }

    public bool TryGetCursorPosition(out int x, out int y)
    {
        x = 0;
        y = 0;
        return false;
    }

    public uint ReadDpi(WindowHandle handle) => 96;

    public bool TryGetWindowBounds(WindowHandle handle, out ScreenRect bounds)
    {
        bounds = default;
        return false;
    }

    public bool TryGetWorkArea(ScreenRect anchor, out ScreenRect workArea, out int error)
    {
        workArea = DesktopBounds;
        error = 0;
        return true;
    }

    public bool TrySetWindowPosition(WindowHandle handle, ScreenRect placement, out int error)
    {
        error = 0;
        return true;
    }

    public void LogDiagnostics(
        ILogger logger,
        WindowHandle handle,
        WindowHandle ownerHandle,
        string reason,
        string sessionId,
        bool isVisible,
        string visibility,
        string windowState) { }
}
