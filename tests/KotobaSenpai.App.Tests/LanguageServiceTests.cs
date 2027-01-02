using System.Globalization;
using KotobaSenpai.App.Localization;
using KotobaSenpai.App.Resources;

namespace KotobaSenpai.App.Tests;

public sealed class LanguageServiceTests
{
    [Fact]
    public void Default_uses_chinese_when_os_culture_is_chinese()
    {
        var svc = new LanguageService(
            LocalizerFactory.Create(new CultureInfo("en")),
            new FakeSettings(null),
            () => new CultureInfo("zh-TW"),
            _ => { });

        svc.Initialize();

        Assert.Equal("zh-CN", svc.CurrentCulture.Name);
    }

    [Fact]
    public void Default_uses_english_when_os_culture_is_english()
    {
        var applied = new List<CultureInfo>();
        var svc = new LanguageService(
            LocalizerFactory.Create(new CultureInfo("zh-CN")),
            new FakeSettings(null),
            () => new CultureInfo("en-US"),
            applied.Add);

        svc.Initialize();

        Assert.Equal("en", svc.CurrentCulture.Name);
        Assert.Equal("en", applied[^1].Name);
    }

    [Fact]
    public void Default_uses_english_when_os_culture_is_not_chinese()
    {
        // When the OS culture is neither Chinese nor English (e.g. French), default to English (not Simplified Chinese).
        var svc = new LanguageService(
            LocalizerFactory.Create(new CultureInfo("zh-CN")),
            new FakeSettings(null),
            () => new CultureInfo("fr-FR"),
            _ => { });

        svc.Initialize();

        Assert.Equal("en", svc.CurrentCulture.Name);
    }

    [Fact]
    public void Restore_from_disk_overrides_os_default()
    {
        var svc = new LanguageService(
            LocalizerFactory.Create(new CultureInfo("zh-CN")),
            new FakeSettings("en"),
            () => new CultureInfo("zh-CN"),
            _ => { });

        svc.Initialize();

        Assert.Equal("en", svc.CurrentCulture.Name);
    }

    [Fact]
    public void Whitespace_persisted_preference_falls_through_to_os_default()
    {
        var svc = new LanguageService(
            LocalizerFactory.Create(new CultureInfo("zh-CN")),
            new FakeSettings("   "),
            () => new CultureInfo("en-US"),
            _ => { });

        svc.Initialize();

        Assert.Equal("en", svc.CurrentCulture.Name);
    }

    [Fact]
    public void Corrupt_persisted_preference_falls_through_to_os_default()
    {
        // "xx-XX" is an invalid culture name -> treated as no preference -> falls through to the OS default.
        var svc = new LanguageService(
            LocalizerFactory.Create(new CultureInfo("zh-CN")),
            new FakeSettings("xx-XX"),
            () => new CultureInfo("en-US"),
            _ => { });

        svc.Initialize();

        Assert.Equal("en", svc.CurrentCulture.Name);
    }

    [Fact]
    public void ChangeCulture_applies_and_persists_user_choice()
    {
        var settings = new FakeSettings(null);
        var svc = new LanguageService(
            LocalizerFactory.Create(new CultureInfo("zh-CN")),
            settings,
            () => new CultureInfo("zh-CN"),
            _ => { });
        svc.Initialize();

        svc.ChangeCulture(new CultureInfo("en"));

        Assert.Equal("en", svc.CurrentCulture.Name);
        Assert.Equal("en", settings.GetValue("Language"));
    }

    [Fact]
    public void Initialize_syncs_localizer_culture_so_resources_resolve_in_active_language()
    {
        var localizer = LocalizerFactory.Create(new CultureInfo("zh-CN"));
        var svc = new LanguageService(localizer, new FakeSettings(null), () => new CultureInfo("en-US"), _ => { });

        svc.Initialize();

        Assert.Equal("en", localizer.CurrentCulture.Name);
        Assert.Equal("Please select a target window first.", localizer.Get(ResourceKeys.Status_SelectTargetFirst));
    }

    [Fact]
    public void Available_cultures_lists_zhCN_default_and_en_fallback()
    {
        var svc = new LanguageService(
            LocalizerFactory.Create(new CultureInfo("zh-CN")),
            new FakeSettings(null),
            () => new CultureInfo("zh-CN"),
            _ => { });

        Assert.Equal(2, svc.AvailableCultures.Count);
        Assert.Equal("zh-CN", svc.AvailableCultures[0].Name);
        Assert.Equal("en", svc.AvailableCultures[1].Name);
    }

    private sealed class FakeSettings : KotobaSenpai.TestSupport.SettingsStub
    {
        private readonly Dictionary<string, string?> _values = [];

        public FakeSettings(string? language)
        {
            if (language is not null)
                _values["Language"] = language;
        }

        public override string? GetValue(string key) => _values.GetValueOrDefault(key);

        public override void SetValue(string key, string? value) => _values[key] = value;
    }
}
