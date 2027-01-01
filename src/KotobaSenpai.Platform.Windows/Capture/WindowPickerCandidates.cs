using System.Runtime.InteropServices;
using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.TargetWindow;
using KotobaSenpai.Platform.Windows.Overlay;

namespace KotobaSenpai.Platform.Windows.Capture;

/// <summary>Reads native window identities, bounds and visible candidates independently of presentation.</summary>
public static class WindowPickerCandidates
{
    public static WindowPickerCandidate? ResolveAt(
        int x,
        int y,
        int excludedProcessId,
        Func<uint, bool>? requiresElevation = null,
        IOverlayWindowRegistry? windowRegistry = null)
    {
        var point = new WindowPickerNativeMethods.Point { X = x, Y = y };
        var helpers = windowRegistry?.Snapshot();
        var hit = WindowPickerNativeMethods.GetAncestor(WindowPickerNativeMethods.WindowFromPoint(point), 2);
        var hitThreadId = WindowPickerNativeMethods.GetWindowThreadProcessId(hit, out var processId);
        if (hit != 0 && hitThreadId != 0 && processId != excludedProcessId && helpers?.Contains(new WindowHandle(hit)) != true)
            return ReadCandidate(hit, excludedProcessId, requiresElevation, windowRegistry);

        WindowPickerCandidate? result = null;
        // Only our own presentation surfaces are skipped; a real external window blocks windows behind it.
        WindowPickerNativeMethods.EnumWindows((handle, _) =>
        {
            if (WindowPickerNativeMethods.GetWindowThreadProcessId(handle, out var pid) == 0
                || pid == excludedProcessId || helpers?.Contains(new WindowHandle(handle)) == true || !WindowPickerNativeMethods.IsWindowVisible(handle) || WindowPickerNativeMethods.IsIconic(handle)
                || IsCloaked(handle) || !WindowPickerNativeMethods.GetWindowRect(handle, out var bounds)) return true;
            if (WindowPickerNativeMethods.DwmGetWindowAttribute(handle, 9, out WindowPickerNativeMethods.Rect visible, 16) >= 0) bounds = visible;
            if (x < bounds.Left || x >= bounds.Right || y < bounds.Top || y >= bounds.Bottom) return true;
            result = ReadCandidate(handle, excludedProcessId, requiresElevation, windowRegistry);
            return false;
        }, 0);
        return result;
    }

    public static bool IsProcessWindowAt(int x, int y, int processId, IOverlayWindowRegistry? windowRegistry = null)
    {
        var point = new WindowPickerNativeMethods.Point { X = x, Y = y };
        var hit = WindowPickerNativeMethods.GetAncestor(WindowPickerNativeMethods.WindowFromPoint(point), 2);
        if (hit == 0)
            return false;

        return WindowPickerNativeMethods.GetWindowThreadProcessId(hit, out var hitProcessId) != 0
            && hitProcessId == processId && windowRegistry?.Snapshot().Contains(new WindowHandle(hit)) != true;
    }

    private static bool IsCloaked(nint handle)
        => WindowPickerNativeMethods.DwmGetWindowAttribute(handle, 14, out uint cloaked, sizeof(uint)) >= 0 && cloaked != 0;

    public static WindowPickerCandidate? ReadCandidate(
        nint handle,
        int excludedProcessId,
        Func<uint, bool>? requiresElevation = null,
        IOverlayWindowRegistry? windowRegistry = null)
    {
        var threadId = WindowPickerNativeMethods.GetWindowThreadProcessId(handle, out var processId);
        if (handle == 0 || processId == excludedProcessId || threadId == 0
            || windowRegistry?.Snapshot().Contains(new WindowHandle(handle)) == true
            || !WindowPickerNativeMethods.IsWindow(handle) || !WindowPickerNativeMethods.IsWindowVisible(handle) || WindowPickerNativeMethods.IsIconic(handle)
            || handle == WindowPickerNativeMethods.GetDesktopWindow() || handle == WindowPickerNativeMethods.GetShellWindow() || IsCloaked(handle)) return null;
        var classNameBuffer = new char[256];
        var classNameLength = WindowPickerNativeMethods.GetClassName(handle, classNameBuffer, classNameBuffer.Length);
        var className = classNameLength > 0 ? new string(classNameBuffer, 0, classNameLength) : string.Empty;
        if (className is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "Progman" or "WorkerW") return null;
        if (!WindowPickerNativeMethods.GetClientRect(handle, out var client) || client.Right <= 0 || client.Bottom <= 0
            || !WindowPickerNativeMethods.GetWindowRect(handle, out var frame)) return null;
        var origin = new WindowPickerNativeMethods.Point();
        if (!WindowPickerNativeMethods.ClientToScreen(handle, ref origin)) return null;
        if (WindowPickerNativeMethods.DwmGetWindowAttribute(handle, 9, out WindowPickerNativeMethods.Rect visible, 16) >= 0
            && visible.Right > visible.Left && visible.Bottom > visible.Top) frame = visible;
        if (frame.Right <= frame.Left || frame.Bottom <= frame.Top) return null;
        var titleLength = WindowPickerNativeMethods.GetWindowTextLength(handle);
        var title = string.Empty;
        if (titleLength > 0)
        {
            var titleBuffer = new char[titleLength + 1];
            var copied = WindowPickerNativeMethods.GetWindowText(handle, titleBuffer, titleBuffer.Length);
            if (copied > 0) title = new string(titleBuffer, 0, copied);
        }
        if (WindowPickerNativeMethods.GetWindowThreadProcessId(handle, out var latestProcessId) != threadId || latestProcessId != processId)
            return null;
        return new(new WindowTarget(new WindowHandle(handle), title, new ScreenRect(origin.X, origin.Y, client.Right, client.Bottom)),
            new ScreenRect(frame.Left, frame.Top, frame.Right - frame.Left, frame.Bottom - frame.Top),
            processId, threadId, WindowPickerNativeMethods.GetDpiForWindow(handle), requiresElevation?.Invoke(processId) == true);
    }

    public static bool HasSameIdentity(nint handle, uint threadId, uint processId)
        => WindowPickerNativeMethods.GetWindowThreadProcessId(handle, out var currentProcess) == threadId && currentProcess == processId;

    public static ScreenRect GetWorkAreaAt(int x, int y, ScreenRect fallback)
    {
        var monitor = new WindowPickerNativeMethods.MonitorInfo { Size = Marshal.SizeOf<WindowPickerNativeMethods.MonitorInfo>() };
        var point = new WindowPickerNativeMethods.Point { X = x, Y = y };
        return WindowPickerNativeMethods.GetMonitorInfo(WindowPickerNativeMethods.MonitorFromPoint(point, 2), ref monitor)
            ? new ScreenRect(monitor.Work.Left, monitor.Work.Top, monitor.Work.Right - monitor.Work.Left, monitor.Work.Bottom - monitor.Work.Top)
            : fallback;
    }
}
