using KotobaSenpai.Core.Errors;
using KotobaSenpai.Core.Localization;
using KotobaSenpai.Core.Logging;
using KotobaSenpai.Core.Overlay;
using KotobaSenpai.Core.TargetWindow;

namespace KotobaSenpai.Presentation.Wpf.Capture;

/// <summary>Picks a top-level window without sending the selection gesture to the source application.</summary>
public sealed class Win32WindowPicker(
    IStringLocalizer localizer,
    ILogger logger,
    IWindowPickerNativeHost pickerHost,
    IOverlayNativeHost overlayHost,
    IOverlayWindowRegistry? windowRegistry = null) : IWindowPicker, IDisposable
{
    private readonly IWindowPickerNativeHost _pickerHost = pickerHost ?? throw new ArgumentNullException(nameof(pickerHost));
    private readonly IOverlayNativeHost _overlayHost = overlayHost ?? throw new ArgumentNullException(nameof(overlayHost));
    private int _active;
    private RainbowWindow? _highlight;
    private WindowHandle _highlightTarget;

    public WindowTarget? LastBlockedElevatedTarget { get; private set; }

    public void Highlight(WindowTarget? target) => Highlight(target, Environment.ProcessId);

    internal void Highlight(WindowTarget? target, int excludedProcessId)
    {
        // Keep a retired binding pinned after identity loss until the selection is explicitly reset.
        if (_highlightTarget == (target?.Handle ?? WindowHandle.Zero)) return;
        _highlight?.Close();
        _highlight = null;
        _highlightTarget = WindowHandle.Zero;
        if (target is null || _pickerHost.ReadCandidate(target.Handle, excludedProcessId, windowRegistry: windowRegistry) is not { } candidate) return;
        _highlightTarget = target.Handle;
        var outline = new RainbowWindow(_pickerHost, windowRegistry: windowRegistry, nativeHost: _overlayHost);
        _highlight = outline;
        outline.Closed += (_, _) => { if (ReferenceEquals(_highlight, outline)) _highlight = null; };
        outline.Follow(candidate, logger);
    }

    public void Dispose() => Highlight(null);

    public async Task<WindowTarget?> PickAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (Interlocked.CompareExchange(ref _active, 1, 0) != 0)
            throw new InvalidOperationException("A window picking session is already active.");
        RainbowWindow? outline = null;
        try
        {
            LastBlockedElevatedTarget = null;
            Highlight(null);
            outline = new RainbowWindow(
                _pickerHost,
                localizer.Get("WindowPicker_Hint"),
                target => string.IsNullOrWhiteSpace(target.Title)
                    ? localizer.Get("WindowPicker_ElevatedHintUntitled")
                    : localizer.Get("WindowPicker_ElevatedHint", target.Title),
                windowRegistry,
                _overlayHost);
            outline.ShowOverDesktop();
            var session = _pickerHost.CreateSession(logger, cancellationToken, windowRegistry: windowRegistry);
            WindowPickHover? latest = null;
            var updateQueued = 0;
            var finished = 0;
            var surface = outline;
            void UpdateHover(object? sender, WindowPickHover hover)
            {
                Volatile.Write(ref latest, hover);
                if (Interlocked.Exchange(ref updateQueued, 1) != 0) return;
                surface.Dispatcher.BeginInvoke(() =>
                {
                    Interlocked.Exchange(ref updateQueued, 0);
                    if (!session.IsActive || Volatile.Read(ref finished) != 0 || Volatile.Read(ref latest) is not { } current) return;
                    try { surface.Update(current.Candidate, current.X, current.Y); }
                    catch (Exception exception) { session.Fail(exception); }
                });
            }
            session.HoverChanged += UpdateHover;
            try
            {
                var selected = await session.RunAsync();
                LastBlockedElevatedTarget = selected is null ? session.LastBlockedElevatedTarget : null;
                return selected;
            }
            finally
            {
                Volatile.Write(ref finished, 1);
                session.HoverChanged -= UpdateHover;
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception) when (exception is not IUserFacingException)
        {
            throw new WindowSelectionException("Desktop window picking failed.", exception);
        }
        finally
        {
            outline?.Close();
            Volatile.Write(ref _active, 0);
        }
    }
}
