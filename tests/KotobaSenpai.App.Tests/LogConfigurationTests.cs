using System.IO;
using KotobaSenpai.App.Logging;
using KotobaSenpai.Core.Logging;
using KotobaSenpai.Core.Settings;
using KotobaSenpai.Platform.Windows.Logging;

namespace KotobaSenpai.App.Tests;

/// <summary>
/// <see cref="LogConfiguration"/> unit tests: via an in-memory fake <see cref="ISettingsService"/>, verify
/// absent-field fallback to Information, parsing "Warning", invalid-value fallback to Information, and that
/// sensitive trace-level text stays out of default disk logs.
/// </summary>
public sealed class LogConfigurationTests
{
    [Fact]
    public void Absent_field_defaults_to_information()
    {
        Assert.Equal(LogLevel.Information, LogConfiguration.LoadMinimumLevel(new FakeSettings(null)));
    }

    [Fact]
    public void Parses_warning_level()
    {
        Assert.Equal(LogLevel.Warning, LogConfiguration.LoadMinimumLevel(new FakeSettings("Warning")));
    }

    [Fact]
    public void Unparseable_value_falls_back_to_information()
    {
        Assert.Equal(LogLevel.Information, LogConfiguration.LoadMinimumLevel(new FakeSettings("Verbose")));
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("6")]
    [InlineData("999")]
    public void Undefined_numeric_levels_fall_back_to_information(string raw)
    {
        Assert.Equal(LogLevel.Information, LogConfiguration.LoadMinimumLevel(new FakeSettings(raw)));
    }

    [Fact]
    public void Default_minimum_level_excludes_trace_ocr_and_window_title_text_from_disk_logs()
    {
        var directory = Path.Combine(Path.GetTempPath(), "kslog_privacy_" + Guid.NewGuid().ToString("N"));
        const string ocrText = "秘密の台詞テスト";
        const string windowTitle = "SecretGameWindowTitle";
        try
        {
            using (var logger = new FileLogger(directory, () => LogConfiguration.LoadMinimumLevel(new FakeSettings(null))))
            {
                logger.LogInformation("MeikiOcr: recognized 1 lines, 9 chars");
                logger.Log(LogLevel.Trace, null, "MeikiOcr: line '{0}' (9 chars)", ocrText);
                logger.Log(LogLevel.Trace, null, "[DEBUG-TRACKER] Attach requested: handle=1, title='{0}'", windowTitle);
            }

            var defaultLog = File.ReadAllText(Assert.Single(Directory.GetFiles(directory, "*.log")));
            Assert.Contains("recognized 1 lines", defaultLog, StringComparison.Ordinal);
            Assert.DoesNotContain(ocrText, defaultLog, StringComparison.Ordinal);
            Assert.DoesNotContain(windowTitle, defaultLog, StringComparison.Ordinal);

            using (var traceLogger = new FileLogger(directory, () => LogConfiguration.LoadMinimumLevel(new FakeSettings("Trace"))))
            {
                traceLogger.Log(LogLevel.Trace, null, "MeikiOcr: line '{0}' (9 chars)", ocrText);
                traceLogger.Log(LogLevel.Trace, null, "[DEBUG-TRACKER] Attach requested: handle=1, title='{0}'", windowTitle);
            }

            var traceLog = File.ReadAllText(Assert.Single(Directory.GetFiles(directory, "*.log")));
            Assert.Contains(ocrText, traceLog, StringComparison.Ordinal);
            Assert.Contains(windowTitle, traceLog, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    private sealed class FakeSettings : KotobaSenpai.TestSupport.SettingsStub
    {
        private readonly string? _value;
        public FakeSettings(string? value) => _value = value;
        public override string? GetValue(string key) => _value;
        public override void SetValue(string key, string? value) { }
    }
}
