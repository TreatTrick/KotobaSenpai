namespace KotobaSenpai.Core.TargetWindow;

/// <summary>Tracks overlay and auxiliary window handles owned by this process.</summary>
public interface IOverlayWindowRegistry
{
    void Register(WindowHandle handle);
    void Unregister(WindowHandle handle);
    IReadOnlySet<WindowHandle> Snapshot();
}

/// <summary>Thread-safe in-memory implementation of <see cref="IOverlayWindowRegistry"/>.</summary>
public sealed class OverlayWindowRegistry : IOverlayWindowRegistry
{
    private readonly object _gate = new();
    private readonly HashSet<WindowHandle> _handles = [];

    public void Register(WindowHandle handle)
    {
        if (!handle.IsValid)
            return;
        lock (_gate)
            _handles.Add(handle);
    }

    public void Unregister(WindowHandle handle)
    {
        if (!handle.IsValid)
            return;
        lock (_gate)
            _handles.Remove(handle);
    }

    public IReadOnlySet<WindowHandle> Snapshot()
    {
        lock (_gate)
            return _handles.ToHashSet();
    }
}
