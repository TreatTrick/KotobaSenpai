using KotobaSenpai.Core.Threading;

namespace KotobaSenpai.Core.Tests.Threading;

public sealed class LatestOperationSlotTests
{
    [Fact]
    public void BeginNext_supersedes_previous_lease_and_cancels_its_token()
    {
        using var slot = new LatestOperationSlot();
        using var first = slot.BeginNext();

        Assert.True(first.IsCurrent);
        Assert.True(slot.IsCurrent(first.Version));
        Assert.False(first.Token.IsCancellationRequested);

        using var second = slot.BeginNext();

        Assert.True(second.Version > first.Version);
        Assert.Equal(second.Version, slot.CurrentVersion);
        Assert.True(first.Token.IsCancellationRequested);
        Assert.False(first.IsCurrent);
        Assert.False(slot.IsCurrent(first.Version));
        Assert.True(second.IsCurrent);
        Assert.False(second.Token.IsCancellationRequested);
    }

    [Fact]
    public void BeginNext_links_external_cancellation_token()
    {
        using var slot = new LatestOperationSlot();
        using var external = new CancellationTokenSource();
        using var lease = slot.BeginNext(external.Token);

        Assert.False(lease.Token.IsCancellationRequested);
        external.Cancel();
        Assert.True(lease.Token.IsCancellationRequested);
        Assert.True(lease.IsCurrent);
    }

    [Fact]
    public void BeginNext_with_precancelled_external_token_returns_cancelled_current_lease()
    {
        using var slot = new LatestOperationSlot();
        using var external = new CancellationTokenSource();
        external.Cancel();

        using var lease = slot.BeginNext(external.Token);

        Assert.True(lease.Token.IsCancellationRequested);
        Assert.True(lease.IsCurrent);
    }

    [Fact]
    public void Cancel_advances_version_and_cancels_active_lease()
    {
        using var slot = new LatestOperationSlot();
        using var lease = slot.BeginNext();
        var versionBeforeCancel = lease.Version;

        slot.Cancel();

        Assert.True(lease.Token.IsCancellationRequested);
        Assert.False(lease.IsCurrent);
        Assert.False(slot.IsCurrent(versionBeforeCancel));
        Assert.True(slot.CurrentVersion > versionBeforeCancel);
    }

    [Fact]
    public void Dispose_is_idempotent_cancels_active_lease_and_returns_cancelled_leases_afterward()
    {
        var slot = new LatestOperationSlot();
        using var active = slot.BeginNext();

        slot.Dispose();
        slot.Dispose();

        Assert.True(active.Token.IsCancellationRequested);
        Assert.False(active.IsCurrent);
        Assert.False(slot.IsCurrent(active.Version));

        using var afterDispose = slot.BeginNext();
        Assert.True(afterDispose.Token.IsCancellationRequested);
        Assert.False(afterDispose.IsCurrent);
        Assert.False(slot.IsCurrent(afterDispose.Version));

        afterDispose.Dispose();
        afterDispose.Dispose();
    }

    [Fact]
    public void Cancel_callback_can_safely_reenter_slot_without_deadlock()
    {
        using var slot = new LatestOperationSlot();
        LatestOperationSlot.OperationLease? next = null;
        using var first = slot.BeginNext();
        using var registration = first.Token.Register(() => next = slot.BeginNext());

        slot.Cancel();

        Assert.NotNull(next);
        Assert.True(next!.IsCurrent);
        Assert.False(next.Token.IsCancellationRequested);
        next.Dispose();
    }

    [Fact]
    public async Task Concurrent_BeginNext_Cancel_and_Dispose_never_throw()
    {
        for (var iteration = 0; iteration < 25; iteration++)
        {
            var slot = new LatestOperationSlot();
            using var start = new ManualResetEventSlim(false);
            var tasks = new List<Task>();

            for (var worker = 0; worker < 4; worker++)
            {
                tasks.Add(Task.Run(() =>
                {
                    start.Wait();
                    for (var i = 0; i < 100; i++)
                    {
                        using var lease = slot.BeginNext();
                        _ = lease.IsCurrent;
                        _ = lease.Token.IsCancellationRequested;
                        if ((i & 7) == 0)
                            slot.Cancel();
                    }
                }));
            }

            tasks.Add(Task.Run(() =>
            {
                start.Wait();
                slot.Dispose();
                slot.Dispose();
            }));

            start.Set();
            await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(10));
            Assert.False(slot.IsCurrent(slot.CurrentVersion));
        }
    }
}
