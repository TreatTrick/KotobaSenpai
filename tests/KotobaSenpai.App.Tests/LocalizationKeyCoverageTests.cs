using KotobaSenpai.Core.Errors;
using System.Collections;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Resources;
using System.Text.RegularExpressions;
using KotobaSenpai.App.Resources;
using KotobaSenpai.Core.Localization;

namespace KotobaSenpai.App.Tests;

/// <summary>
/// Pins down that there are no gaps in the localization keys: every key referenced in the shell and page XAML,
/// page view models (via ResourceKeys), and ErrorCodes must exist in the neutral Strings.resx, so the runtime never falls back to the key name.
/// </summary>
public sealed partial class LocalizationKeyCoverageTests
{
    private static readonly ResourceManager Strings = new(
        "KotobaSenpai.App.Resources.Strings",
        typeof(ResourceKeys).Assembly);

    private static HashSet<string>? _neutralKeys;

    /// <summary>All keys in the neutral Strings.resx. GetResourceSet returns a cached collection that must not be disposed; the key set is therefore enumerated only once.</summary>
    private static HashSet<string> NeutralKeys
    {
        get
        {
            if (_neutralKeys is not null)
                return _neutralKeys;

            var set = Strings.GetResourceSet(CultureInfo.InvariantCulture, true, false);
            Assert.NotNull(set);
            _neutralKeys = [.. set.Cast<DictionaryEntry>().Select(entry => (string)entry.Key)];
            return _neutralKeys;
        }
    }

