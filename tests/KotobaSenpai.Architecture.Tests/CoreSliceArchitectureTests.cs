using System.Reflection;
using System.IO;
using System.Text.RegularExpressions;
using KotobaSenpai.Core.Session;
using KotobaSenpai.Core.Workflow;
using NetArchTest.Rules;

namespace KotobaSenpai.Architecture.Tests;

public sealed class CoreSliceArchitectureTests
{
    private static readonly Assembly CoreAssembly = typeof(KotobaSenpai.Core.Workflow.WordOverlayApplicationService).Assembly;

    public static IEnumerable<object[]> SliceLayers() =>
    [
        ["Geometry", 0],
        ["Threading", 0],
        ["Session", 0],
        ["Japanese", 0],
        ["Errors", 0],
        ["Localization", 0],
        ["Logging", 0],
        ["Settings", 0],
        ["Shortcuts", 0],
        ["Anki", 8],
        ["Assets", 1],
        ["Updates", 1],
        ["Llm", 1],
        ["TargetWindow", 1],
        ["Ocr", 2],
        ["Tokenization", 3],
        ["Dictionary", 4],
        ["TextAnalysis", 5],
        ["WordGrouping", 6],
        ["PhraseAnalysis", 6],
        ["Diagnostics", 7],
        ["Overlay", 7],
        ["Speech", 7],
        ["Workflow", 8],
    ];

    [Theory]
    [MemberData(nameof(SliceLayers))]
    public void Core_slice_must_depend_only_on_lower_layers(string slice, int layer)
    {
        var forbidden = SliceLayers()
            .Select(row => (Slice: (string)row[0], Layer: (int)row[1]))
            .Where(row => row.Slice != slice && row.Layer >= layer)
            .Select(row => $"KotobaSenpai.Core.{row.Slice}")
            .ToArray();

        if (forbidden.Length == 0)
            return;

        var result = Types.InAssembly(CoreAssembly)
            .That().ResideInNamespaceMatching($"KotobaSenpai\\.Core\\.{slice}(\\..*)?$")
            .ShouldNot().HaveDependencyOnAny(forbidden)
            .GetResult();

        Assert.True(
            result.IsSuccessful,
            $"Core slice {slice} (layer {layer}) must not depend on the same or a higher layer. "
            + $"Violating types: {string.Join(", ", result.FailingTypeNames ?? [])}");
    }

    [Fact]
    public void Core_must_not_use_technical_or_bucket_namespaces()
    {
        var forbiddenSegments = new HashSet<string>(StringComparer.Ordinal)
        {
            "Models",
            "Services",
            "Contracts",
            "Shared",
            "Common",
            "Util",
            "Utils",
            "Helpers",
            "Misc",
            "Infrastructure",
        };
        var offenders = CoreAssembly.GetTypes()
            .Where(type => type.Namespace?.Split('.').Any(forbiddenSegments.Contains) == true)
            .Select(type => type.FullName)
            .OrderBy(name => name)
            .Concat(FindNamespaceFolderOffenders())
            .ToArray();

        Assert.True(
            offenders.Length == 0,
            $"Core contains a forbidden namespace or a namespace/folder mismatch: {string.Join(", ", offenders)}");
    }

    [Fact]
    public void Recognition_and_phrase_analysis_use_the_shared_core_epoch()
    {
        var cache = CoreAssembly.GetType("KotobaSenpai.Core.PhraseAnalysis.PhraseAnalysisCache", throwOnError: true)!;
        var participants = new[]
        {
            typeof(WordOverlayApplicationService),
            typeof(RecognitionSessionController),
            cache,
        };

        foreach (var participant in participants)
        {
            var hasSessionEpoch = participant
                .GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly)
                .Any(field => field.FieldType == typeof(SessionEpoch))
                || participant.GetProperties(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly)
                    .Any(property => property.PropertyType == typeof(SessionEpoch));
            Assert.True(hasSessionEpoch, $"{participant.Name} must share the Core SessionEpoch contract.");
        }

        var competingEpochCounters = participants
            .SelectMany(participant => participant.GetFields(
                    BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly)
                .Where(field => field.FieldType == typeof(long) || field.FieldType == typeof(int))
                .Where(field => field.Name.Contains("generation", StringComparison.OrdinalIgnoreCase)
                    || field.Name.Contains("epoch", StringComparison.OrdinalIgnoreCase)
                    || field.Name.Contains("version", StringComparison.OrdinalIgnoreCase))
                .Select(field => $"{participant.Name}.{field.Name}"))
            .ToArray();

        Assert.Empty(competingEpochCounters);
    }

    [Fact]
    public void Shortcut_adapters_do_not_depend_on_reading_or_UI_application_types()
    {
        var native = Types.InAssembly(typeof(KotobaSenpai.Platform.Windows.Shortcuts.Win32GlobalShortcutRegistrar).Assembly)
            .That().ResideInNamespace("KotobaSenpai.Platform.Windows.Shortcuts")
            .ShouldNot().HaveDependencyOnAny("KotobaSenpai.App", "KotobaSenpai.Core.Workflow", "KotobaSenpai.Core.PhraseAnalysis")
            .GetResult();
        Assert.True(native.IsSuccessful);
        var core = Types.InAssembly(CoreAssembly).ShouldNot()
            .HaveDependencyOnAny("System.Windows", "KotobaSenpai.App", "KotobaSenpai.Platform.Windows").GetResult();
        Assert.True(core.IsSuccessful);
    }

    private static IEnumerable<string> FindNamespaceFolderOffenders()
    {
        var root = FindRepositoryRoot();
        var coreRoot = Path.Combine(root, "src", "KotobaSenpai.Core");
        return Directory.EnumerateFiles(coreRoot, "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Split(Path.DirectorySeparatorChar).Contains("obj", StringComparer.OrdinalIgnoreCase))
            .Select(path =>
            {
                var relative = Path.GetRelativePath(coreRoot, path);
                var directory = Path.GetDirectoryName(relative)?.Replace(Path.DirectorySeparatorChar, '.') ?? string.Empty;
                var expected = string.IsNullOrEmpty(directory)
                    ? "KotobaSenpai.Core"
                    : $"KotobaSenpai.Core.{directory}";
                var source = File.ReadAllText(path);
                var actual = Regex.Match(source, @"namespace\s+([A-Za-z0-9_.]+)\s*;").Groups[1].Value;
                return (Path: Path.GetRelativePath(root, path), Expected: expected, Actual: actual);
            })
            .Where(item => !string.Equals(item.Expected, item.Actual, StringComparison.Ordinal))
            .Select(item => $"{item.Path}: expected {item.Expected}, found {item.Actual}");
    }

    private static string FindRepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (Directory.Exists(Path.Combine(directory.FullName, ".git"))
                || File.Exists(Path.Combine(directory.FullName, ".git")))
                return directory.FullName;

        throw new InvalidOperationException("Repository root could not be located from the test output directory.");
    }
}
