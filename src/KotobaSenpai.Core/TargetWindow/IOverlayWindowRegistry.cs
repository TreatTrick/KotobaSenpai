namespace KotobaSenpai.Core.TargetWindow;

/// <summary>Tracks overlay and auxiliary window handles owned by this process.</summary>
public interface IOverlayWindowRegistry
{
    void Register(nint handle);
    void Unregister(nint handle);
    IReadOnlySet<nint> Snapshot();
}

/// <summary>Thread-safe in-memory implementation of <see cref="IOverlayWindowRegistry"/>.</summary>
public sealed class OverlayWindowRegistry : IOverlayWindowRegistry
{
    private readonly object _gate = new();
    private readonly HashSet<nint> _handles = [];

    public void Register(nint handle)
    {
        if (handle == nint.Zero)
            return;
        lock (_gate)
            _handles.Add(handle);
    }

    public void Unregister(nint handle)
    {
        if (handle == nint.Zero)
            return;
        lock (_gate)
            _handles.Remove(handle);
    }

    public IReadOnlySet<nint> Snapshot()
    {
        lock (_gate)
            return _handles.ToHashSet();
    }
}
