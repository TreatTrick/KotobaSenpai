using KotobaSenpai.Core.Workflow;

namespace KotobaSenpai.Core.Tests.Workflow;

public sealed class LatestPublicationQueueTests
{
    [Fact]
    public async Task Enqueue_keeps_only_latest_waiting_item_and_marks_deferred_runs()
    {
        var firstEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var executed = new List<(string Item, bool IsDeferred)>();
        var gate = new object();

        using var queue = new LatestPublicationQueue<string>(async (item, isDeferred, token) =>
        {
            lock (gate)
                executed.Add((item, isDeferred));
            if (item == "first")
            {
                firstEntered.TrySetResult();
                await releaseFirst.Task.WaitAsync(token).ConfigureAwait(false);
            }
            return true;
        });

        var first = queue.Enqueue("first", _ => true, CancellationToken.None);
        await firstEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var middle = queue.Enqueue("middle", _ => true, CancellationToken.None);
        var last = queue.Enqueue("last", _ => true, CancellationToken.None);

        Assert.False(await middle.WaitAsync(TimeSpan.FromSeconds(5)));

        releaseFirst.SetResult();
        Assert.True(await first.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.True(await last.WaitAsync(TimeSpan.FromSeconds(5)));
        await queue.DrainAsync().WaitAsync(TimeSpan.FromSeconds(5));

        lock (gate)
            Assert.Equal([("first", false), ("last", true)], executed);
    }

    [Fact]
    public async Task Enqueue_rejects_stale_item_without_overwriting_pending()
    {
        var firstEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var executed = new List<string>();
        var gate = new object();

        using var queue = new LatestPublicationQueue<string>(async (item, _, token) =>
        {
            lock (gate)
                executed.Add(item);
            if (item == "first")
            {
                firstEntered.TrySetResult();
                await releaseFirst.Task.WaitAsync(token).ConfigureAwait(false);
            }
            return true;
        });

        var first = queue.Enqueue("first", _ => true, CancellationToken.None);
        await firstEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var pending = queue.Enqueue("pending", _ => true, CancellationToken.None);
        var stale = queue.Enqueue("stale", _ => false, CancellationToken.None);
        Assert.False(await stale.WaitAsync(TimeSpan.FromSeconds(5)));

        releaseFirst.SetResult();
        Assert.True(await first.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.True(await pending.WaitAsync(TimeSpan.FromSeconds(5)));
        await queue.DrainAsync().WaitAsync(TimeSpan.FromSeconds(5));

        lock (gate)
            Assert.Equal(["first", "pending"], executed);
    }

    [Fact]
    public async Task CancelCurrentAndPending_cancels_active_and_queued_items_and_allows_next_item_to_run()
    {
        var firstEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstCancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var executed = new List<string>();
        var gate = new object();

        using var queue = new LatestPublicationQueue<string>(async (item, _, token) =>
        {
            lock (gate)
                executed.Add(item);
            if (item == "first")
            {
                using var registration = token.Register(() => firstCancelled.TrySetResult());
                firstEntered.TrySetResult();
                await releaseFirst.Task.WaitAsync(token).ConfigureAwait(false);
            }
            return true;
        });

        var first = queue.Enqueue("first", _ => true, CancellationToken.None);
        await firstEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var pending = queue.Enqueue("pending", _ => true, CancellationToken.None);

        queue.CancelCurrentAndPending();
        await firstCancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(await pending.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.False(await first.WaitAsync(TimeSpan.FromSeconds(5)));

        var next = queue.Enqueue("next", _ => true, CancellationToken.None);
        Assert.True(await next.WaitAsync(TimeSpan.FromSeconds(5)));
        await queue.DrainAsync().WaitAsync(TimeSpan.FromSeconds(5));

        lock (gate)
            Assert.Equal(["first", "next"], executed);
    }

    [Fact]
    public async Task Dispose_cancels_in_flight_and_pending_items_and_drains_cleanly()
    {
        var firstEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var dropped = new List<string>();
        var gate = new object();

        var queue = new LatestPublicationQueue<string>(
            async (item, _, token) =>
            {
                if (item == "first")
                {
                    firstEntered.TrySetResult();
                    await releaseFirst.Task.WaitAsync(token).ConfigureAwait(false);
                }
                token.ThrowIfCancellationRequested();
                return true;
            },
            item =>
            {
                lock (gate)
                    dropped.Add(item);
            });

        var first = queue.Enqueue("first", _ => true, CancellationToken.None);
        await firstEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var pending = queue.Enqueue("pending", _ => true, CancellationToken.None);

        queue.Dispose();
        releaseFirst.TrySetResult();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first.WaitAsync(TimeSpan.FromSeconds(5)));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.WaitAsync(TimeSpan.FromSeconds(5)));
        await queue.DrainAsync().WaitAsync(TimeSpan.FromSeconds(5));

        lock (gate)
            Assert.Equal(["pending"], dropped);

        var afterDispose = queue.Enqueue("after", _ => true, CancellationToken.None);
        Assert.False(await afterDispose.WaitAsync(TimeSpan.FromSeconds(5)));
    }
}
