namespace KotobaSenpai.Core.Workflow;

/// <summary>
/// Bounded single-slot latest-wins asynchronous publication queue.
/// Executes at most one worker loop at a time, never invoking callbacks under its lock,
/// and supports immediate cancellation of both active and waiting items.
/// </summary>
internal sealed class LatestPublicationQueue<TItem> : IDisposable
{
    private readonly Func<TItem, bool, CancellationToken, Task<bool>> _publishAsync;
    private readonly Action<TItem>? _onDropped;
    private readonly object _gate = new();
    private readonly CancellationTokenSource _disposeCts = new();
    private Entry? _pending;
    private CancellationTokenSource? _activeRunCts;
    private TaskCompletionSource? _workerDrain;
    private long _resetGeneration;
    private bool _publishing;
    private bool _disposed;

    private sealed record Entry(
        TItem Item,
        long Generation,
        CancellationToken CancellationToken,
        TaskCompletionSource<bool> Completion);

    public LatestPublicationQueue(
        Func<TItem, bool, CancellationToken, Task<bool>> publishAsync,
        Action<TItem>? onDropped = null)
    {
        _publishAsync = publishAsync ?? throw new ArgumentNullException(nameof(publishAsync));
        _onDropped = onDropped;
    }

    public bool IsDisposed
    {
        get
        {
            lock (_gate)
                return _disposed;
        }
    }

    public Task<bool> Enqueue(TItem item, Func<TItem, bool> isCurrent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(isCurrent);

        Entry? superseded;
        TaskCompletionSource? workerToStart = null;
        TaskCompletionSource<bool> completion;
        lock (_gate)
        {
            if (_disposed || !isCurrent(item))
                return Task.FromResult(false);

            completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var entry = new Entry(item, _resetGeneration, cancellationToken, completion);
            superseded = _pending;
            _pending = entry;
            if (!_publishing)
            {
                _publishing = true;
                workerToStart = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _workerDrain = workerToStart;
            }
        }

        DropAsFalse(superseded);
        if (workerToStart is not null)
            _ = RunWorkerAsync(workerToStart);

        return completion.Task;
    }

    public void CancelCurrentAndPending()
    {
        Entry? superseded;
        CancellationTokenSource? activeCts;
        lock (_gate)
        {
            if (_disposed)
                return;

            _resetGeneration++;
            superseded = _pending;
            _pending = null;
            activeCts = _activeRunCts;
        }

        DropAsFalse(superseded);
        TryCancel(activeCts);
    }

    public Task DrainAsync()
    {
        lock (_gate)
            return _workerDrain?.Task ?? Task.CompletedTask;
    }

    public void Dispose()
    {
        Entry? pending;
        Task? drainTask;
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            _resetGeneration++;
            pending = _pending;
            _pending = null;
            drainTask = _workerDrain?.Task;
        }

        _disposeCts.Cancel();
        if (pending is not null)
        {
            _onDropped?.Invoke(pending.Item);
            pending.Completion.TrySetCanceled(_disposeCts.Token);
        }

        if (drainTask is null || drainTask.IsCompleted)
            _disposeCts.Dispose();
        else
            _ = drainTask.ContinueWith(static (_, state) => ((CancellationTokenSource)state!).Dispose(),
                _disposeCts, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    private void DropAsFalse(Entry? entry)
    {
        if (entry is null)
            return;
        _onDropped?.Invoke(entry.Item);
        entry.Completion.TrySetResult(false);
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
        }
    }

    private async Task RunWorkerAsync(TaskCompletionSource workerDrain)
    {
        var isDeferred = false;
        try
        {
            while (true)
            {
                Entry? entry;
                CancellationTokenSource? runCts;
                lock (_gate)
                {
                    if (_disposed)
                    {
                        var remaining = _pending;
                        _pending = null;
                        _publishing = false;
                        if (ReferenceEquals(_workerDrain, workerDrain))
                            _workerDrain = null;
                        if (remaining is not null)
                        {
                            _onDropped?.Invoke(remaining.Item);
                            remaining.Completion.TrySetCanceled(_disposeCts.Token);
                        }
                        return;
                    }

                    entry = _pending;
                    _pending = null;
                    if (entry is null)
                    {
                        _publishing = false;
                        if (ReferenceEquals(_workerDrain, workerDrain))
                            _workerDrain = null;
                        return;
                    }

                    if (entry.Generation != _resetGeneration)
                        runCts = null;
                    else
                    {
                        runCts = new CancellationTokenSource();
                        _activeRunCts = runCts;
                    }
                }

                if (runCts is null)
                {
                    DropAsFalse(entry);
                    continue;
                }

                try
                {
                    using (runCts)
                    using (var linked = CancellationTokenSource.CreateLinkedTokenSource(
                               entry.CancellationToken, runCts.Token, _disposeCts.Token))
                    {
                        var token = linked.Token;
                        token.ThrowIfCancellationRequested();
                        var completedCurrent = await _publishAsync(entry.Item, isDeferred, token).ConfigureAwait(false);
                        token.ThrowIfCancellationRequested();
                        entry.Completion.TrySetResult(completedCurrent);
                    }
                }
                catch (OperationCanceledException exception)
                {
                    if (entry.CancellationToken.IsCancellationRequested)
                        entry.Completion.TrySetCanceled(entry.CancellationToken);
                    else if (_disposeCts.IsCancellationRequested)
                        entry.Completion.TrySetCanceled(_disposeCts.Token);
                    else if (runCts.IsCancellationRequested)
                        entry.Completion.TrySetResult(false);
                    else
                        entry.Completion.TrySetCanceled(exception.CancellationToken);
                }
                catch (Exception exception)
                {
                    entry.Completion.TrySetException(exception);
                }
                finally
                {
                    lock (_gate)
                    {
                        if (ReferenceEquals(_activeRunCts, runCts))
                            _activeRunCts = null;
                    }
                }

                isDeferred = true;
            }
        }
        finally
        {
            lock (_gate)
            {
                _activeRunCts = null;
                if (ReferenceEquals(_workerDrain, workerDrain))
                {
                    _publishing = false;
                    _workerDrain = null;
                }
            }
            workerDrain.TrySetResult();
        }
    }
}
