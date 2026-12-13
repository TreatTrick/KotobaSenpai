using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace KotobaSenpai.Architecture.Tests;

public sealed class ContributionConventionTests
{
    private static readonly Regex CjkRegex = new(@"[\u3040-\u30FF\u3400-\u4DBF\u4E00-\u9FFF\uF900-\uFAFF]", RegexOptions.Compiled);
    private static readonly Regex StringLiteralRegex = new(@"""([^""\\]*(?:\\.[^""\\]*)*)""", RegexOptions.Compiled);
    private static readonly Regex TestAttributeMethodRegex = new(
        @"\[(?:Fact|Theory)\b[^\]]*\]\s*(?:\[[^\]]+\]\s*)*(?:public|internal|private|protected)\s+(?:static\s+)?(?:async\s+)?[\w<>.,\[\]?\s]+\s+([^\s(<]+)\s*\(",
        RegexOptions.Compiled | RegexOptions.Singleline);

    [Fact]
    public void All_code_identifiers_and_test_names_are_ascii_english()
    {
        var assemblies = new[]
        {
            typeof(KotobaSenpai.Core.Workflow.WordOverlayApplicationService).Assembly,
            typeof(KotobaSenpai.Platform.Windows.Settings.SettingsService).Assembly,
            typeof(KotobaSenpai.Presentation.Wpf.Overlay.PhrasePopup).Assembly,
            typeof(KotobaSenpai.App.App).Assembly,
            typeof(KotobaSenpai.Cli.Program).Assembly,
        };

        var offenders = new List<string>();
        foreach (var assembly in assemblies)
        {
            foreach (var type in assembly.GetTypes())
            {
                if (IsCompilerGenerated(type) || type.Name.Contains('<')) continue;
                if (!IsAscii(type.Name)) offenders.Add($"Type: {type.FullName}");

                const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly;
                foreach (var member in type.GetMembers(flags))
                {
                    if (IsCompilerGenerated(member) || member.Name.Contains('<')) continue;
                    if (!IsAscii(member.Name)) offenders.Add($"Member: {type.FullName}.{member.Name}");
                    if (member is MethodBase method)
                    {
                        foreach (var parameter in method.GetParameters())
                        {
                            if (parameter.Name is not null && !IsAscii(parameter.Name))
                                offenders.Add($"Parameter: {type.FullName}.{method.Name}({parameter.Name})");
                        }
                    }
                }
            }
        }

        var root = FindRepositoryRoot();
        foreach (var file in EnumerateCSharpFiles(Path.Combine(root, "tests")))
        {
            var content = File.ReadAllText(file);
            foreach (Match match in TestAttributeMethodRegex.Matches(content))
            {
                var name = match.Groups[1].Value;
                if (!IsAscii(name))
                    offenders.Add($"TestMethod: {Path.GetRelativePath(root, file)}::{name}");
            }
        }

        Assert.True(offenders.Count == 0,
            $"Code identifiers and test method names must be ASCII English (AGENTS.md): {string.Join(", ", offenders)}");
    }

    [Fact]
    public void Exception_and_log_messages_do_not_contain_cjk_characters()
    {
        var root = FindRepositoryRoot();
        var offenders = new List<string>();

        foreach (var scope in new[] { "src", "tests" })
        {
            foreach (var file in EnumerateCSharpFiles(Path.Combine(root, scope)))
            {
                var lines = File.ReadAllLines(file);
                for (var index = 0; index < lines.Length; index++)
                {
                    var line = lines[index];
                    if (!line.Contains("throw new ", StringComparison.Ordinal)
                        && !line.Contains(".Log(", StringComparison.Ordinal)
                        && !line.Contains(".LogError(", StringComparison.Ordinal)
                        && !line.Contains(".LogWarning(", StringComparison.Ordinal)
                        && !line.Contains(".LogInformation(", StringComparison.Ordinal)
                        && !line.Contains(".LogDebug(", StringComparison.Ordinal)
                        && !line.Contains(".LogCritical(", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    foreach (Match match in StringLiteralRegex.Matches(line))
                    {
                        if (CjkRegex.IsMatch(match.Groups[1].Value))
                            offenders.Add($"{Path.GetRelativePath(root, file)}:{index + 1}");
                    }
                }
            }
        }

        Assert.True(offenders.Count == 0,
            $"Exception and log messages must be written in English (AGENTS.md): {string.Join(", ", offenders)}");
    }

    [Fact]
    public void Source_and_test_files_do_not_contain_gbk_mojibake()
    {
        var root = FindRepositoryRoot();
        var offenders = new List<string>();
        const string mojibakeSequence = "\u9225?";

        foreach (var scope in new[] { "src", "tests" })
        {
            foreach (var file in EnumerateCSharpFiles(Path.Combine(root, scope)))
            {
                var lines = File.ReadAllLines(file);
                for (var index = 0; index < lines.Length; index++)
                {
                    if (lines[index].Contains(mojibakeSequence, StringComparison.Ordinal))
                        offenders.Add($"{Path.GetRelativePath(root, file)}:{index + 1}");
                }
            }
        }

        Assert.True(offenders.Count == 0,
            $"Replace UTF-8/GBK mojibake with valid UTF-8 punctuation: {string.Join(", ", offenders)}");
    }

    [Fact]
    public void Ci_workflow_has_no_path_or_branch_ignore_filters_and_covers_all_test_projects()
    {
        var root = FindRepositoryRoot();
        var ciPath = Path.Combine(root, ".github", "workflows", "ci.yml");
        var ciYaml = File.ReadAllText(ciPath);

        Assert.False(
            Regex.IsMatch(ciYaml, @"^\s*(paths|paths-ignore|branches-ignore)\s*:", RegexOptions.Multiline),
            "CI workflow must not use paths, paths-ignore, or branches-ignore filters; every PR must run the full gate.");

        var testProjects = Directory.EnumerateFiles(Path.Combine(root, "tests"), "*.csproj", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(root, path).Replace(Path.DirectorySeparatorChar, '/'))
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToArray();

        Assert.NotEmpty(testProjects);
        var missing = testProjects.Where(project => !ciYaml.Contains(project, StringComparison.Ordinal)).ToArray();
        Assert.True(missing.Length == 0,
            $"Every test project must be gated in .github/workflows/ci.yml: {string.Join(", ", missing)}");
    }

    private static bool IsCompilerGenerated(MemberInfo member) =>
        member.GetCustomAttribute<CompilerGeneratedAttribute>() is not null;

    private static bool IsAscii(string value) => value.All(ch => ch <= 0x7F);

    private static IEnumerable<string> EnumerateCSharpFiles(string root) =>
        Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(path =>
            {
                var segments = path.Split(Path.DirectorySeparatorChar);
                return !segments.Contains("bin", StringComparer.OrdinalIgnoreCase)
                    && !segments.Contains("obj", StringComparer.OrdinalIgnoreCase)
                    && !path.EndsWith(".Designer.cs", StringComparison.OrdinalIgnoreCase);
            });

    private static string FindRepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (Directory.Exists(Path.Combine(directory.FullName, ".git"))
                || File.Exists(Path.Combine(directory.FullName, ".git")))
                return directory.FullName;

        throw new InvalidOperationException("Repository root could not be located from the test output directory.");
    }
}
