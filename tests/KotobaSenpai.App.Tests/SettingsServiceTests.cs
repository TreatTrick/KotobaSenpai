using System.IO;
using KotobaSenpai.Platform.Windows.Settings;

namespace KotobaSenpai.App.Tests;

/// <summary>
/// <see cref="SettingsService"/> unit tests: as the sole owner of settings.json, covering missing/corrupt-file fault tolerance,
/// absent-key fallback, write-through round-trips, preserving unknown fields, auto-creating the directory, and not re-reading the file after lazy load.
/// </summary>
public sealed class SettingsServiceTests : IDisposable
{
    [Fact]
    public void Appearance_round_trips_and_a_failed_reset_preserves_the_committed_snapshot()
    {
        var path = NewPath();
        var settings = new SettingsService(path);
        settings.SetValue("UnrelatedSetting", "preserved");
        var viewModel = new ViewModels.OverlayAppearanceViewModel(settings,
            LocalizerFactory.Create(new System.Globalization.CultureInfo("en")));
        Assert.True(viewModel.TrySaveColor(viewModel.Colors[1], "#abcdef"));
        var heiban = Assert.Single(viewModel.Colors, color => color.Key == "OverlayPitchHeibanColor");
        Assert.True(viewModel.TrySaveColor(heiban, "#fedcba"));
        viewModel.OutlineEnabled = false;
        viewModel.OutlineColorMode = Core.Settings.OverlayOutlineColorMode.White;
        viewModel.OutlineThickness = 2.25;
        var committed = viewModel.Appearance;
        var restored = Core.Settings.OverlayAppearanceSettings.Load(new SettingsService(path));
        Assert.Equal(committed, restored);
        Assert.Equal("#FEDCBA", restored.PitchHeibanColor);

        using (var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            viewModel.ResetColorsCommand.Execute(null);
            Assert.Equal(committed, viewModel.Appearance);
            Assert.Equal("#ABCDEF", settings.GetValue("OverlayPitchHighColor"));
            Assert.Equal("#FEDCBA", settings.GetValue("OverlayPitchHeibanColor"));
            Assert.NotEmpty(viewModel.ResetStatus);
        }
        Assert.Equal(committed, Core.Settings.OverlayAppearanceSettings.Load(new SettingsService(path)));
        viewModel.ResetColorsCommand.Execute(null);
        Assert.Equal(new Core.Settings.OverlayAppearance(OutlineEnabled: false,
                OutlineColorMode: Core.Settings.OverlayOutlineColorMode.White, OutlineThickness: 2.25),
            Core.Settings.OverlayAppearanceSettings.Load(new SettingsService(path)));
        Assert.Equal("preserved", settings.GetValue("UnrelatedSetting"));
        Assert.Equal(Core.Settings.OverlayAppearanceSettings.Default.PitchHeibanColor, settings.GetValue("OverlayPitchHeibanColor"));
    }

    private readonly List<string> _tempPaths = new();

    private string NewPath()
    {
        var path = Path.Combine(Path.GetTempPath(), "ksset_" + Guid.NewGuid().ToString("N") + ".json");
        _tempPaths.Add(path);
        return path;
    }

    [Fact]
    public void Missing_file_returns_null_and_does_not_throw()
    {
        var svc = new SettingsService(NewPath());

        var ex = Record.Exception(() => Assert.Null(svc.GetValue("Language")));

        Assert.Null(ex);
    }

    [Fact]
    public void Corrupt_json_returns_null_and_does_not_throw()
    {
        var path = NewPath();
        File.WriteAllText(path, "{not valid json");
        var svc = new SettingsService(path);

        var ex = Record.Exception(() => Assert.Null(svc.GetValue("Language")));

        Assert.Null(ex);
    }

    [Fact]
    public void Corrupt_json_then_setvalue_writes_valid_file()
    {
        var path = NewPath();
        File.WriteAllText(path, "{not valid json");
        var svc = new SettingsService(path);

        svc.SetValue("Language", "en");

        Assert.Equal("en", svc.GetValue("Language"));
        var content = File.ReadAllText(path);
        Assert.Contains("\"Language\"", content);
        Assert.Contains("en", content);
    }

    [Fact]
    public void Absent_key_returns_null()
    {
        var path = NewPath();
        File.WriteAllText(path, @"{""Theme"":""Dark""}");
        var svc = new SettingsService(path);

        Assert.Null(svc.GetValue("Language"));
    }

