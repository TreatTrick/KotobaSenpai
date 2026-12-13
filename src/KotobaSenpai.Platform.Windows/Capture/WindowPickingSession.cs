using System.ComponentModel;
using System.Runtime.InteropServices;
using KotobaSenpai.Core.Logging;
using KotobaSenpai.Core.TargetWindow;

namespace KotobaSenpai.Platform.Windows.Capture;

public sealed record WindowPickHover(WindowPickerCandidate? Candidate, int X, int Y);

/// <summary>Owns the native picking thread, hooks and message pump; presentation receives immutable hover observations.</summary>
public sealed class WindowPickingSession(
    ILogger logger,
    CancellationToken token,
    Func<uint, bool>? requiresElevation = null,
    IOverlayWindowRegistry? windowRegistry = null)
{
    private const int EscapeHotkeyId = 1;
    private const uint ModNoRepeat = 0x4000;
    private const uint VkEscape = 0x1B;
    private const uint WmHotkey = 0x0312;
    private const nint WmRButtonDown = 0x0204;
    private const nint WmRButtonUp = 0x0205;

    private readonly TaskCompletionSource<WindowTarget?> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly WindowPickGesture _gesture = new();
    private readonly Func<uint, bool> _requiresElevation = requiresElevation ?? ProcessElevationProbe.RequiresElevationForProcess;
    private readonly Dictionary<uint, bool> _elevationCache = [];
    private WindowPickerNativeMethods.HookProc? _mouseCallback;
    private WindowPickerNativeMethods.HookProc? _keyboardCallback;
    private uint _threadId;
    private nint _initialForeground;
    private WindowTarget? _selected;
    private WindowTarget? _lastBlockedElevatedTarget;
    private Exception? _failure;
    private bool _ownProcessPressed;
    private volatile bool _ending;

    public event EventHandler<WindowPickHover>? HoverChanged;
    public bool IsActive => !_ending && !_completion.Task.IsCompleted;
    public WindowTarget? LastBlockedElevatedTarget => Volatile.Read(ref _lastBlockedElevatedTarget);

    public Task<WindowTarget?> RunAsync()
    {
        var thread = new Thread(Run) { IsBackground = true, Name = "Window picker input" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return _completion.Task;
    }

    public void Fail(Exception exception)
    {
        if (!IsActive) return;
        Interlocked.CompareExchange(ref _failure, exception, null);
        StopFromAnotherThread();
    }

    private void Run()
    {
        nint mouse = 0, keyboard = 0;
        nuint timer = 0;
        var escapeHotkeyRegistered = false;
        try
        {
            Volatile.Write(ref _threadId, WindowPickerNativeMethods.GetCurrentThreadId());
            // Create the queue before cancellation can post its quit message.
            WindowPickerNativeMethods.PeekMessage(out _, 0, 0, 0, 0);
            using var registration = token.Register(StopFromAnotherThread);
            token.ThrowIfCancellationRequested();
            if (_ending) return;
            _mouseCallback = OnMouse;
            _keyboardCallback = OnKeyboard;
            var module = WindowPickerNativeMethods.GetModuleHandle(null);
            mouse = WindowPickerNativeMethods.SetWindowsHookEx(14, _mouseCallback, module, 0);
            if (mouse == 0) throw new Win32Exception(Marshal.GetLastWin32Error(), "Unable to install the mouse picking hook.");
            keyboard = WindowPickerNativeMethods.SetWindowsHookEx(13, _keyboardCallback, module, 0);
            if (keyboard == 0) throw new Win32Exception(Marshal.GetLastWin32Error(), "Unable to install the cancellation key hook.");
            escapeHotkeyRegistered = WindowPickerNativeMethods.RegisterHotKey(0, EscapeHotkeyId, ModNoRepeat, VkEscape);
            if (!escapeHotkeyRegistered)
                logger.Log(LogLevel.Debug, null, "Unable to register fallback Escape hotkey for window picking (error={0}).", Marshal.GetLastWin32Error());
            timer = WindowPickerNativeMethods.SetTimer(0, 0, 33, 0);
            if (timer == 0) throw new Win32Exception(Marshal.GetLastWin32Error(), "Unable to start window picking hover updates.");
            _initialForeground = WindowPickerNativeMethods.GetForegroundWindow();
            UpdateHover();
            while (true)
            {
                var result = WindowPickerNativeMethods.GetMessage(out var message, 0, 0, 0);
                if (result < 0) throw new Win32Exception(Marshal.GetLastWin32Error(), "The window picking message pump failed.");
                if (result == 0) break;
                HandleLoopMessage(message.Message, message.WParam, timer);
            }
        }
        catch (Exception exception) { Interlocked.CompareExchange(ref _failure, exception, null); }
        finally
        {
            _ending = true;
            if (escapeHotkeyRegistered) WindowPickerNativeMethods.UnregisterHotKey(0, EscapeHotkeyId);
            if (timer != 0) WindowPickerNativeMethods.KillTimer(0, timer);
            foreach (var hook in new[] { mouse, keyboard })
                if (hook != 0 && !WindowPickerNativeMethods.UnhookWindowsHookEx(hook))
                    logger.LogError(new Win32Exception(Marshal.GetLastWin32Error(), "Unable to release the window picking input hook."),
                        "Failed to release a window picking input hook.");
            GC.KeepAlive(_mouseCallback);
            GC.KeepAlive(_keyboardCallback);
            if (token.IsCancellationRequested) _completion.TrySetCanceled(token);
            else if (_failure is not null) _completion.TrySetException(_failure);
            else _completion.TrySetResult(_selected);
        }
    }

    private void StopFromAnotherThread()
    {
        if (_completion.Task.IsCompleted) return;
        _ending = true;
        WindowPickerNativeMethods.PostThreadMessage(_threadId, 0x0012, 0, 0);
    }

    private void Finish(WindowTarget? target)
    {
        if (_ending) return;
        _ending = true;
        _selected = target;
        WindowPickerNativeMethods.PostQuitMessage(0);
    }

    private nint OnMouse(int code, nint message, nint data)
    {
        if (code < 0 || _ending)
            return WindowPickerNativeMethods.CallNextHookEx(0, code, message, data);

        if (message == WmRButtonDown)
            return 1;

        if (message == WmRButtonUp)
        {
            Finish(null);
            return 1;
        }

        if (message != 0x0201 && message != 0x0202)
            return WindowPickerNativeMethods.CallNextHookEx(0, code, message, data);
        try
        {
            var point = Marshal.PtrToStructure<WindowPickerNativeMethods.Point>(data);
            var isOwnProcess = WindowPickerCandidates.IsProcessWindowAt(point.X, point.Y, Environment.ProcessId, windowRegistry);
            if (message == 0x0201)
            {
                if (isOwnProcess)
                {
                    _ownProcessPressed = true;
                    _gesture.Press(null);
                    return 1;
                }
                _ownProcessPressed = false;
            }
            else if (_ownProcessPressed)
            {
                _ownProcessPressed = false;
                _gesture.Release(null);
                if (isOwnProcess)
                {
                    Finish(null);
                    return 1;
                }
            }

            var candidate = isOwnProcess
                ? null
                : WindowPickerCandidates.ResolveAt(point.X, point.Y, Environment.ProcessId, IsElevatedProcess, windowRegistry);
            if (candidate is { RequiresElevation: true })
            {
                Volatile.Write(ref _lastBlockedElevatedTarget, candidate.Target);
                candidate = null;
            }
            if (message == 0x0201) _gesture.Press(candidate);
            else
            {
                var selected = _gesture.Release(candidate);
                if (_gesture.IsCancellationReady) Finish(null);
                else if (selected is not null)
                {
                    Volatile.Write(ref _lastBlockedElevatedTarget, null);
                    Finish(selected.Target);
                }
            }
        }
        catch (Exception exception) { _failure = exception; Finish(null); }
        return 1;
    }

    private nint OnKeyboard(int code, nint message, nint data)
    {
        if (code < 0 || _ending || Marshal.ReadInt32(data) != 0x1B)
            return WindowPickerNativeMethods.CallNextHookEx(0, code, message, data);
        if (message == 0x0100 || message == 0x0104) _gesture.PressEscape();
        if ((message == 0x0101 || message == 0x0105) && _gesture.ReleaseEscape()) Finish(null);
        return 1;
    }

    internal bool HandleLoopMessage(uint message, nuint wParam, nuint timerId)
    {
        if (message == 0x0113 && wParam == timerId)
        {
            UpdateHover();
            return true;
        }
        if (message == WmHotkey && wParam == EscapeHotkeyId)
        {
            Finish(null);
            return true;
        }
        return false;
    }

    internal static bool DidClickActivateElevatedTarget(
        nint initialForeground,
        nint currentForeground,
        WindowPickerCandidate? hovered)
        => hovered is { RequiresElevation: true }
            && currentForeground != nint.Zero
            && currentForeground != initialForeground
            && currentForeground == hovered.Target.Handle;

    private void UpdateHover()
    {
        try
        {
            if (_ending) return;
            if (!WindowPickerNativeMethods.GetCursorPos(out var point))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "The interactive desktop cursor is unavailable.");
            var candidate = WindowPickerCandidates.ResolveAt(point.X, point.Y, Environment.ProcessId, IsElevatedProcess, windowRegistry);
            if (candidate is { RequiresElevation: true })
            {
                Volatile.Write(ref _lastBlockedElevatedTarget, candidate.Target);
                if (DidClickActivateElevatedTarget(_initialForeground, WindowPickerNativeMethods.GetForegroundWindow(), candidate))
                {
                    Finish(null);
                    return;
                }
            }
            HoverChanged?.Invoke(this, new WindowPickHover(candidate, point.X, point.Y));
        }
        catch (Exception exception) { _failure = exception; Finish(null); }
    }

    private bool IsElevatedProcess(uint processId)
    {
        if (_elevationCache.TryGetValue(processId, out var cached))
            return cached;

        var elevated = _requiresElevation(processId);
        _elevationCache[processId] = elevated;
        return elevated;
    }
}