    [Fact]
    public void Every_resource_key_constant_has_a_neutral_resource_entry()
    {
        var neutral = NeutralKeys;
        var keys = typeof(ResourceKeys)
            .GetFields(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .Where(field => field.IsLiteral && field.FieldType == typeof(string))
            .Select(field => (string)field.GetRawConstantValue()!);

        foreach (var key in keys)
            Assert.Contains(key, neutral);
    }

    [Fact]
    public void Every_error_code_has_a_localized_message_in_neutral_resources()
    {
        var neutral = NeutralKeys;
        var codes = typeof(ErrorCodes)
            .GetFields(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .Where(field => field.IsLiteral && field.FieldType == typeof(string))
            .Select(field => (string)field.GetRawConstantValue()!);

        foreach (var code in codes)
            Assert.Contains(code, neutral);
    }

    [Theory]
    [InlineData("src/KotobaSenpai.App/MainWindow.xaml")]
    [InlineData("src/KotobaSenpai.App/Views/RecognitionPage.xaml")]
    [InlineData("src/KotobaSenpai.App/Views/SettingsPage.xaml")]
    [InlineData("src/KotobaSenpai.App/Views/AboutPage.xaml")]
    [InlineData("src/KotobaSenpai.App/Views/ModelSettingsView.xaml")]
    [InlineData("src/KotobaSenpai.App/Views/OnboardingModelView.xaml")]
    [InlineData("src/KotobaSenpai.App/Views/TargetSelectionView.xaml")]
    [InlineData("src/KotobaSenpai.App/Views/MainContentView.xaml")]
    [InlineData("src/KotobaSenpai.App/Views/Support/SupportWindow.xaml")]
    [InlineData("src/KotobaSenpai.App/Views/Support/SupportCompanion.xaml")]
    [InlineData("src/KotobaSenpai.App/Views/OnboardingPage.xaml")]
    [InlineData("src/KotobaSenpai.App/Views/Onboarding/OnboardingStepLayout.xaml")]
    [InlineData("src/KotobaSenpai.App/Views/Onboarding/OnboardingPreparationView.xaml")]
    [InlineData("src/KotobaSenpai.App/Views/Onboarding/OnboardingModelStep.xaml")]
    [InlineData("src/KotobaSenpai.App/Views/Onboarding/OnboardingWindowStep.xaml")]
    [InlineData("src/KotobaSenpai.App/Views/Onboarding/OnboardingReadyStep.xaml")]
    [InlineData("src/KotobaSenpai.App/Controls/OverlayColorPicker.xaml")]
    public void Every_xaml_loc_key_has_english_and_chinese_resource_entries(string sourcePath)
    {
        var neutral = NeutralKeys;
        var translated = Strings.GetResourceSet(CultureInfo.GetCultureInfo("zh-CN"), true, false);
        Assert.NotNull(translated);
        var xaml = File.ReadAllText(FindSourceFile(sourcePath));

        foreach (var match in LocKeyRegex().Matches(xaml).Cast<Match>())
        {
            Assert.Contains(match.Groups[1].Value, neutral);
            Assert.NotNull(translated.GetString(match.Groups[1].Value));
        }
    }

    [Theory]
    [InlineData("Llm_")]
    [InlineData("WindowPicker_")]
    [InlineData("About_")]
    public void Feature_keys_have_zh_cn_translations(string prefix)
    {
        var translated = Strings.GetResourceSet(CultureInfo.GetCultureInfo("zh-CN"), true, false);
        Assert.NotNull(translated);
        var keys = typeof(ResourceKeys)
            .GetFields(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .Where(field => field.IsLiteral && field.FieldType == typeof(string)
                && (field.Name.StartsWith(prefix, StringComparison.Ordinal)
                    || field.Name.StartsWith("Label_Llm", StringComparison.Ordinal)
                    || field.Name.StartsWith("Button_Llm", StringComparison.Ordinal)))
            .Select(field => (string)field.GetRawConstantValue()!);

        foreach (var key in keys)
            Assert.NotNull(translated.GetString(key));
    }

    [Fact]
    public void Neutral_and_zh_cn_resources_have_identical_non_empty_key_sets()
    {
        var neutralSet = Strings.GetResourceSet(CultureInfo.InvariantCulture, true, false);
        var translatedSet = Strings.GetResourceSet(CultureInfo.GetCultureInfo("zh-CN"), true, false);
        Assert.NotNull(neutralSet);
        Assert.NotNull(translatedSet);

        var neutral = neutralSet!.Cast<DictionaryEntry>()
            .ToDictionary(entry => (string)entry.Key, entry => entry.Value as string, StringComparer.Ordinal);
        var translated = translatedSet!.Cast<DictionaryEntry>()
            .ToDictionary(entry => (string)entry.Key, entry => entry.Value as string, StringComparer.Ordinal);

        var missingInZh = neutral.Keys.Except(translated.Keys, StringComparer.Ordinal).OrderBy(k => k, StringComparer.Ordinal).ToArray();
        var extraInZh = translated.Keys.Except(neutral.Keys, StringComparer.Ordinal).OrderBy(k => k, StringComparer.Ordinal).ToArray();
        var emptyInNeutral = neutral.Where(kv => string.IsNullOrWhiteSpace(kv.Value)).Select(kv => kv.Key).OrderBy(k => k, StringComparer.Ordinal).ToArray();
        var emptyInZh = translated.Where(kv => string.IsNullOrWhiteSpace(kv.Value)).Select(kv => kv.Key).OrderBy(k => k, StringComparer.Ordinal).ToArray();

        Assert.True(missingInZh.Length == 0, $"Keys missing in Strings.zh-CN.resx: {string.Join(", ", missingInZh)}");
        Assert.True(extraInZh.Length == 0, $"Keys present only in Strings.zh-CN.resx: {string.Join(", ", extraInZh)}");
        Assert.True(emptyInNeutral.Length == 0, $"Blank values in Strings.resx: {string.Join(", ", emptyInNeutral)}");
        Assert.True(emptyInZh.Length == 0, $"Blank values in Strings.zh-CN.resx: {string.Join(", ", emptyInZh)}");
    }

    [Fact]
    public void All_app_xaml_loc_keys_exist_in_english_and_chinese_resources()
    {
        var neutral = NeutralKeys;
        var translated = Strings.GetResourceSet(CultureInfo.GetCultureInfo("zh-CN"), true, false);
        Assert.NotNull(translated);

        var appRoot = Path.GetDirectoryName(FindSourceFile("src/KotobaSenpai.App/App.xaml"))!;
        var offenders = new List<string>();
        foreach (var file in Directory.EnumerateFiles(appRoot, "*.xaml", SearchOption.AllDirectories)
                     .Where(path => !path.Split(Path.DirectorySeparatorChar).Contains("bin", StringComparer.OrdinalIgnoreCase)
                         && !path.Split(Path.DirectorySeparatorChar).Contains("obj", StringComparer.OrdinalIgnoreCase)))
        {
            var xaml = File.ReadAllText(file);
            var relative = Path.GetRelativePath(appRoot, file).Replace(Path.DirectorySeparatorChar, '/');
            foreach (var match in LocKeyRegex().Matches(xaml).Cast<Match>())
            {
                var key = match.Groups[1].Value;
                if (!neutral.Contains(key)) offenders.Add($"{relative}: missing neutral key '{key}'");
                if (translated!.GetString(key) is null) offenders.Add($"{relative}: missing zh-CN key '{key}'");
            }
        }

        Assert.True(offenders.Count == 0, string.Join(Environment.NewLine, offenders));
    }

    [Fact]
    public void Empty_recognition_warning_has_distinct_english_and_chinese_translations()
    {
        var english = Strings.GetString("Region_NoJapanese", CultureInfo.GetCultureInfo("en"));
        var chinese = Strings.GetString("Region_NoJapanese", CultureInfo.GetCultureInfo("zh-CN"));

        Assert.Equal("No recognizable Japanese was found in this area. Please select a different area.", english);
        Assert.False(string.IsNullOrWhiteSpace(chinese));
        Assert.NotEqual(english, chinese);
    }

    /// <summary>Searches upward from the test output directory for a source file in the repo, avoiding a hard-coded relative depth.</summary>
    internal static string FindSourceFile(string relativePathFromRepo)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, relativePathFromRepo);
            if (File.Exists(candidate))
                return candidate;
        }
        throw new FileNotFoundException($"source file not found: {relativePathFromRepo}", relativePathFromRepo);
    }

    [GeneratedRegex(@"loc:Loc\s+Key\s*=\s*([A-Za-z_][A-Za-z0-9_.]*)")]
    private static partial Regex LocKeyRegex();
}
