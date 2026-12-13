using System.Runtime.InteropServices;
using KotobaSenpai.Core.Geometry;

namespace KotobaSenpai.Platform.Windows.Overlay;

/// <summary>Public Win32 placement and DPI helpers for non-activating phrase popups.</summary>
public static class PhrasePopupNativeHost
{
    public const int WmMouseActivate = PhrasePopupNativeMethods.WmMouseActivate;
    public const int WmMouseWheel = PhrasePopupNativeMethods.WmMouseWheel;
    public const int MaNoActivate = PhrasePopupNativeMethods.MaNoActivate;

    public static double ReadDpiScale(nint handle)
    {
        var dpi = PhrasePopupNativeMethods.GetDpiForWindow(handle);
        return dpi == 0 ? 1 : dpi / 96d;
    }

    public static uint ReadDpi(nint handle) => PhrasePopupNativeMethods.GetDpiForWindow(handle);

    public static bool TryGetWindowBounds(nint handle, out ScreenRect bounds)
    {
        if (PhrasePopupNativeMethods.GetWindowRect(handle, out var rect)
            && rect.Right > rect.Left
            && rect.Bottom > rect.Top)
        {
            bounds = rect.ToScreenRect();
            return true;
        }
        bounds = default;
        return false;
    }

    public static bool TryGetWorkArea(ScreenRect anchor, out ScreenRect workArea, out int error)
    {
        var anchorRect = new PhrasePopupNativeMethods.Rect
        {
            Left = anchor.X,
            Top = anchor.Y,
            Right = anchor.Right,
            Bottom = anchor.Bottom,
        };
        var monitor = PhrasePopupNativeMethods.MonitorFromRect(in anchorRect, PhrasePopupNativeMethods.MonitorDefaultToNearest);
        var info = new PhrasePopupNativeMethods.MonitorInfo { Size = Marshal.SizeOf<PhrasePopupNativeMethods.MonitorInfo>() };
        if (!PhrasePopupNativeMethods.GetMonitorInfo(monitor, ref info))
        {
            error = Marshal.GetLastWin32Error();
            workArea = default;
            return false;
        }
        error = 0;
        workArea = info.WorkArea.ToScreenRect();
        return true;
    }

    public static bool TrySetWindowPosition(nint handle, ScreenRect placement, out int error)
    {
        if (PhrasePopupNativeMethods.SetWindowPos(handle, nint.Zero, placement.X, placement.Y,
            placement.Width, placement.Height, PhrasePopupNativeMethods.SwpNoActivate | PhrasePopupNativeMethods.SwpNoZOrder))
        {
            error = 0;
            return true;
        }
        error = Marshal.GetLastWin32Error();
        return false;
    }
}
