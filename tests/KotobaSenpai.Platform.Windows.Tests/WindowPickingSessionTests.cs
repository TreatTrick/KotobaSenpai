using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.Logging;
using KotobaSenpai.Core.TargetWindow;
using KotobaSenpai.Platform.Windows.Capture;

namespace KotobaSenpai.Platform.Windows.Tests;

public sealed class WindowPickingSessionTests
{
    [Fact]
    public async Task Failure_before_the_worker_queue_exists_does_not_lose_its_exit_signal()
    {
        var expected = new InvalidOperationException("The picking surface failed before startup.");
        var session = new WindowPickingSession(new SilentLogger(), CancellationToken.None);
        session.Fail(expected);

        var actual = await Assert.ThrowsAsync<InvalidOperationException>(() => session.RunAsync().WaitAsync(TimeSpan.FromSeconds(5)));

        Assert.Same(expected, actual);
        Assert.False(session.IsActive);
    }

    [Fact]
    public async Task Pre_cancelled_sessions_finish_without_installing_input_hooks()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var session = new WindowPickingSession(new SilentLogger(), cancellation.Token);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => session.RunAsync().WaitAsync(TimeSpan.FromSeconds(5)));

        Assert.False(session.IsActive);
    }

    [Fact]
    public async Task HandleLoopMessage_with_escape_hotkey_ends_session_cleanly()
    {
        await Task.Run(() =>
        {
            var session = new WindowPickingSession(new SilentLogger(), CancellationToken.None);

            Assert.False(session.HandleLoopMessage(0x0312, 2, 99));
            Assert.True(session.IsActive);

            Assert.True(session.HandleLoopMessage(0x0312, 1, 99));
            Assert.False(session.IsActive);
        });
    }

    [Fact]
    public void Elevated_target_activation_is_detected_only_when_foreground_changes_to_hovered_elevated_window()
    {
        const nint initialHandle = 100;
        const nint elevatedHandle = 200;
        var bounds = new ScreenRect(0, 0, 800, 600);
        var elevatedCandidate = new WindowPickerCandidate(
            new WindowTarget(new WindowHandle(elevatedHandle), "Admin Game", bounds),
            bounds,
            ProcessId: 4242,
            ThreadId: 1111,
            Dpi: 96,
            RequiresElevation: true);
        var normalCandidate = elevatedCandidate with { RequiresElevation = false };

        Assert.True(WindowPickingSession.DidClickActivateElevatedTarget(initialHandle, elevatedHandle, elevatedCandidate));
        Assert.False(WindowPickingSession.DidClickActivateElevatedTarget(initialHandle, initialHandle, elevatedCandidate));
        Assert.False(WindowPickingSession.DidClickActivateElevatedTarget(elevatedHandle, elevatedHandle, elevatedCandidate));
        Assert.False(WindowPickingSession.DidClickActivateElevatedTarget(initialHandle, elevatedHandle, normalCandidate));
        Assert.False(WindowPickingSession.DidClickActivateElevatedTarget(initialHandle, elevatedHandle, null));
    }

    private sealed class SilentLogger : ILogger
    {
        public void Log(LogLevel level, Exception? exception, string message, params object[] args) { }
    }
}
