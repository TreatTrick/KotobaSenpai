using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;
using KotobaSenpai.Core.Llm;

namespace KotobaSenpai.Platform.Windows.Llm;

/// <summary>Closes and restores the GUI around a configuration callback executed in the caller's process.</summary>
public sealed class ConfigurationProcessRunner(string appPath, string? ownershipLockName = null)
{
    public async Task<AgentApiResult> ExecuteAsync(string command, AgentApiRequest request,
        Func<CancellationToken, Task<AgentApiResult>> execute, CancellationToken cancellationToken = default)
    {
        if (AgentApiContract.Validate(command, request) is { } invalid)
            return invalid;
        if (cancellationToken.IsCancellationRequested)
            return AgentApiResult.Failure(AgentResultCode.Cancelled, 130);
        var writes = command == "configure";
        var restoreGui = false;
        AgentApiResult? result = null;
        try
        {
            if (writes)
            {
                var windows = FindRunningGui();
                try
                {
                    foreach (var process in windows)
                    {
                        if (!process.CloseMainWindow())
                        {
                            result = AgentApiResult.Failure(AgentResultCode.AppBusy, 4);
                            break;
                        }
                        // CloseMainWindow already posted WM_CLOSE; finish waiting for exit so RestoreGuiAsync can run.
                        try { await process.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10), CancellationToken.None); }
                        catch (TimeoutException)
                        {
                            result = AgentApiResult.Failure(AgentResultCode.AppBusy, 4);
                            break;
                        }
                        restoreGui = true;
                    }
                }
                finally { windows.ForEach(process => process.Dispose()); }
            }
            if (result is null)
            {
                if (writes)
                {
                    // A named Mutex must be acquired and released on the same thread, even when the callback awaits HTTP.
                    result = await Task.Factory.StartNew(() =>
                    {
                        using var lease = ConfigurationProcessLock.TryAcquire(ownershipLockName);
                        return lease is null ? AgentApiResult.Failure(AgentResultCode.AppBusy, 4)
                            : ExecuteSafelyAsync(execute, cancellationToken, writes: true).GetAwaiter().GetResult();
                    }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
                }
                else
                    result = await ExecuteSafelyAsync(execute, cancellationToken, writes: false);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            result = AgentApiResult.Failure(AgentResultCode.GuiLifecycleFailed, 5);
        }
        if (restoreGui)
        {
            var restored = await RestoreGuiAsync();
            result = result! with
            {
                UiRestore = restored,
                NextAction = restored is UiRestoreOutcome.Failed or UiRestoreOutcome.Deferred
                    ? "The GUI could not be restored. Start KotobaSenpai manually after the settings owner exits; do not repeat a completed save."
                    : result!.NextAction,
            };
        }
        return result!;
    }

    private static async Task<AgentApiResult> ExecuteSafelyAsync(
        Func<CancellationToken, Task<AgentApiResult>> execute, CancellationToken cancellationToken, bool writes)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            return await execute(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { return AgentApiResult.Failure(AgentResultCode.Cancelled, 130); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { return AgentApiResult.Failure(AgentResultCode.StorageFailed, 5); }
        catch (Exception)
        {
            return AgentApiResult.Failure(AgentResultCode.ConfigurationFailed, 5) with
            {
                Applied = writes ? null : false,
                NextAction = "Query status before retrying.",
            };
        }
    }

    private List<Process> FindRunningGui()
    {
        var result = new List<Process>();
        foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(appPath)))
        {
            try
            {
                if (process.Id != Environment.ProcessId && process.MainWindowHandle != nint.Zero
                    && string.Equals(process.MainModule?.FileName, Path.GetFullPath(appPath), StringComparison.OrdinalIgnoreCase)
                    && OpenProcessToken(process.Handle, 8, out var token))
                {
                    using (token)
                    using (var identity = new WindowsIdentity(token.DangerousGetHandle()))
                    using (var current = WindowsIdentity.GetCurrent())
                        if (current.User is { } currentUser && identity.User?.Equals(currentUser) == true)
                        {
                            result.Add(process);
                            continue;
                        }
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            process.Dispose();
        }
        return result;
    }

    private async Task<UiRestoreOutcome> RestoreGuiAsync()
    {
        try
        {
            var existing = FindRunningGui();
            if (existing.Count > 0)
            {
                existing.ForEach(process => process.Dispose());
                return UiRestoreOutcome.AlreadyRunning;
            }
            using (var lease = ConfigurationProcessLock.TryAcquire(ownershipLockName))
                if (lease is null)
                    return UiRestoreOutcome.Deferred;
            using var gui = Process.Start(new ProcessStartInfo(Path.GetFullPath(appPath))
                { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(Path.GetFullPath(appPath))! });
            if (gui is null)
                return UiRestoreOutcome.Failed;
            var timer = Stopwatch.StartNew();
            while (timer.Elapsed < TimeSpan.FromSeconds(10))
            {
                gui.Refresh();
                if (gui.HasExited)
                    return UiRestoreOutcome.Failed;
                if (gui.MainWindowHandle != nint.Zero)
                    return UiRestoreOutcome.Restored;
                await Task.Delay(50, CancellationToken.None);
            }
            return UiRestoreOutcome.Failed;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
        { return UiRestoreOutcome.Failed; }
    }

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(nint processHandle, uint desiredAccess, out SafeAccessTokenHandle tokenHandle);
}
