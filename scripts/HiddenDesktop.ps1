<#
.SYNOPSIS
Shared Windows hidden-desktop process runner for KotobaSenpai test and verification scripts.

.DESCRIPTION
Runs GUI test processes on a temporary Win32 desktop inside the current window station
without switching the user's active desktop. Compatible with both Windows PowerShell 5.1
and PowerShell 7 (pwsh).

Environment variables:
  KOTOBA_HIDDEN_DESKTOP=1       Set on child processes running inside a hidden desktop to prevent nesting.
  KOTOBA_TEST_VISIBLE_DESKTOP=1 Opt out and run on the caller's active desktop.
#>

if (-not ([System.Management.Automation.PSTypeName]'KotobaHiddenDesktopRunner').Type) {
    $hiddenDesktopSource = @'
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

public sealed class KotobaHiddenDesktopRunResult
{
    public int ExitCode { get; set; }
    public bool TimedOut { get; set; }
    public bool Unavailable { get; set; }
    public int Win32Error { get; set; }
}

public static class KotobaHiddenDesktopRunner
{
    private const uint GENERIC_ALL = 0x10000000;
    private const uint GENERIC_READ = 0x80000000;
    private const uint GENERIC_WRITE = 0x40000000;
    private const uint FILE_SHARE_READ = 0x00000001;
    private const uint FILE_SHARE_WRITE = 0x00000002;
    private const uint CREATE_ALWAYS = 2;
    private const uint OPEN_EXISTING = 3;
    private const uint FILE_ATTRIBUTE_NORMAL = 0x00000080;
    private const int UOI_NAME = 2;
    private const int STARTF_USESHOWWINDOW = 0x00000001;
    private const int STARTF_USESTDHANDLES = 0x00000100;
    private const uint CREATE_SUSPENDED = 0x00000004;
    private const uint CREATE_UNICODE_ENVIRONMENT = 0x00000400;
    private const uint CREATE_NO_WINDOW = 0x08000000;
    private const uint WAIT_OBJECT_0 = 0x00000000;
    private const uint WAIT_TIMEOUT = 0x00000102;
    private const uint INFINITE = 0xFFFFFFFF;
    private const int JobObjectExtendedLimitInformation = 9;
    private const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x00002000;

    private static readonly IntPtr InvalidHandleValue = new IntPtr(-1);

    [StructLayout(LayoutKind.Sequential)]
    private struct SECURITY_ATTRIBUTES
    {
        public int nLength;
        public IntPtr lpSecurityDescriptor;
        [MarshalAs(UnmanagedType.Bool)] public bool bInheritHandle;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct STARTUPINFO
    {
        public int cb;
        public string lpReserved;
        public string lpDesktop;
        public string lpTitle;
        public int dwX;
        public int dwY;
        public int dwXSize;
        public int dwYSize;
        public int dwXCountChars;
        public int dwYCountChars;
        public int dwFillAttribute;
        public int dwFlags;
        public short wShowWindow;
        public short cbReserved2;
        public IntPtr lpReserved2;
        public IntPtr hStdInput;
        public IntPtr hStdOutput;
        public IntPtr hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_INFORMATION
    {
        public IntPtr hProcess;
        public IntPtr hThread;
        public int dwProcessId;
        public int dwThreadId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize;
        public UIntPtr MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IO_COUNTERS
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
        public IO_COUNTERS IoInfo;
        public UIntPtr ProcessMemoryLimit;
        public UIntPtr JobMemoryLimit;
        public UIntPtr PeakProcessMemoryUsed;
        public UIntPtr PeakJobMemoryUsed;
    }

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateDesktopW(
        string lpszDesktop,
        string lpszDevice,
        IntPtr pDevmode,
        uint dwFlags,
        uint dwDesiredAccess,
        IntPtr lpsa);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseDesktop(IntPtr hDesktop);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr GetProcessWindowStation();

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetUserObjectInformationW(
        IntPtr hObj,
        int nIndex,
        [Out] byte[] pvInfo,
        int nLength,
        out int lpnLengthNeeded);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateProcessW(
        string lpApplicationName,
        IntPtr lpCommandLine,
        IntPtr lpProcessAttributes,
        IntPtr lpThreadAttributes,
        [MarshalAs(UnmanagedType.Bool)] bool bInheritHandles,
        uint dwCreationFlags,
        IntPtr lpEnvironment,
        string lpCurrentDirectory,
        ref STARTUPINFO lpStartupInfo,
        out PROCESS_INFORMATION lpProcessInformation);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateFileW(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        ref SECURITY_ATTRIBUTES lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(IntPtr hHandle, uint dwMilliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetExitCodeProcess(IntPtr hProcess, out uint lpExitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint ResumeThread(IntPtr hThread);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateJobObjectW(IntPtr lpJobAttributes, string lpName);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetInformationJobObject(
        IntPtr hJob,
        int infoClass,
        ref JOBOBJECT_EXTENDED_LIMIT_INFORMATION info,
        int length);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AssignProcessToJobObject(IntPtr hJob, IntPtr hProcess);

    private static string GetWindowStationName()
    {
        IntPtr winsta = GetProcessWindowStation();
        if (winsta != IntPtr.Zero)
        {
            byte[] buffer = new byte[512];
            int needed;
            if (GetUserObjectInformationW(winsta, UOI_NAME, buffer, buffer.Length, out needed))
            {
                int byteCount = needed > 0 && needed <= buffer.Length ? needed : buffer.Length;
                string name = Encoding.Unicode.GetString(buffer, 0, byteCount).TrimEnd('\0');
                if (!string.IsNullOrEmpty(name))
                {
                    return name;
                }
            }
        }
        return "WinSta0";
    }

    private static bool IsValidHandle(IntPtr handle)
    {
        return handle != IntPtr.Zero && handle != InvalidHandleValue;
    }

    public static KotobaHiddenDesktopRunResult Run(
        string commandLine,
        string workingDirectory,
        string environmentBlock,
        string outFile,
        string errFile,
        int timeoutSeconds)
    {
        string winstaName = GetWindowStationName();
        string desktopName = "KotobaTest_" + Guid.NewGuid().ToString("N").Substring(0, 12);
        IntPtr hDesktop = CreateDesktopW(desktopName, null, IntPtr.Zero, 0, GENERIC_ALL, IntPtr.Zero);
        if (hDesktop == IntPtr.Zero)
        {
            return new KotobaHiddenDesktopRunResult
            {
                Unavailable = true,
                Win32Error = Marshal.GetLastWin32Error(),
            };
        }

        IntPtr hIn = InvalidHandleValue;
        IntPtr hOut = InvalidHandleValue;
        IntPtr hErr = InvalidHandleValue;
        IntPtr hJob = IntPtr.Zero;
        IntPtr cmdLinePtr = IntPtr.Zero;
        IntPtr envPtr = IntPtr.Zero;
        PROCESS_INFORMATION pi = new PROCESS_INFORMATION();

        try
        {
            SECURITY_ATTRIBUTES sa = new SECURITY_ATTRIBUTES
            {
                nLength = Marshal.SizeOf(typeof(SECURITY_ATTRIBUTES)),
                lpSecurityDescriptor = IntPtr.Zero,
                bInheritHandle = true,
            };

            hIn = CreateFileW("NUL", GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE, ref sa, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, IntPtr.Zero);
            hOut = CreateFileW(outFile, GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE, ref sa, CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, IntPtr.Zero);
            hErr = CreateFileW(errFile, GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE, ref sa, CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, IntPtr.Zero);

            if (!IsValidHandle(hIn) || !IsValidHandle(hOut) || !IsValidHandle(hErr))
            {
                return new KotobaHiddenDesktopRunResult
                {
                    Unavailable = true,
                    Win32Error = Marshal.GetLastWin32Error(),
                };
            }

            hJob = CreateJobObjectW(IntPtr.Zero, null);
            if (hJob != IntPtr.Zero)
            {
                JOBOBJECT_EXTENDED_LIMIT_INFORMATION jobInfo = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
                jobInfo.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;
                SetInformationJobObject(hJob, JobObjectExtendedLimitInformation, ref jobInfo, Marshal.SizeOf(jobInfo));
            }

            byte[] cmdBytes = Encoding.Unicode.GetBytes(commandLine + "\0");
            cmdLinePtr = Marshal.AllocHGlobal(cmdBytes.Length);
            Marshal.Copy(cmdBytes, 0, cmdLinePtr, cmdBytes.Length);

            uint creationFlags = CREATE_NO_WINDOW | CREATE_SUSPENDED | CREATE_UNICODE_ENVIRONMENT;
            if (environmentBlock != null)
            {
                byte[] envBytes = Encoding.Unicode.GetBytes(environmentBlock);
                envPtr = Marshal.AllocHGlobal(envBytes.Length);
                Marshal.Copy(envBytes, 0, envPtr, envBytes.Length);
            }

            STARTUPINFO si = new STARTUPINFO
            {
                cb = Marshal.SizeOf(typeof(STARTUPINFO)),
                lpDesktop = winstaName + "\\" + desktopName,
                dwFlags = STARTF_USESTDHANDLES | STARTF_USESHOWWINDOW,
                wShowWindow = 0,
                hStdInput = hIn,
                hStdOutput = hOut,
                hStdError = hErr,
            };

            if (!CreateProcessW(null, cmdLinePtr, IntPtr.Zero, IntPtr.Zero, true, creationFlags, envPtr, workingDirectory, ref si, out pi))
            {
                return new KotobaHiddenDesktopRunResult
                {
                    Unavailable = true,
                    Win32Error = Marshal.GetLastWin32Error(),
                };
            }

            if (hJob != IntPtr.Zero)
            {
                AssignProcessToJobObject(hJob, pi.hProcess);
            }

            ResumeThread(pi.hThread);

            uint waitMs = timeoutSeconds > 0 ? (uint)Math.Min((long)timeoutSeconds * 1000L, (long)(uint.MaxValue - 1)) : INFINITE;
            uint waitResult = WaitForSingleObject(pi.hProcess, waitMs);
            if (waitResult == WAIT_TIMEOUT)
            {
                return new KotobaHiddenDesktopRunResult
                {
                    ExitCode = 124,
                    TimedOut = true,
                };
            }

            if (waitResult != WAIT_OBJECT_0)
            {
                return new KotobaHiddenDesktopRunResult
                {
                    ExitCode = 1,
                    Win32Error = Marshal.GetLastWin32Error(),
                };
            }

            uint exitCode;
            if (!GetExitCodeProcess(pi.hProcess, out exitCode))
            {
                return new KotobaHiddenDesktopRunResult
                {
                    ExitCode = 1,
                    Win32Error = Marshal.GetLastWin32Error(),
                };
            }

            return new KotobaHiddenDesktopRunResult
            {
                ExitCode = (int)exitCode,
            };
        }
        finally
        {
            if (pi.hThread != IntPtr.Zero)
            {
                CloseHandle(pi.hThread);
            }

            if (pi.hProcess != IntPtr.Zero)
            {
                CloseHandle(pi.hProcess);
            }

            // Close the job object before CloseDesktop so any remaining descendants terminate first.
            if (hJob != IntPtr.Zero)
            {
                CloseHandle(hJob);
            }

            if (IsValidHandle(hIn))
            {
                CloseHandle(hIn);
            }

            if (IsValidHandle(hOut))
            {
                CloseHandle(hOut);
            }

            if (IsValidHandle(hErr))
            {
                CloseHandle(hErr);
            }

            if (envPtr != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(envPtr);
            }

            if (cmdLinePtr != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(cmdLinePtr);
            }

            CloseDesktop(hDesktop);
        }
    }
}
'@
    Add-Type -TypeDefinition $hiddenDesktopSource
}

function Test-KotobaHiddenDesktopRequested {
    param(
        [switch]$VisibleDesktop
    )

    if ($VisibleDesktop) { return $false }
    if ($env:KOTOBA_TEST_VISIBLE_DESKTOP -eq '1') { return $false }
    if ($env:KOTOBA_HIDDEN_DESKTOP -eq '1') { return $false }
    if ($env:CI -eq 'true') { return $false }
    if ($env:GITHUB_ACTIONS -eq 'true') { return $false }
    return $true
}

function Format-KotobaWindowsArgument {
    param(
        [AllowEmptyString()][string]$Value
    )

    if ($null -eq $Value -or $Value.Length -eq 0) {
        return '""'
    }

    if ($Value -notmatch '[\s"]') {
        return $Value
    }

    $sb = New-Object System.Text.StringBuilder
    [void]$sb.Append('"')
    $backslashes = 0
    for ($i = 0; $i -lt $Value.Length; $i++) {
        $ch = $Value[$i]
        if ($ch -eq '\') {
            $backslashes++
        }
        elseif ($ch -eq '"') {
            [void]$sb.Append('\', ($backslashes * 2) + 1)
            [void]$sb.Append('"')
            $backslashes = 0
        }
        else {
            if ($backslashes -gt 0) {
                [void]$sb.Append('\', $backslashes)
                $backslashes = 0
            }
            [void]$sb.Append($ch)
        }
    }

    if ($backslashes -gt 0) {
        [void]$sb.Append('\', $backslashes * 2)
    }
    [void]$sb.Append('"')
    return $sb.ToString()
}

function Format-KotobaCommandLine {
    param(
        [Parameter(Mandatory = $true)][string]$FilePath,
        [string[]]$ArgumentList = @()
    )

    $parts = New-Object 'System.Collections.Generic.List[string]'
    $parts.Add((Format-KotobaWindowsArgument -Value $FilePath))
    foreach ($arg in $ArgumentList) {
        $parts.Add((Format-KotobaWindowsArgument -Value $arg))
    }
    return ($parts -join ' ')
}

function New-KotobaEnvironmentBlock {
    param(
        [hashtable]$Environment
    )

    $merged = New-Object 'System.Collections.Generic.SortedDictionary[string,string]' ([System.StringComparer]::OrdinalIgnoreCase)
    $current = [System.Environment]::GetEnvironmentVariables()
    foreach ($entry in $current.GetEnumerator()) {
        $key = [string]$entry.Key
        if (-not [string]::IsNullOrEmpty($key)) {
            $merged[$key] = [string]$entry.Value
        }
    }

    if ($Environment) {
        foreach ($key in $Environment.Keys) {
            $value = $Environment[$key]
            if ($null -eq $value) {
                [void]$merged.Remove([string]$key)
            }
            else {
                $merged[[string]$key] = [string]$value
            }
        }
    }

    $merged['KOTOBA_HIDDEN_DESKTOP'] = '1'

    $sb = New-Object System.Text.StringBuilder
    foreach ($kvp in $merged.GetEnumerator()) {
        [void]$sb.Append($kvp.Key)
        [void]$sb.Append('=')
        [void]$sb.Append($kvp.Value)
        [void]$sb.Append([char]0)
    }
    [void]$sb.Append([char]0)
    return $sb.ToString()
}

function Invoke-KotobaCurrentDesktopFallback {
    param(
        [string]$FilePath,
        [string[]]$ArgumentList,
        [string]$WorkingDirectory,
        [hashtable]$Environment,
        [int]$TimeoutSeconds
    )

    $startInfo = New-Object System.Diagnostics.ProcessStartInfo
    $startInfo.FileName = $FilePath
    $argParts = New-Object 'System.Collections.Generic.List[string]'
    foreach ($arg in $ArgumentList) {
        $argParts.Add((Format-KotobaWindowsArgument -Value $arg))
    }
    $startInfo.Arguments = ($argParts -join ' ')
    $startInfo.WorkingDirectory = $WorkingDirectory
    $startInfo.UseShellExecute = $false
    $startInfo.CreateNoWindow = $true
    $startInfo.RedirectStandardOutput = $true
    $startInfo.RedirectStandardError = $true

    if ($Environment) {
        foreach ($key in $Environment.Keys) {
            $value = $Environment[$key]
            if ($null -eq $value) {
                $startInfo.EnvironmentVariables.Remove([string]$key)
            }
            else {
                $startInfo.EnvironmentVariables[[string]$key] = [string]$value
            }
        }
    }

    $process = New-Object System.Diagnostics.Process
    $process.StartInfo = $startInfo
    $timedOut = $false
    try {
        [void]$process.Start()
        $stdoutTask = $process.StandardOutput.ReadToEndAsync()
        $stderrTask = $process.StandardError.ReadToEndAsync()
        if ($TimeoutSeconds -gt 0) {
            $timeoutMs = [Math]::Max(1000, $TimeoutSeconds * 1000)
            if (-not $process.WaitForExit($timeoutMs)) {
                $timedOut = $true
                try {
                    & taskkill.exe /T /F /PID $process.Id 2>&1 | Out-Null
                }
                catch {
                    try { $process.Kill() } catch { }
                }
                [void]$process.WaitForExit(5000)
            }
        }
        else {
            $process.WaitForExit()
        }
        $stdout = $stdoutTask.GetAwaiter().GetResult()
        $stderr = $stderrTask.GetAwaiter().GetResult()
        $exitCode = if ($timedOut) { 124 } else { $process.ExitCode }
        return [PSCustomObject]@{
            ExitCode          = $exitCode
            TimedOut          = $timedOut
            StdOut            = $stdout
            StdErr            = $stderr
            UsedHiddenDesktop = $false
        }
    }
    finally {
        $process.Dispose()
    }
}

function Read-KotobaSharedText {
    param(
        [Parameter(Mandatory = $true)][string]$Path
    )

    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) {
        return ''
    }

    $share = [System.IO.FileShare]::ReadWrite -bor [System.IO.FileShare]::Delete
    $stream = New-Object System.IO.FileStream ($Path, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, $share)
    try {
        $reader = New-Object System.IO.StreamReader ($stream, [System.Text.Encoding]::UTF8, $true)
        try {
            return $reader.ReadToEnd()
        }
        finally {
            $reader.Dispose()
        }
    }
    finally {
        $stream.Dispose()
    }
}

function Invoke-OnHiddenDesktop {
    param(
        [Parameter(Mandatory = $true)][string]$FilePath,
        [string[]]$ArgumentList = @(),
        [string]$WorkingDirectory = (Get-Location).Path,
        [hashtable]$Environment,
        [int]$TimeoutSeconds = 0
    )

    $tempRoot = [System.IO.Path]::GetTempPath()
    $runId = [Guid]::NewGuid().ToString('N')
    $outFile = Join-Path $tempRoot ("kotoba-hd-" + $runId + ".out.txt")
    $errFile = Join-Path $tempRoot ("kotoba-hd-" + $runId + ".err.txt")

    try {
        $commandLine = Format-KotobaCommandLine -FilePath $FilePath -ArgumentList $ArgumentList
        $envBlock = New-KotobaEnvironmentBlock -Environment $Environment
        $run = [KotobaHiddenDesktopRunner]::Run($commandLine, $WorkingDirectory, $envBlock, $outFile, $errFile, $TimeoutSeconds)

        if ($run.Unavailable) {
            Write-Host ("[WARN] Hidden desktop unavailable (Win32 error {0}); falling back to current desktop." -f $run.Win32Error)
            return Invoke-KotobaCurrentDesktopFallback -FilePath $FilePath -ArgumentList $ArgumentList -WorkingDirectory $WorkingDirectory -Environment $Environment -TimeoutSeconds $TimeoutSeconds
        }

        $stdout = Read-KotobaSharedText -Path $outFile
        $stderr = Read-KotobaSharedText -Path $errFile

        return [PSCustomObject]@{
            ExitCode          = $run.ExitCode
            TimedOut          = $run.TimedOut
            StdOut            = $stdout
            StdErr            = $stderr
            UsedHiddenDesktop = $true
        }
    }
    finally {
        if (Test-Path -LiteralPath $outFile -PathType Leaf) {
            Remove-Item -LiteralPath $outFile -Force -ErrorAction SilentlyContinue
        }
        if (Test-Path -LiteralPath $errFile -PathType Leaf) {
            Remove-Item -LiteralPath $errFile -Force -ErrorAction SilentlyContinue
        }
    }
}
