using System.Runtime.InteropServices;

namespace KotobaSenpai.Platform.Windows.Capture;

/// <summary>Inspects Win32 process tokens and integrity levels to detect UIPI elevation barriers.</summary>
internal static class ProcessElevationProbe
{
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint TokenQuery = 0x0008;
    private const int TokenElevationClass = 20;
    private const int TokenIntegrityLevelClass = 25;
    private const int ErrorAccessDenied = 5;

    private static readonly Lazy<bool> CurrentElevated = new(ReadCurrentProcessElevated);
    private static readonly Lazy<int?> CurrentIntegrityRid = new(ReadCurrentProcessIntegrityRid);

    internal static bool IsCurrentProcessElevated() => CurrentElevated.Value;

    internal static bool RequiresElevationForProcess(uint processId)
    {
        if (processId == 0 || CurrentElevated.Value)
            return false;

        nint processHandle = nint.Zero;
        nint tokenHandle = nint.Zero;
        try
        {
            processHandle = Native.OpenProcess(ProcessQueryLimitedInformation, false, processId);
            if (processHandle == nint.Zero)
            {
                var openProcessError = Marshal.GetLastWin32Error();
                return EvaluateProcessRequiresElevation(
                    currentProcessElevated: false,
                    currentIntegrityRid: CurrentIntegrityRid.Value,
                    openProcessError: openProcessError,
                    openTokenError: 0,
                    targetElevated: null,
                    targetIntegrityRid: null);
            }

            if (!Native.OpenProcessToken(processHandle, TokenQuery, out tokenHandle))
            {
                var openTokenError = Marshal.GetLastWin32Error();
                return EvaluateProcessRequiresElevation(
                    currentProcessElevated: false,
                    currentIntegrityRid: CurrentIntegrityRid.Value,
                    openProcessError: 0,
                    openTokenError: openTokenError,
                    targetElevated: null,
                    targetIntegrityRid: null);
            }

            var targetElevated = ReadTokenElevated(tokenHandle);
            var targetIntegrity = ReadTokenIntegrityRid(tokenHandle);
            return EvaluateProcessRequiresElevation(
                currentProcessElevated: false,
                currentIntegrityRid: CurrentIntegrityRid.Value,
                openProcessError: 0,
                openTokenError: 0,
                targetElevated: targetElevated,
                targetIntegrityRid: targetIntegrity);
        }
        finally
        {
            if (tokenHandle != nint.Zero)
                Native.CloseHandle(tokenHandle);
            if (processHandle != nint.Zero)
                Native.CloseHandle(processHandle);
        }
    }

    internal static bool EvaluateProcessRequiresElevation(
        bool currentProcessElevated,
        int? currentIntegrityRid,
        int openProcessError,
        int openTokenError,
        bool? targetElevated,
        int? targetIntegrityRid)
    {
        if (currentProcessElevated)
            return false;

        if (openProcessError == ErrorAccessDenied)
            return true;
        if (openProcessError != 0)
            return false;

        if (openTokenError == ErrorAccessDenied)
            return true;
        if (openTokenError != 0)
            return false;

        if (targetElevated == true)
            return true;

        return currentIntegrityRid.HasValue
            && targetIntegrityRid.HasValue
            && targetIntegrityRid.Value > currentIntegrityRid.Value;
    }

    private static bool ReadCurrentProcessElevated()
    {
        nint tokenHandle = nint.Zero;
        try
        {
            return Native.OpenProcessToken(Native.GetCurrentProcess(), TokenQuery, out tokenHandle)
                && ReadTokenElevated(tokenHandle) == true;
        }
        finally
        {
            if (tokenHandle != nint.Zero)
                Native.CloseHandle(tokenHandle);
        }
    }

    private static int? ReadCurrentProcessIntegrityRid()
    {
        nint tokenHandle = nint.Zero;
        try
        {
            return Native.OpenProcessToken(Native.GetCurrentProcess(), TokenQuery, out tokenHandle)
                ? ReadTokenIntegrityRid(tokenHandle)
                : null;
        }
        finally
        {
            if (tokenHandle != nint.Zero)
                Native.CloseHandle(tokenHandle);
        }
    }

    private static bool? ReadTokenElevated(nint tokenHandle)
    {
        var size = sizeof(int);
        var buffer = Marshal.AllocHGlobal(size);
        try
        {
            if (!Native.GetTokenInformation(tokenHandle, TokenElevationClass, buffer, size, out _))
                return null;
            return Marshal.ReadInt32(buffer) != 0;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static int? ReadTokenIntegrityRid(nint tokenHandle)
    {
        Native.GetTokenInformation(tokenHandle, TokenIntegrityLevelClass, nint.Zero, 0, out var requiredBytes);
        if (requiredBytes <= 0)
            return null;

        var buffer = Marshal.AllocHGlobal(requiredBytes);
        try
        {
            if (!Native.GetTokenInformation(tokenHandle, TokenIntegrityLevelClass, buffer, requiredBytes, out _))
                return null;

            var sid = Marshal.ReadIntPtr(buffer);
            if (sid == nint.Zero)
                return null;

            var countPtr = Native.GetSidSubAuthorityCount(sid);
            if (countPtr == nint.Zero)
                return null;

            var subAuthorityCount = Marshal.ReadByte(countPtr);
            if (subAuthorityCount == 0)
                return null;

            var ridPtr = Native.GetSidSubAuthority(sid, (uint)(subAuthorityCount - 1));
            return ridPtr == nint.Zero ? null : Marshal.ReadInt32(ridPtr);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static class Native
    {
        [DllImport("kernel32.dll")]
        internal static extern nint GetCurrentProcess();

        [DllImport("kernel32.dll", SetLastError = true)]
        internal static extern nint OpenProcess(uint desiredAccess, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, uint processId);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool CloseHandle(nint handle);

        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool OpenProcessToken(nint processHandle, uint desiredAccess, out nint tokenHandle);

        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool GetTokenInformation(
            nint tokenHandle,
            int tokenInformationClass,
            nint tokenInformation,
            int tokenInformationLength,
            out int returnLength);

        [DllImport("advapi32.dll")]
        internal static extern nint GetSidSubAuthorityCount(nint sid);

        [DllImport("advapi32.dll")]
        internal static extern nint GetSidSubAuthority(nint sid, uint subAuthority);
    }
}
