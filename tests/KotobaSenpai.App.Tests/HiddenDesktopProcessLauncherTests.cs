namespace KotobaSenpai.App.Tests;

public sealed class HiddenDesktopProcessLauncherTests
{
    [Theory]
    [InlineData(null, null, null, null, true)]
    [InlineData("", "", "", "", true)]
    [InlineData("0", "0", "false", "false", true)]
    [InlineData("1", null, null, null, false)]
    [InlineData(null, "1", null, null, false)]
    [InlineData(null, null, "true", null, false)]
    [InlineData(null, null, "TRUE", null, false)]
    [InlineData(null, null, null, "true", false)]
    [InlineData(null, null, null, "True", false)]
    public void ShouldUseHiddenDesktop_respects_nesting_opt_out_and_ci_environment(
        string? hiddenDesktop,
        string? visibleDesktop,
        string? ci,
        string? githubActions,
        bool expected)
    {
        var actual = HiddenDesktopProcessLauncher.ShouldUseHiddenDesktop(
            hiddenDesktop,
            visibleDesktop,
            ci,
            githubActions);

        Assert.Equal(expected, actual);
    }
}
