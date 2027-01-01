using System.ComponentModel;
using System.Diagnostics;
using KotobaSenpai.Core.TargetWindow;
using KotobaSenpai.Platform.Windows.Capture;
using KotobaSenpai.Platform.Windows.Llm;

namespace KotobaSenpai.Platform.Windows.Tests;

public sealed class ProcessElevationTests
{
    [Theory]
    [InlineData(true, 0x3000, 5, 0, null, null, false)]
    [InlineData(false, 0x2000, 5, 0, null, null, true)]
    [InlineData(false, 0x2000, 87, 0, null, null, false)]
    [InlineData(false, 0x2000, 0, 5, null, null, true)]
    [InlineData(false, 0x2000, 0, 87, null, null, false)]
    [InlineData(false, 0x2000, 0, 0, true, 0x2000, true)]
    [InlineData(false, 0x2000, 0, 0, false, 0x3000, true)]
    [InlineData(false, 0x2000, 0, 0, false, 0x2000, false)]
    [InlineData(false, 0x2000, 0, 0, false, 0x1000, false)]
    public void Evaluates_target_elevation_from_access_errors_and_integrity_levels(
        bool currentElevated,
        int currentIntegrityRid,
        int openProcessError,
        int openTokenError,
        bool? targetElevated,
        int? targetIntegrityRid,
        bool expected)
    {
        var result = ProcessElevationProbe.EvaluateProcessRequiresElevation(
            currentElevated,
            currentIntegrityRid,
            openProcessError,
            openTokenError,
            targetElevated,
            targetIntegrityRid);

        Assert.Equal(expected, result);
    }

    [Fact]
    public void Current_process_never_flags_itself_as_requiring_elevation()
    {
        Assert.False(ProcessElevationProbe.RequiresElevationForProcess((uint)Environment.ProcessId));
        Assert.False(ProcessElevationProbe.RequiresElevationForProcess(0));
    }

    [Fact]
    public void Restart_as_administrator_launches_runas_with_lock_wait_arg_before_shutting_down()
    {
        ProcessStartInfo? capturedStartInfo = null;
        var shutdownRequested = false;
        var service = new WindowsAppElevationService(
            () => shutdownRequested = true,
            startInfo =>
            {
                capturedStartInfo = startInfo;
                return true;
            },
            () => @"C:\Program Files\KotobaSenpai\KotobaSenpai.exe",
            () => false);

        var outcome = service.RestartAsAdministrator();

        Assert.Equal(ElevationRestartOutcome.Started, outcome);
        Assert.True(shutdownRequested);
        Assert.NotNull(capturedStartInfo);
        Assert.Equal(@"C:\Program Files\KotobaSenpai\KotobaSenpai.exe", capturedStartInfo.FileName);
        Assert.Equal(WindowsAppElevationService.WaitForLockArgument, capturedStartInfo.Arguments);
        Assert.True(capturedStartInfo.UseShellExecute);
        Assert.Equal("runas", capturedStartInfo.Verb);
    }

    [Fact]
    public void Restart_as_administrator_returns_cancelled_without_shutting_down_when_uac_is_declined()
    {
        var shutdownRequested = false;
        var service = new WindowsAppElevationService(
            () => shutdownRequested = true,
            _ => throw new Win32Exception(1223),
            () => @"C:\Program Files\KotobaSenpai\KotobaSenpai.exe",
            () => false);

        var outcome = service.RestartAsAdministrator();

        Assert.Equal(ElevationRestartOutcome.CancelledByUser, outcome);
        Assert.False(shutdownRequested);
    }

    [Fact]
    public async Task Configuration_process_lock_waits_for_previous_owner_release_when_timeout_is_specified()
    {
        var mutexName = @"Local\KotobaSenpai.Tests." + Guid.NewGuid().ToString("N");
        using var firstAcquired = new ManualResetEventSlim();
        using var releaseHolder = new ManualResetEventSlim();
        var holderTask = Task.Run(() =>
        {
            using var lease = ConfigurationProcessLock.TryAcquire(mutexName);
            Assert.NotNull(lease);
            firstAcquired.Set();
            Assert.True(releaseHolder.Wait(TimeSpan.FromSeconds(5)));
        });

        Assert.True(firstAcquired.Wait(TimeSpan.FromSeconds(2)));
        Assert.Null(ConfigurationProcessLock.TryAcquire(mutexName, TimeSpan.Zero));

        var waiter = Task.Run(() =>
        {
            using var second = ConfigurationProcessLock.TryAcquire(mutexName, TimeSpan.FromSeconds(3));
            return second is not null;
        });
        releaseHolder.Set();
        Assert.True(await waiter);
        await holderTask;
    }
}
