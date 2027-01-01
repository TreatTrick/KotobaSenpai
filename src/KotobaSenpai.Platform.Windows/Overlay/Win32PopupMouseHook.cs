using System.Runtime.InteropServices;
using KotobaSenpai.Core.Logging;
using KotobaSenpai.Core.Overlay;
using KotobaSenpai.Core.TargetWindow;

namespace KotobaSenpai.Platform.Windows.Overlay;

/// <summary>Win32 WH_MOUSE_LL implementation of <see cref="IPopupMouseHook"/>.</summary>
public sealed class Win32PopupMouseHook(ILogger? logger = null) : IPopupMouseHook
{
    public IDisposable? Install(Func<PopupMouseEvent, bool> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        var subscription = new HookSubscription(handler);
        if (!subscription.TryStart())
        {
            logger?.LogWarning("[OVERLAY] Popup mouse input hook could not be installed: error={0}.", Marshal.GetLastWin32Error());
            subscription.Dispose();
            return null;
        }
        return subscription;
    }

    private sealed class HookSubscription : IDisposable
    {
        private readonly Func<PopupMouseEvent, bool> _handler;
        private readonly PhrasePopupNativeMethods.MouseHook _callback;
        private nint _hook;

        public HookSubscription(Func<PopupMouseEvent, bool> handler)
        {
            _handler = handler;
            _callback = OnHook;
        }

        public bool TryStart()
        {
            _hook = PhrasePopupNativeMethods.SetWindowsHookEx(14, _callback, PhrasePopupNativeMethods.GetModuleHandle(null), 0);
            return _hook != 0;
        }

        private nint OnHook(int code, nint message, nint data)
        {
            var kind = (int)message;
            if (code >= 0 && kind is PhrasePopupNativeMethods.WmLeftButtonDown
                or PhrasePopupNativeMethods.WmLeftButtonUp
                or PhrasePopupNativeMethods.WmMouseWheel)
            {
                var input = Marshal.PtrToStructure<PhrasePopupNativeMethods.MouseHookData>(data);
                var mappedKind = kind switch
                {
                    PhrasePopupNativeMethods.WmLeftButtonDown => PopupMouseEventKind.LeftButtonDown,
                    PhrasePopupNativeMethods.WmLeftButtonUp => PopupMouseEventKind.LeftButtonUp,
                    _ => PopupMouseEventKind.MouseWheel,
                };
                var handleAtPoint = PhrasePopupNativeMethods.WindowFromPoint(input.Point);
                var wheelDelta = unchecked((short)(input.MouseData >> 16));
                var evt = new PopupMouseEvent(mappedKind, input.Point.X, input.Point.Y, wheelDelta, new WindowHandle(handleAtPoint));
                if (_handler(evt))
                    return 1;
            }
            return PhrasePopupNativeMethods.CallNextHookEx(0, code, message, data);
        }

        public void Dispose()
        {
            var hook = Interlocked.Exchange(ref _hook, 0);
            if (hook != 0)
                PhrasePopupNativeMethods.UnhookWindowsHookEx(hook);
            GC.KeepAlive(_callback);
        }
    }
}
