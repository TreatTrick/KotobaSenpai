namespace KotobaSenpai.Core.Threading;

/// <summary>
/// Coordinates superseding asynchronous operations so at most one lease is current at a time.
/// Leases own disposal of their underlying <see cref="CancellationTokenSource"/> so cancelling
/// or disposing the slot concurrently never races with in-flight token registrations.
/// </summary>
public sealed class LatestOperationSlot : IDisposable
{
    private readonly object _gate = new();
    private CancellationTokenSource? _activeCts;
    private long _version;
    private bool _disposed;

    /// <summary>Current monotonic version counter for the slot.</summary>
    public long CurrentVersion
    {
        get
        {
            lock (_gate)
                return _version;
        }
    }

    /// <summary>
    /// Advances the slot version, cancels any previous active operation, and returns a disposable
    /// lease for the new operation. If the slot is already disposed, returns an already-cancelled,
    /// non-current lease safely.
    /// </summary>
    public OperationLease BeginNext(CancellationToken externalToken = default)
    {
        CancellationTokenSource? previous;
        CancellationTokenSource? next = null;
        long version;
        CancellationToken token;

        lock (_gate)
        {
            previous = _activeCts;
            _activeCts = null;
            version = ++_version;

            if (_disposed)
            {
                token = new CancellationToken(canceled: true);
            }
            else
            {
                next = externalToken.CanBeCanceled
                    ? CancellationTokenSource.CreateLinkedTokenSource(externalToken)
                    : new CancellationTokenSource();
                _activeCts = next;
                token = next.Token;
            }
        }

        TryCancel(previous);
        return new OperationLease(next is null ? null : this, next, version, token);
    }

    /// <summary>Returns whether <paramref name="version"/> matches the latest operation and the slot is not disposed.</summary>
    public bool IsCurrent(long version)
    {
        lock (_gate)
            return !_disposed && version == _version;
    }

    /// <summary>Advances the slot version and cancels the active operation, if any.</summary>
    public void Cancel()
    {
        CancellationTokenSource? previous;
        lock (_gate)
        {
            _version++;
            previous = _activeCts;
            _activeCts = null;
        }

        TryCancel(previous);
    }

    /// <summary>Marks the slot disposed, advances the version, and cancels the active operation safely.</summary>
    public void Dispose()
    {
        CancellationTokenSource? previous;
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            _version++;
            previous = _activeCts;
            _activeCts = null;
        }

        TryCancel(previous);
    }

    private void Release(CancellationTokenSource cts)
    {
        lock (_gate)
        {
            if (ReferenceEquals(_activeCts, cts))
                _activeCts = null;
        }

        cts.Dispose();
    }

    private static void TryCancel(CancellationTokenSource? cts)
    {
        if (cts is null)
            return;

        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // A concurrent lease disposal finished before this cancellation ran.
        }
    }

    /// <summary>Disposable handle representing a single operation started via <see cref="BeginNext"/>.</summary>
    public sealed class OperationLease : IDisposable
    {
        private readonly LatestOperationSlot? _owner;
        private readonly CancellationTokenSource? _cts;
        private int _disposed;

        internal OperationLease(
            LatestOperationSlot? owner,
            CancellationTokenSource? cts,
            long version,
            CancellationToken token)
        {
            _owner = owner;
            _cts = cts;
            Version = version;
            Token = token;
        }

        public long Version { get; }

        public CancellationToken Token { get; }

        public bool IsCurrent => _owner is not null && _owner.IsCurrent(Version);

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;

            if (_owner is not null && _cts is not null)
                _owner.Release(_cts);
        }
    }
}