    [Fact]
    public void Non_string_value_returns_null()
    {
        var path = NewPath();
        File.WriteAllText(path, @"{""Language"":123}");
        var svc = new SettingsService(path);

        Assert.Null(svc.GetValue("Language"));
    }

    [Fact]
    public void Setvalue_then_getvalue_round_trips()
    {
        var svc = new SettingsService(NewPath());

        svc.SetValue("Language", "zh-CN");

        Assert.Equal("zh-CN", svc.GetValue("Language"));
    }

    [Fact]
    public void Writing_one_key_preserves_others()
    {
        var path = NewPath();
        File.WriteAllText(path, @"{""Language"":""zh-CN"",""Theme"":""Dark"",""MinimumLogLevel"":""Warning""}");
        var svc = new SettingsService(path);

        svc.SetValue("Language", "en");

        Assert.Equal("en", svc.GetValue("Language"));
        Assert.Equal("Dark", svc.GetValue("Theme"));
        Assert.Equal("Warning", svc.GetValue("MinimumLogLevel"));
    }

    [Fact]
    public void Directory_is_auto_created()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ksset_dir_" + Guid.NewGuid().ToString("N"));
        _tempPaths.Add(dir);
        var path = Path.Combine(dir, "nested", "settings.json");

        var svc = new SettingsService(path);
        svc.SetValue("Language", "en");

