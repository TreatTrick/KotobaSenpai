using System.ComponentModel;
using System.Diagnostics;
using KotobaSenpai.Core.TargetWindow;

namespace KotobaSenpai.Platform.Windows.Capture;

/// <summary>Reports current process elevation and relaunches the desktop app elevated via UAC.</summary>
public sealed class WindowsAppElevationService : IAppElevationService
{
    public const string WaitForLockArgument = "--wait-for-lock";
    private const int ErrorCancelled = 1223;

    private readonly Action _requestShutdown;
    private readonly Func<ProcessStartInfo, bool> _startProcess;
    private readonly Func<string?> _resolveExecutablePath;
    private readonly Func<bool> _isElevated;

    public WindowsAppElevationService(Action requestShutdown)
        : this(
            requestShutdown,
            static startInfo => Process.Start(startInfo) is not null,
            static () => Environment.ProcessPath,
            ProcessElevationProbe.IsCurrentProcessElevated)
    {
    }

    internal WindowsAppElevationService(
        Action requestShutdown,
        Func<ProcessStartInfo, bool> startProcess,
        Func<string?> resolveExecutablePath,
        Func<bool> isElevated)
    {
        _requestShutdown = requestShutdown ?? throw new ArgumentNullException(nameof(requestShutdown));
        _startProcess = startProcess ?? throw new ArgumentNullException(nameof(startProcess));
        _resolveExecutablePath = resolveExecutablePath ?? throw new ArgumentNullException(nameof(resolveExecutablePath));
        _isElevated = isElevated ?? throw new ArgumentNullException(nameof(isElevated));
    }

    public bool IsCurrentProcessElevated => _isElevated();

    public ElevationRestartOutcome RestartAsAdministrator()
    {
        var executablePath = _resolveExecutablePath();
        if (string.IsNullOrWhiteSpace(executablePath))
            throw new InvalidOperationException("Unable to determine the current application executable path.");

        var startInfo = new ProcessStartInfo
        {
            FileName = executablePath,
            Arguments = WaitForLockArgument,
            UseShellExecute = true,
            Verb = "runas",
        };

        try
        {
            if (!_startProcess(startInfo))
                throw new InvalidOperationException("Failed to launch the elevated application process.");
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled)
        {
            return ElevationRestartOutcome.CancelledByUser;
        }

        _requestShutdown();
        return ElevationRestartOutcome.Started;
    }
}
