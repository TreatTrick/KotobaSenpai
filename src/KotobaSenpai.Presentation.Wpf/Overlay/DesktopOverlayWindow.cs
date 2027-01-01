using System.Windows;
using System.Windows.Interop;
using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.Overlay;
using KotobaSenpai.Core.TargetWindow;

namespace KotobaSenpai.Presentation.Wpf.Overlay;

/// <summary>A non-activating, native click-through desktop presentation surface.</summary>
public class DesktopOverlayWindow : Window
{
    private readonly IOverlayWindowRegistry? _windowRegistry;
    private readonly IOverlayNativeHost _nativeHost;
    private HwndSource? _hwndSource;
    private bool _positionPending;

    public DesktopOverlayWindow(IOverlayWindowRegistry? windowRegistry = null, IOverlayNativeHost? nativeHost = null)
    {
        _windowRegistry = windowRegistry;
        _nativeHost = nativeHost ?? NullOverlayNativeHost.Instance;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = System.Windows.Media.Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        IsHitTestVisible = false;
        Topmost = true;
    }

    public ScreenRect DesktopBounds => _nativeHost.DesktopBounds;

    public void ShowOverDesktop()
    {
        // ponytail: one pixel-mapped desktop surface avoids monitor seams; split it only for desktops exceeding render texture limits.
        Show();
        PositionOverDesktop();
    }

    /// <summary>Converts physical screen pixels using this surface's actual transform, including negative origins.</summary>
    public Rect FromScreenPixels(Rect pixels)
    {
        var topLeft = PointFromScreen(pixels.TopLeft);
        var bottomRight = PointFromScreen(pixels.BottomRight);
        return new Rect(topLeft, bottomRight);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var handle = new WindowInteropHelper(this).Handle;
        var windowHandle = new WindowHandle(handle);
        _nativeHost.ConfigureInput(windowHandle, clickThrough: true);
        _hwndSource = HwndSource.FromHwnd(handle);
        _hwndSource?.AddHook(OnWindowMessage);
        _windowRegistry?.Register(windowHandle);
        Closed += (_, _) =>
        {
            _hwndSource?.RemoveHook(OnWindowMessage);
            _hwndSource = null;
            _windowRegistry?.Unregister(windowHandle);
        };
        DpiChanged += (_, _) => SchedulePositionOverDesktop();
    }

    private nint OnWindowMessage(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == OverlayWindow.WmDpiChanged)
            SchedulePositionOverDesktop();
        return nint.Zero;
    }

    private void SchedulePositionOverDesktop()
    {
        if (_positionPending)
            return;
        _positionPending = true;
        Dispatcher.BeginInvoke(() =>
        {
            _positionPending = false;
            PositionOverDesktop();
        });
    }

    private void PositionOverDesktop()
    {
        if (!IsVisible) return;
        _nativeHost.PositionOverDesktop(new WindowHandle(new WindowInteropHelper(this).Handle));
    }
}
