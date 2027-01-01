using System.IO;

namespace KotobaSenpai.App.Tests;

internal static class DesktopScenarioRunner
{
    public const string ScenarioEnvironmentVariable = "KOTOBA_DESKTOP_SCENARIO";

    private static readonly HashSet<string> InteractiveScenarios = new(StringComparer.Ordinal)
    {
        "shortcut-focus-recording",
        "native-shortcuts",
        "support-activation",
    };

    public static async Task RunAsync(string scenario)
    {
        var environment = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            [ScenarioEnvironmentVariable] = scenario,
            [DesktopPresentationFixture.OutputDirectoryEnvironmentVariable] = null,
            [DesktopPresentationFixture.ThemeEnvironmentVariable] = null,
            [DesktopPresentationFixture.CultureEnvironmentVariable] = null,
        };
        var result = await HiddenDesktopProcessLauncher.RunAsync(
            Path.Combine(AppContext.BaseDirectory, "KotobaSenpai.App.Tests.exe"),
            environment,
            TimeSpan.FromSeconds(60),
            allowHiddenDesktop: !InteractiveScenarios.Contains(scenario));
        Assert.True(result.ExitCode == 0, result.StandardError);
    }
}