        Assert.True(File.Exists(path));
        // A new instance re-reads from disk, verifying the write-through persisted.
        Assert.Equal("en", new SettingsService(path).GetValue("Language"));
    }

    [Fact]
    public async Task Concurrent_batch_readers_never_observe_mixed_values()
    {
        var svc = new SettingsService(NewPath());
        svc.TryUpdate(new Dictionary<string, string?>(), new Dictionary<string, string?> { ["Endpoint"] = "0", ["Key"] = "0" });
        var writer = Task.Run(() =>
        {
            for (var index = 1; index < 50; index++)
                svc.TryUpdate(new Dictionary<string, string?>(), new Dictionary<string, string?>
                    { ["Endpoint"] = index.ToString(System.Globalization.CultureInfo.InvariantCulture), ["Key"] = index.ToString(System.Globalization.CultureInfo.InvariantCulture) });
        });
        do
        {
            var snapshot = svc.GetSnapshot(["Endpoint", "Key"]);
            Assert.Equal(snapshot["Endpoint"], snapshot["Key"]);
        } while (!writer.IsCompleted);
        await writer;
    }

    [Fact]
    public void Conditional_batch_preserves_unknown_fields_and_rejects_stale_related_values()
    {
        var path = NewPath();
        File.WriteAllText(path, """{"Theme":"Dark","custom":{"enabled":true}}""");
        var svc = new SettingsService(path);
        var before = svc.GetSnapshot(["Endpoint", "Key"]);
        svc.SetValue("Theme", "Light");

        Assert.True(svc.TryUpdate(before, new Dictionary<string, string?> { ["Endpoint"] = "new", ["Key"] = "secret" }));
        Assert.False(svc.TryUpdate(before, new Dictionary<string, string?> { ["Key"] = "stale" }));

        var reloaded = new SettingsService(path);
        Assert.Equal("new", reloaded.GetValue("Endpoint"));
        Assert.Equal("secret", reloaded.GetValue("Key"));
        Assert.Equal("Light", reloaded.GetValue("Theme"));
        Assert.Contains("custom", File.ReadAllText(path));
    }

    [Fact]
    public void Read_only_settings_cannot_save()
    {
        var path = NewPath();
        var svc = new SettingsService(path, readOnly: true);
        Assert.Throws<InvalidOperationException>(() => svc.SetValue("Key", "secret"));
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void Failed_save_preserves_the_last_committed_memory_state()
    {
        var path = NewPath();
        var svc = new SettingsService(path);
        svc.SetValue("Theme", "Dark");
        using var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);

        Assert.Throws<IOException>(() => svc.SetValue("Theme", "Light"));

        Assert.Equal("Dark", svc.GetValue("Theme"));
    }

    [Fact]
    public void Repeated_getvalue_does_not_re_read_file()
    {
        var path = NewPath();
        File.WriteAllText(path, @"{""Language"":""en""}");
        var svc = new SettingsService(path);

        Assert.Equal("en", svc.GetValue("Language"));

        // An external process rewrites the file; the service should return the old value from its in-memory view, proving it does not re-read after lazy load.
        File.WriteAllText(path, @"{""Language"":""zh-CN""}");

        Assert.Equal("en", svc.GetValue("Language"));
    }

    private const string DpapiPrefix = "dpapi:v1:";

    [Fact]
    public void Api_key_is_encrypted_on_disk_with_dpapi_and_round_trips_across_instances()
    {
        var path = NewPath();
        const string secret = "sk-test-secret-value-12345";
        var svc = new SettingsService(path);

        svc.SetValue(Core.Llm.LlmSettingsKeys.ApiKey, secret);

        var rawJson = File.ReadAllText(path);
        Assert.DoesNotContain(secret, rawJson, StringComparison.Ordinal);
        Assert.Contains(DpapiPrefix, rawJson, StringComparison.Ordinal);
        Assert.Equal(secret, svc.GetValue(Core.Llm.LlmSettingsKeys.ApiKey));
        Assert.Equal(secret, new SettingsService(path).GetValue(Core.Llm.LlmSettingsKeys.ApiKey));
        Assert.Equal(secret, new SettingsService(path, readOnly: true).GetValue(Core.Llm.LlmSettingsKeys.ApiKey));
    }

    [Fact]
    public void Legacy_plaintext_api_key_is_automatically_migrated_on_startup()
    {
        var path = NewPath();
        const string secret = "sk-legacy-plaintext-key";
        File.WriteAllText(path, $@"{{""{Core.Llm.LlmSettingsKeys.ApiKey}"":""{secret}"",""Theme"":""Dark""}}");

        var svc = new SettingsService(path);

        Assert.Equal(secret, svc.GetValue(Core.Llm.LlmSettingsKeys.ApiKey));
        Assert.Equal("Dark", svc.GetValue("Theme"));
        var rawJson = File.ReadAllText(path);
        Assert.DoesNotContain(secret, rawJson, StringComparison.Ordinal);
        Assert.Contains(DpapiPrefix, rawJson, StringComparison.Ordinal);
    }

    [Fact]
    public void Legacy_plaintext_api_key_is_readable_in_read_only_mode_without_modifying_file()
    {
        var path = NewPath();
        const string secret = "sk-readonly-legacy-key";
        var originalJson = $@"{{""{Core.Llm.LlmSettingsKeys.ApiKey}"":""{secret}""}}";
        File.WriteAllText(path, originalJson);

        var svc = new SettingsService(path, readOnly: true);

        Assert.Equal(secret, svc.GetValue(Core.Llm.LlmSettingsKeys.ApiKey));
        Assert.Equal(originalJson, File.ReadAllText(path));
    }

    [Fact]
    public void Legacy_plaintext_api_key_survives_locked_startup_and_migrates_on_next_unrelated_write()
    {
        var path = NewPath();
        const string secret = "sk-locked-legacy-key";
        File.WriteAllText(path, $@"{{""{Core.Llm.LlmSettingsKeys.ApiKey}"":""{secret}""}}");

        SettingsService svc;
        using (var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            svc = new SettingsService(path);
            Assert.Equal(secret, svc.GetValue(Core.Llm.LlmSettingsKeys.ApiKey));
            Assert.Contains(secret, File.ReadAllText(path), StringComparison.Ordinal);
        }

        svc.SetValue("Theme", "Dark");

        Assert.Equal(secret, svc.GetValue(Core.Llm.LlmSettingsKeys.ApiKey));
        var rawJson = File.ReadAllText(path);
        Assert.DoesNotContain(secret, rawJson, StringComparison.Ordinal);
        Assert.Contains(DpapiPrefix, rawJson, StringComparison.Ordinal);
    }

    [Fact]
    public void Corrupt_protected_api_key_returns_null_without_throwing_and_can_be_overwritten()
    {
        var path = NewPath();
        const string corrupt = DpapiPrefix + "not-valid-ciphertext!!!";
        File.WriteAllText(path, $@"{{""{Core.Llm.LlmSettingsKeys.ApiKey}"":""{corrupt}""}}");

        var svc = new SettingsService(path);

        Assert.Null(svc.GetValue(Core.Llm.LlmSettingsKeys.ApiKey));
        svc.SetValue("Theme", "Dark");
        Assert.Null(svc.GetValue(Core.Llm.LlmSettingsKeys.ApiKey));
        Assert.Contains(corrupt, File.ReadAllText(path), StringComparison.Ordinal);

        const string replacement = "sk-fresh-replacement";
        svc.SetValue(Core.Llm.LlmSettingsKeys.ApiKey, replacement);
        Assert.Equal(replacement, svc.GetValue(Core.Llm.LlmSettingsKeys.ApiKey));
        Assert.DoesNotContain(replacement, File.ReadAllText(path), StringComparison.Ordinal);
        Assert.Contains(DpapiPrefix, File.ReadAllText(path), StringComparison.Ordinal);
    }

    [Fact]
    public void Conditional_batch_update_matches_decrypted_api_key_snapshot()
    {
        var path = NewPath();
        var svc = new SettingsService(path);
        svc.SetValue(Core.Llm.LlmSettingsKeys.ApiKey, "sk-initial");

        var before = svc.GetSnapshot([Core.Llm.LlmSettingsKeys.ApiKey, Core.Llm.LlmSettingsKeys.Model]);
        Assert.Equal("sk-initial", before[Core.Llm.LlmSettingsKeys.ApiKey]);

        Assert.True(svc.TryUpdate(before, new Dictionary<string, string?>
        {
            [Core.Llm.LlmSettingsKeys.ApiKey] = "sk-updated",
            [Core.Llm.LlmSettingsKeys.Model] = "model-b",
        }));
        Assert.False(svc.TryUpdate(before, new Dictionary<string, string?>
        {
            [Core.Llm.LlmSettingsKeys.ApiKey] = "sk-stale",
        }));

        var reloaded = new SettingsService(path);
        Assert.Equal("sk-updated", reloaded.GetValue(Core.Llm.LlmSettingsKeys.ApiKey));
        Assert.Equal("model-b", reloaded.GetValue(Core.Llm.LlmSettingsKeys.Model));
    }

    [Fact]
    public void Empty_or_removed_api_key_round_trips_cleanly()
    {
        var path = NewPath();
        var svc = new SettingsService(path);
        svc.SetValue(Core.Llm.LlmSettingsKeys.ApiKey, "sk-temp");

        svc.SetValue(Core.Llm.LlmSettingsKeys.ApiKey, string.Empty);
        Assert.Equal(string.Empty, svc.GetValue(Core.Llm.LlmSettingsKeys.ApiKey));
        Assert.DoesNotContain(DpapiPrefix, File.ReadAllText(path), StringComparison.Ordinal);

        svc.SetValue(Core.Llm.LlmSettingsKeys.ApiKey, null);
        Assert.Null(new SettingsService(path).GetValue(Core.Llm.LlmSettingsKeys.ApiKey));
    }

    [Fact]
    public void Anki_api_key_is_encrypted_on_disk_with_dpapi_and_round_trips_across_instances()
    {
        var path = NewPath();
        const string secret = "anki-secret-key-98765";
        var svc = new SettingsService(path);

        svc.SetValue(Core.Anki.AnkiConnectSettingsKeys.ApiKey, secret);

        var rawJson = File.ReadAllText(path);
        Assert.DoesNotContain(secret, rawJson, StringComparison.Ordinal);
        Assert.Contains(DpapiPrefix, rawJson, StringComparison.Ordinal);
        Assert.Equal(secret, svc.GetValue(Core.Anki.AnkiConnectSettingsKeys.ApiKey));
        Assert.Equal(secret, new SettingsService(path).GetValue(Core.Anki.AnkiConnectSettingsKeys.ApiKey));
    }

    [Fact]
    public void Legacy_plaintext_anki_api_key_is_automatically_migrated_on_startup()
    {
        var path = NewPath();
        const string secret = "anki-legacy-plaintext-key";
        File.WriteAllText(path, $@"{{""{Core.Anki.AnkiConnectSettingsKeys.ApiKey}"":""{secret}"",""Theme"":""Dark""}}");

        var svc = new SettingsService(path);

        Assert.Equal(secret, svc.GetValue(Core.Anki.AnkiConnectSettingsKeys.ApiKey));
        Assert.Equal("Dark", svc.GetValue("Theme"));
        var rawJson = File.ReadAllText(path);
        Assert.DoesNotContain(secret, rawJson, StringComparison.Ordinal);
        Assert.Contains(DpapiPrefix, rawJson, StringComparison.Ordinal);
        Assert.Equal(secret, new SettingsService(path).GetValue(Core.Anki.AnkiConnectSettingsKeys.ApiKey));
    }

    public void Dispose()
    {
        foreach (var path in _tempPaths)
        {
            if (File.Exists(path))
                File.Delete(path);
            else if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
    }
}
