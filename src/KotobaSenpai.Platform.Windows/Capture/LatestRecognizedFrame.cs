using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.TargetWindow;

namespace KotobaSenpai.Platform.Windows.Capture;

/// <summary>
/// Scoped, thread-safe carrier of the frame the OCR pipeline last recognized, so the auto-recognition poller can move its
/// comparison baseline onto the exact post-stabilization frame instead of re-capturing or keeping the pre-typewriter one.
/// It lives in the platform layer because it hands out <see cref="CapturedFrame"/> pixels, which must not leak into Core.
/// </summary>
public sealed class LatestRecognizedFrame : IDisposable
{
    private readonly object _gate = new();
    private long _sequence;
    private Snapshot? _current;

    /// <summary>The last recognized frame together with the poll geometry it was captured for.</summary>
    public sealed record Snapshot(
        long Sequence,
        nint Handle,
        ScreenRect? Crop,
        int ClientWidth,
        int ClientHeight,
        CapturedFrame Frame);

    /// <summary>Monotonic counter of recorded frames; 0 means nothing was recorded yet.</summary>
    public long CurrentSequence
    {
        get
        {
            lock (_gate)
                return _sequence;
        }
    }

    /// <summary>The last recognized frame, or <c>null</c> after <see cref="Clear"/>.</summary>
    public Snapshot? Current
    {
        get
        {
            lock (_gate)
                return _current;
        }
    }

    /// <summary>Publishes a successfully recognized frame and advances the sequence.</summary>
    public void Record(nint handle, ScreenRect? crop, int clientWidth, int clientHeight, CapturedFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        lock (_gate)
        {
            _sequence++;
            _current = new Snapshot(_sequence, handle, crop, clientWidth, clientHeight, frame);
        }
    }

    /// <summary>Drops the recorded frame so a stale recognition cannot be adopted as a baseline.</summary>
    public void Clear()
    {
        lock (_gate)
            _current = null;
    }

    public void Dispose() => Clear();
}
