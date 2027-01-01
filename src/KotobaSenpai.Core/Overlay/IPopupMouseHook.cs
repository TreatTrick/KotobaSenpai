using KotobaSenpai.Core.TargetWindow;

namespace KotobaSenpai.Core.Overlay;

public enum PopupMouseEventKind
{
    LeftButtonDown,
    LeftButtonUp,
    MouseWheel,
}

public readonly record struct PopupMouseEvent(
    PopupMouseEventKind Kind,
    int ScreenX,
    int ScreenY,
    int WheelDelta,
    WindowHandle WindowHandleAtPoint);

/// <summary>Installs a low-level pointer hook while an interactive non-activating popup is visible.</summary>
public interface IPopupMouseHook
{
    IDisposable? Install(Func<PopupMouseEvent, bool> handler);
}
