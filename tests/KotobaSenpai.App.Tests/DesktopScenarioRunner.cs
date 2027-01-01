using System.Diagnostics;
using System.IO;

namespace KotobaSenpai.App.Tests;

internal static class DesktopScenarioRunner
{
    public const string ScenarioEnvironmentVariable = "KOTOBA_DESKTOP_SCENARIO";

    public static async Task RunAsync(string scenario)
    {
        var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "KotobaSenpai.App.Tests.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardError = true,
        };
        start.Environment[ScenarioEnvironmentVariable] = scenario;
        start.Environment.Remove(DesktopPresentationFixture.OutputDirectoryEnvironmentVariable);
        start.Environment.Remove(DesktopPresentationFixture.ThemeEnvironmentVariable);
        start.Environment.Remove(DesktopPresentationFixture.CultureEnvironmentVariable);
        using var process = Process.Start(start)!;
        var errors = process.StandardError.ReadToEndAsync();
        try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(60)); }
        finally { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        Assert.True(process.ExitCode == 0, await errors);
    }
}
