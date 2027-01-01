using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using KotobaSenpai.Core.Overlay;

namespace KotobaSenpai.Presentation.Wpf.Overlay;

public sealed partial class PhrasePopup
{
    private IDisposable? _mouseInputHook;
    private ButtonBase? _pressedButton;
    private int _translationVersion;
    private int _pressedTranslationVersion;

    private void UpdateMouseInputHook()
    {
        // Keep a swallowed press paired with its release, even if the popup is hidden meanwhile.
        if (!IsVisible && _pressedButton is null)
        {
            ReleaseMouseInputHook();
            return;
        }
        if (_mouseInputHook is not null || _mouseHook is null) return;
        _mouseInputHook = _mouseHook.Install(InterceptMouseEvent);
    }

    private void ReleaseMouseInputHook()
    {
        _mouseInputHook?.Dispose();
        _mouseInputHook = null;
    }

    private bool InterceptMouseEvent(PopupMouseEvent mouseEvent)
    {
        var overPopup = IsVisible && mouseEvent.WindowHandleAtPoint.Value == new WindowInteropHelper(this).Handle;
        var hitButton = overPopup ? FindHitButtonBase(PointFromScreen(new Point(mouseEvent.ScreenX, mouseEvent.ScreenY))) : null;
        return HandleButtonMouseInput(mouseEvent.Kind, overPopup, hitButton, mouseEvent.WheelDelta);
    }

    internal bool HandleMouseInput(int message, bool isOverPopup, bool isOverTranslation, int wheelDelta = 0)
    {
        PopupMouseEventKind? kind = message switch
        {
            0x0201 => PopupMouseEventKind.LeftButtonDown,
            0x0202 => PopupMouseEventKind.LeftButtonUp,
            0x020A => PopupMouseEventKind.MouseWheel,
            _ => null,
        };
        return kind is { } mapped && HandleMouseInput(mapped, isOverPopup, isOverTranslation, wheelDelta);
    }

    internal bool HandleMouseInput(PopupMouseEventKind kind, bool isOverPopup, bool isOverTranslation, int wheelDelta = 0)
        => HandleButtonMouseInput(kind, isOverPopup, isOverTranslation ? TranslationButton : null, wheelDelta);

    internal bool HandleButtonMouseInput(PopupMouseEventKind kind, bool isOverPopup, ButtonBase? hitButton, int wheelDelta = 0)
    {
        if (kind == PopupMouseEventKind.LeftButtonUp && _pressedButton is { } pressed)
        {
            _pressedButton = null;
            pressed.ClearValue(UIElement.OpacityProperty);
            var version = _pressedTranslationVersion;
            if (IsVisible && isOverPopup && ReferenceEquals(hitButton, pressed) && version == _translationVersion)
            {
                // The physical click is suppressed before raw input and async button state reach the game.
                // Dispatch the local action instead of injecting another system mouse event.
                Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
                {
                    if (!IsVisible || !pressed.IsVisible || !pressed.IsEnabled || version != _translationVersion) return;
                    if (pressed is ToggleButton toggle)
                        toggle.IsChecked = toggle.IsChecked != true;
                    pressed.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                }));
            }
            UpdateMouseInputHook();
            return true;
        }
        if (!IsVisible || !isOverPopup) return false;
        if (kind == PopupMouseEventKind.LeftButtonDown && hitButton is not null && hitButton.IsVisible && hitButton.IsEnabled)
        {
            _pressedButton = hitButton;
            _pressedTranslationVersion = _translationVersion;
            hitButton.Opacity = 0.6;
            return true;
        }
        if (kind != PopupMouseEventKind.MouseWheel) return false;
        var wheelVersion = _translationVersion;
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            if (IsVisible && wheelVersion == _translationVersion) ScrollPopup(wheelDelta);
        }));
        return true;
    }

    private ButtonBase? FindHitButtonBase(Point popupPoint)
    {
        var hit = VisualTreeHelper.HitTest(PopupLayout, popupPoint)?.VisualHit;
        while (hit is not null)
        {
            if (hit is ButtonBase button)
                return button;
            hit = VisualTreeHelper.GetParent(hit);
        }
        return null;
    }

    private void ScrollPopup(int delta)
        => PopupScrollViewer.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, delta)
        {
            RoutedEvent = Mouse.MouseWheelEvent,
        });
}
