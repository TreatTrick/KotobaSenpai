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

    public void PositionOverDesktop(nint handle) { }

    public double ReadDpiScale(nint handle) => 1d;

    public bool TryReadDpiScale(nint handle, out double scale)
    {
        scale = 1d;
        return false;
    }

    public void ConfigureInput(nint handle, bool clickThrough) { }

    public void PositionAboveTarget(nint handle, WindowTarget target, int edgePaddingPixels = 0, ILogger? logger = null) { }

    public bool TryGetCursorPosition(out int x, out int y)
    {
        x = 0;
        y = 0;
        return false;
    }

    public uint ReadDpi(nint handle) => 96;

    public bool TryGetWindowBounds(nint handle, out ScreenRect bounds)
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

    public bool TrySetWindowPosition(nint handle, ScreenRect placement, out int error)
    {
        error = 0;
        return true;
    }

    public void LogDiagnostics(
        ILogger logger,
        nint handle,
        nint ownerHandle,
        string reason,
        string sessionId,
        bool isVisible,
        string visibility,
        string windowState) { }
}
