using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace KotobaSenpai.App.Tests;

internal readonly record struct ProcessRunResult(int ExitCode, string StandardError);

/// <summary>Launches child GUI test processes on a temporary hidden Win32 desktop when eligible.</summary>
internal static class HiddenDesktopProcessLauncher
{
    internal const string HiddenDesktopEnvironmentVariable = "KOTOBA_HIDDEN_DESKTOP";
    internal const string VisibleDesktopEnvironmentVariable = "KOTOBA_TEST_VISIBLE_DESKTOP";

    private static readonly object InheritableHandleLock = new();

    internal static bool ShouldUseHiddenDesktop()
        => ShouldUseHiddenDesktop(
            Environment.GetEnvironmentVariable(HiddenDesktopEnvironmentVariable),
            Environment.GetEnvironmentVariable(VisibleDesktopEnvironmentVariable),
            Environment.GetEnvironmentVariable("CI"),
            Environment.GetEnvironmentVariable("GITHUB_ACTIONS"));

    internal static bool ShouldUseHiddenDesktop(
        string? hiddenDesktop,
        string? visibleDesktop,
        string? ci,
        string? githubActions)
    {
        if (string.Equals(hiddenDesktop, "1", StringComparison.Ordinal))
        {
            return false;
        }

        if (string.Equals(visibleDesktop, "1", StringComparison.Ordinal))
        {
            return false;
        }

        if (string.Equals(ci, "true", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (string.Equals(githubActions, "true", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return true;
    }

    internal static async Task<ProcessRunResult> RunAsync(
        string filePath,
        IReadOnlyDictionary<string, string?> environmentOverrides,
        TimeSpan timeout,
        bool allowHiddenDesktop = true,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(filePath);
        ArgumentNullException.ThrowIfNull(environmentOverrides);

        if (allowHiddenDesktop && ShouldUseHiddenDesktop())
        {
            var hiddenResult = await TryRunOnHiddenDesktopAsync(
                filePath,
                environmentOverrides,
                timeout,
                cancellationToken).ConfigureAwait(false);
            if (hiddenResult is not null)
            {
                return hiddenResult.Value;
            }
        }

        return await RunOnCurrentDesktopAsync(
            filePath,
            environmentOverrides,
            timeout,
            cancellationToken).ConfigureAwait(false);
    }

    private static async Task<ProcessRunResult?> TryRunOnHiddenDesktopAsync(
        string filePath,
        IReadOnlyDictionary<string, string?> environmentOverrides,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var windowStationName = GetWindowStationName();
        var desktopName = "KotobaTest_" + Guid.NewGuid().ToString("N")[..12];
        var hDesktop = NativeMethods.CreateDesktopW(
            desktopName,
            null,
            nint.Zero,
            0,
            NativeMethods.GenericAll,
            nint.Zero);
        if (hDesktop == nint.Zero)
        {
            return null;
        }

        var errorFile = Path.Combine(
            Path.GetTempPath(),
            "kotoba-hd-" + Guid.NewGuid().ToString("N") + ".err.txt");

        var hIn = NativeMethods.InvalidHandleValue;
        var hOut = NativeMethods.InvalidHandleValue;
        var hErr = NativeMethods.InvalidHandleValue;
        var hJob = nint.Zero;
        var cmdLinePtr = nint.Zero;
        var envPtr = nint.Zero;
        var processInfo = default(NativeMethods.ProcessInformation);
        var handlesClosed = false;

        try
        {
            lock (InheritableHandleLock)
            {
                var securityAttributes = new NativeMethods.SecurityAttributes
                {
                    Length = Marshal.SizeOf<NativeMethods.SecurityAttributes>(),
                    SecurityDescriptor = nint.Zero,
                    InheritHandle = true,
                };

                hIn = NativeMethods.CreateFileW(
                    "NUL",
                    NativeMethods.GenericRead,
                    NativeMethods.FileShareRead | NativeMethods.FileShareWrite,
                    ref securityAttributes,
                    NativeMethods.OpenExisting,
                    NativeMethods.FileAttributeNormal,
                    nint.Zero);
                hOut = NativeMethods.CreateFileW(
                    "NUL",
                    NativeMethods.GenericWrite,
                    NativeMethods.FileShareRead | NativeMethods.FileShareWrite,
                    ref securityAttributes,
                    NativeMethods.OpenExisting,
                    NativeMethods.FileAttributeNormal,
                    nint.Zero);
                hErr = NativeMethods.CreateFileW(
                    errorFile,
                    NativeMethods.GenericWrite,
                    NativeMethods.FileShareRead | NativeMethods.FileShareWrite | NativeMethods.FileShareDelete,
                    ref securityAttributes,
                    NativeMethods.CreateAlways,
                    NativeMethods.FileAttributeNormal,
                    nint.Zero);

                if (!IsValidHandle(hIn) || !IsValidHandle(hOut) || !IsValidHandle(hErr))
                {
                    return null;
                }

                hJob = NativeMethods.CreateJobObjectW(nint.Zero, null);
                if (hJob != nint.Zero)
                {
                    var jobInfo = new NativeMethods.JobObjectExtendedLimitInformation();
                    jobInfo.BasicLimitInformation.LimitFlags = NativeMethods.JobObjectLimitKillOnJobClose;
                    _ = NativeMethods.SetInformationJobObject(
                        hJob,
                        NativeMethods.JobObjectExtendedLimitInformationClass,
                        ref jobInfo,
                        Marshal.SizeOf<NativeMethods.JobObjectExtendedLimitInformation>());
                }

                var commandLine = QuoteCommandLineArgument(filePath) + "\0";
                var commandBytes = Encoding.Unicode.GetBytes(commandLine);
                cmdLinePtr = Marshal.AllocHGlobal(commandBytes.Length);
                Marshal.Copy(commandBytes, 0, cmdLinePtr, commandBytes.Length);

                var environmentBlock = BuildEnvironmentBlock(environmentOverrides);
                var envBytes = Encoding.Unicode.GetBytes(environmentBlock);
                envPtr = Marshal.AllocHGlobal(envBytes.Length);
                Marshal.Copy(envBytes, 0, envPtr, envBytes.Length);

                var startupInfo = new NativeMethods.StartupInfo
                {
                    Size = Marshal.SizeOf<NativeMethods.StartupInfo>(),
                    Desktop = windowStationName + "\\" + desktopName,
                    Flags = NativeMethods.StartfUseStdHandles | NativeMethods.StartfUseShowWindow,
                    ShowWindow = 0,
                    StdInput = hIn,
                    StdOutput = hOut,
                    StdError = hErr,
                };

                const uint creationFlags =
                    NativeMethods.CreateNoWindow |
                    NativeMethods.CreateSuspended |
                    NativeMethods.CreateUnicodeEnvironment;

                var created = NativeMethods.CreateProcessW(
                    null,
                    cmdLinePtr,
                    nint.Zero,
                    nint.Zero,
                    true,
                    creationFlags,
                    envPtr,
                    AppContext.BaseDirectory,
                    ref startupInfo,
                    out processInfo);

                // Close parent stdio copies immediately so sibling launches cannot inherit them.
                CloseStdHandles(ref hIn, ref hOut, ref hErr);

                if (!created)
                {
                    return null;
                }
            }

            if (hJob != nint.Zero)
            {
                _ = NativeMethods.AssignProcessToJobObject(hJob, processInfo.ProcessHandle);
            }

            _ = NativeMethods.ResumeThread(processInfo.ThreadHandle);

            var exited = await WaitForProcessExitAsync(processInfo.ProcessHandle, timeout, cancellationToken)
                .ConfigureAwait(false);
            if (!exited)
            {
                // Closing the job object terminates the entire child process tree.
                if (hJob != nint.Zero)
                {
                    _ = NativeMethods.CloseHandle(hJob);
                    hJob = nint.Zero;
                }
                else
                {
                    _ = NativeMethods.TerminateProcess(processInfo.ProcessHandle, 124);
                }

                _ = NativeMethods.WaitForSingleObject(processInfo.ProcessHandle, 5000);
                cancellationToken.ThrowIfCancellationRequested();
                throw new TimeoutException($"Hidden desktop process '{filePath}' timed out after {timeout}.");
            }

            var exitCode = NativeMethods.GetExitCodeProcess(processInfo.ProcessHandle, out var rawExitCode)
                ? unchecked((int)rawExitCode)
                : 1;

            CloseHandles(ref processInfo, ref hJob, ref hIn, ref hOut, ref hErr, ref envPtr, ref cmdLinePtr, ref hDesktop);
            handlesClosed = true;

            var stderr = File.Exists(errorFile)
                ? await ReadSharedTextAsync(errorFile, cancellationToken).ConfigureAwait(false)
                : string.Empty;
            return new ProcessRunResult(exitCode, stderr);
        }
        finally
        {
            if (!handlesClosed)
            {
                CloseHandles(ref processInfo, ref hJob, ref hIn, ref hOut, ref hErr, ref envPtr, ref cmdLinePtr, ref hDesktop);
            }

            TryDeleteFile(errorFile);
        }
    }

    private static async Task<ProcessRunResult> RunOnCurrentDesktopAsync(
        string filePath,
        IReadOnlyDictionary<string, string?> environmentOverrides,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo(filePath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardError = true,
        };

        foreach (var entry in environmentOverrides)
        {
            if (entry.Value is null)
            {
                startInfo.Environment.Remove(entry.Key);
            }
            else
            {
                startInfo.Environment[entry.Key] = entry.Value;
            }
        }

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException($"Failed to start process '{filePath}'.");
        var errorsTask = process.StandardError.ReadToEndAsync(cancellationToken);
        try
        {
            await process.WaitForExitAsync(cancellationToken).WaitAsync(timeout, cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }

        var errors = await errorsTask.ConfigureAwait(false);
        return new ProcessRunResult(process.ExitCode, errors);
    }

    private static async Task<bool> WaitForProcessExitAsync(
        nint processHandle,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        if (NativeMethods.WaitForSingleObject(processHandle, 0) == NativeMethods.WaitObject0)
        {
            return true;
        }

        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var waitHandle = new RawWaitHandle(processHandle);
        using var unregistered = new ManualResetEvent(initialState: false);
        RegisteredWaitHandle? registration = null;
        CancellationTokenRegistration tokenRegistration = default;

        registration = ThreadPool.RegisterWaitForSingleObject(
            waitHandle,
            static (state, timedOut) => ((TaskCompletionSource<bool>)state!).TrySetResult(!timedOut),
            completion,
            timeout,
            executeOnlyOnce: true);

        if (cancellationToken.CanBeCanceled)
        {
            tokenRegistration = cancellationToken.Register(
                static state => ((TaskCompletionSource<bool>)state!).TrySetResult(false),
                completion);
        }

        try
        {
            return await completion.Task.ConfigureAwait(false);
        }
        finally
        {
            tokenRegistration.Dispose();
            if (registration.Unregister(unregistered))
            {
                _ = unregistered.WaitOne(TimeSpan.FromSeconds(5));
            }
        }
    }

    private static void CloseHandles(
        ref NativeMethods.ProcessInformation processInfo,
        ref nint hJob,
        ref nint hIn,
        ref nint hOut,
        ref nint hErr,
        ref nint envPtr,
        ref nint cmdLinePtr,
        ref nint hDesktop)
    {
        if (processInfo.ThreadHandle != nint.Zero)
        {
            _ = NativeMethods.CloseHandle(processInfo.ThreadHandle);
            processInfo.ThreadHandle = nint.Zero;
        }

        if (processInfo.ProcessHandle != nint.Zero)
        {
            _ = NativeMethods.CloseHandle(processInfo.ProcessHandle);
            processInfo.ProcessHandle = nint.Zero;
        }

        // Close the job object before CloseDesktop so descendants cannot hold the desktop open.
        if (hJob != nint.Zero)
        {
            _ = NativeMethods.CloseHandle(hJob);
            hJob = nint.Zero;
        }

        CloseStdHandles(ref hIn, ref hOut, ref hErr);

        if (envPtr != nint.Zero)
        {
            Marshal.FreeHGlobal(envPtr);
            envPtr = nint.Zero;
        }

        if (cmdLinePtr != nint.Zero)
        {
            Marshal.FreeHGlobal(cmdLinePtr);
            cmdLinePtr = nint.Zero;
        }

        if (hDesktop != nint.Zero)
        {
            _ = NativeMethods.CloseDesktop(hDesktop);
            hDesktop = nint.Zero;
        }
    }

    private static string GetWindowStationName()
    {
        var winsta = NativeMethods.GetProcessWindowStation();
        if (winsta != nint.Zero)
        {
            var buffer = new byte[512];
            if (NativeMethods.GetUserObjectInformationW(
                winsta,
                NativeMethods.UoiName,
                buffer,
                buffer.Length,
                out var needed))
            {
                var byteCount = needed > 0 && needed <= buffer.Length ? needed : buffer.Length;
                var name = Encoding.Unicode.GetString(buffer, 0, byteCount).TrimEnd('\0');
                if (!string.IsNullOrEmpty(name))
                {
                    return name;
                }
            }
        }

        return "WinSta0";
    }

    private static string BuildEnvironmentBlock(IReadOnlyDictionary<string, string?> environmentOverrides)
    {
        var merged = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (System.Collections.DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            var key = entry.Key as string;
            if (!string.IsNullOrEmpty(key))
            {
                merged[key] = entry.Value as string ?? string.Empty;
            }
        }

        foreach (var entry in environmentOverrides)
        {
            if (entry.Value is null)
            {
                merged.Remove(entry.Key);
            }
            else
            {
                merged[entry.Key] = entry.Value;
            }
        }

        merged[HiddenDesktopEnvironmentVariable] = "1";

        var builder = new StringBuilder();
        foreach (var pair in merged)
        {
            builder.Append(pair.Key).Append('=').Append(pair.Value).Append('\0');
        }

        builder.Append('\0');
        return builder.ToString();
    }

    private static string QuoteCommandLineArgument(string value)
    {
        if (value.Length == 0)
        {
            return "\"\"";
        }

        if (!value.AsSpan().ContainsAny(' ', '\t', '"'))
        {
            return value;
        }

        var builder = new StringBuilder(value.Length + 2);
        builder.Append('"');
        var backslashes = 0;
        foreach (var ch in value)
        {
            if (ch == '\\')
            {
                backslashes++;
            }
            else if (ch == '"')
            {
                builder.Append('\\', (backslashes * 2) + 1).Append('"');
                backslashes = 0;
            }
            else
            {
                if (backslashes > 0)
                {
                    builder.Append('\\', backslashes);
                    backslashes = 0;
                }

                builder.Append(ch);
            }
        }

        if (backslashes > 0)
        {
            builder.Append('\\', backslashes * 2);
        }

        builder.Append('"');
        return builder.ToString();
    }

    private static void CloseStdHandles(ref nint hIn, ref nint hOut, ref nint hErr)
    {
        if (IsValidHandle(hIn))
        {
            _ = NativeMethods.CloseHandle(hIn);
            hIn = NativeMethods.InvalidHandleValue;
        }

        if (IsValidHandle(hOut))
        {
            _ = NativeMethods.CloseHandle(hOut);
            hOut = NativeMethods.InvalidHandleValue;
        }

        if (IsValidHandle(hErr))
        {
            _ = NativeMethods.CloseHandle(hErr);
            hErr = NativeMethods.InvalidHandleValue;
        }
    }

    private static async Task<string> ReadSharedTextAsync(string path, CancellationToken cancellationToken)
    {
        const FileShare share = FileShare.ReadWrite | FileShare.Delete;
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, share, 4096, useAsync: true);
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
    }

    private static bool IsValidHandle(nint handle)
        => handle != nint.Zero && handle != NativeMethods.InvalidHandleValue;

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private sealed class RawWaitHandle : WaitHandle
    {
        public RawWaitHandle(nint nativeHandle)
        {
            SafeWaitHandle = new Microsoft.Win32.SafeHandles.SafeWaitHandle(nativeHandle, ownsHandle: false);
        }
    }

    private static class NativeMethods
    {
        public const uint GenericAll = 0x10000000;
        public const uint GenericRead = 0x80000000;
        public const uint GenericWrite = 0x40000000;
        public const uint FileShareRead = 0x00000001;
        public const uint FileShareWrite = 0x00000002;
        public const uint FileShareDelete = 0x00000004;
        public const uint CreateAlways = 2;
        public const uint OpenExisting = 3;
        public const uint FileAttributeNormal = 0x00000080;
        public const int UoiName = 2;
        public const int StartfUseShowWindow = 0x00000001;
        public const int StartfUseStdHandles = 0x00000100;
        public const uint CreateSuspended = 0x00000004;
        public const uint CreateUnicodeEnvironment = 0x00000400;
        public const uint CreateNoWindow = 0x08000000;
        public const uint WaitObject0 = 0x00000000;
        public const int JobObjectExtendedLimitInformationClass = 9;
        public const uint JobObjectLimitKillOnJobClose = 0x00002000;

        public static readonly nint InvalidHandleValue = new(-1);

        [StructLayout(LayoutKind.Sequential)]
        public struct SecurityAttributes
        {
            public int Length;
            public nint SecurityDescriptor;
            [MarshalAs(UnmanagedType.Bool)]
            public bool InheritHandle;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct StartupInfo
        {
            public int Size;
            public string? Reserved;
            public string? Desktop;
            public string? Title;
            public int X;
            public int Y;
            public int XSize;
            public int YSize;
            public int XCountChars;
            public int YCountChars;
            public int FillAttribute;
            public int Flags;
            public short ShowWindow;
            public short Reserved2Length;
            public nint Reserved2;
            public nint StdInput;
            public nint StdOutput;
            public nint StdError;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct ProcessInformation
        {
            public nint ProcessHandle;
            public nint ThreadHandle;
            public int ProcessId;
            public int ThreadId;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct JobObjectBasicLimitInformation
        {
            public long PerProcessUserTimeLimit;
            public long PerJobUserTimeLimit;
            public uint LimitFlags;
            public nuint MinimumWorkingSetSize;
            public nuint MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public nuint Affinity;
            public uint PriorityClass;
            public uint SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct IoCounters
        {
            public ulong ReadOperationCount;
            public ulong WriteOperationCount;
            public ulong OtherOperationCount;
            public ulong ReadTransferCount;
            public ulong WriteTransferCount;
            public ulong OtherTransferCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct JobObjectExtendedLimitInformation
        {
            public JobObjectBasicLimitInformation BasicLimitInformation;
            public IoCounters IoInfo;
            public nuint ProcessMemoryLimit;
            public nuint JobMemoryLimit;
            public nuint PeakProcessMemoryUsed;
            public nuint PeakJobMemoryUsed;
        }

        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern nint CreateDesktopW(
            string lpszDesktop,
            string? lpszDevice,
            nint pDevmode,
            uint dwFlags,
            uint dwDesiredAccess,
            nint lpsa);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool CloseDesktop(nint hDesktop);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern nint GetProcessWindowStation();

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetUserObjectInformationW(
            nint hObj,
            int nIndex,
            [Out] byte[] pvInfo,
            int nLength,
            out int lpnLengthNeeded);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool CreateProcessW(
            string? lpApplicationName,
            nint lpCommandLine,
            nint lpProcessAttributes,
            nint lpThreadAttributes,
            [MarshalAs(UnmanagedType.Bool)] bool bInheritHandles,
            uint dwCreationFlags,
            nint lpEnvironment,
            string lpCurrentDirectory,
            ref StartupInfo lpStartupInfo,
            out ProcessInformation lpProcessInformation);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern nint CreateFileW(
            string lpFileName,
            uint dwDesiredAccess,
            uint dwShareMode,
            ref SecurityAttributes lpSecurityAttributes,
            uint dwCreationDisposition,
            uint dwFlagsAndAttributes,
            nint hTemplateFile);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern uint WaitForSingleObject(nint hHandle, uint dwMilliseconds);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetExitCodeProcess(nint hProcess, out uint lpExitCode);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern uint ResumeThread(nint hThread);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool TerminateProcess(nint hProcess, uint uExitCode);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool CloseHandle(nint hObject);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern nint CreateJobObjectW(nint lpJobAttributes, string? lpName);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetInformationJobObject(
            nint hJob,
            int infoClass,
            ref JobObjectExtendedLimitInformation info,
            int length);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool AssignProcessToJobObject(nint hJob, nint hProcess);
    }
}
