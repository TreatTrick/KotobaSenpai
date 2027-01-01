using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.Logging;
using KotobaSenpai.Core.TargetWindow;

namespace KotobaSenpai.Platform.Windows.Capture;

/// <summary>Win32 implementation of <see cref="IWindowPickerNativeHost"/>.</summary>
public sealed class Win32WindowPickerNativeHost : IWindowPickerNativeHost
{
    public static Win32WindowPickerNativeHost Instance { get; } = new();

    public WindowPickerCandidate? ReadCandidate(
        WindowHandle handle,
        int excludedProcessId,
        IOverlayWindowRegistry? windowRegistry = null)
        => WindowPickerCandidates.ReadCandidate(handle.Value, excludedProcessId, windowRegistry: windowRegistry);

    public bool HasSameIdentity(WindowHandle handle, uint threadId, uint processId)
        => WindowPickerCandidates.HasSameIdentity(handle.Value, threadId, processId);

    public ScreenRect GetWorkAreaAt(int x, int y, ScreenRect fallback)
        => WindowPickerCandidates.GetWorkAreaAt(x, y, fallback);

    public IWindowPickingSession CreateSession(
        ILogger logger,
        CancellationToken cancellationToken,
        IOverlayWindowRegistry? windowRegistry = null)
        => new WindowPickingSession(logger, cancellationToken, windowRegistry: windowRegistry);
}
