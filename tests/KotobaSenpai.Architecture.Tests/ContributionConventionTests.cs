using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace KotobaSenpai.Architecture.Tests;

public sealed class ContributionConventionTests
{
    private static readonly Regex CjkRegex = new(@"[\u3040-\u30FF\u3400-\u4DBF\u4E00-\u9FFF\uF900-\uFAFF]", RegexOptions.Compiled);
    private static readonly Regex SimplifiedChineseOnlyRegex = new(@"[个为么们关创动发变响图块处实层应开换样检测现确种窗简类级线组结给统编缩节获规计认记设识词译语说请调质转载输过运还这进连选逻错长问阶隐页颜]", RegexOptions.Compiled);
    private static readonly Regex StringLiteralRegex = new(@"""([^""\\]*(?:\\.[^""\\]*)*)""", RegexOptions.Compiled);
    private static readonly Regex QuotedSampleRegex = new(@"'[^']*'", RegexOptions.Compiled);
    private static readonly Regex GlobalDesktopStateRegex = new(@"\b(GetForegroundWindow|Process\.GetProcesses)\b", RegexOptions.Compiled);
    private static readonly Regex AsyncVoidRegex = new(@"\basync\s+void\b", RegexOptions.Compiled);
    private static readonly Regex BehaviorTestSmellRegex = new(@"\b(Thread\.Sleep|BindingFlags\.NonPublic)\b", RegexOptions.Compiled);
    private static readonly Regex TestAttributeMethodRegex = new(
        @"\[(?:Fact|Theory|RequiresAssetsFact|RequiresAssetsTheory)\b[^\]]*\]\s*(?:\[[^\]]+\]\s*)*(?:public|internal|private|protected)\s+(?:static\s+)?(?:async\s+)?[\w<>.,\[\]?\s]+\s+([^\s(<]+)\s*\(",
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

    [Fact]
    public void Assert_failure_messages_do_not_contain_cjk_characters()
    {
        var root = FindRepositoryRoot();
        var offenders = new List<string>();
        var callRegex = new Regex(@"\bAssert\.(?<method>True|False|Fail)\s*\(", RegexOptions.Compiled);

        foreach (var file in EnumerateCSharpFiles(Path.Combine(root, "tests")))
        {
            if (Path.GetFileName(file).Equals(nameof(ContributionConventionTests) + ".cs", StringComparison.Ordinal))
                continue;

            var content = File.ReadAllText(file);
            foreach (Match match in callRegex.Matches(content))
            {
                var method = match.Groups["method"].Value;
                var args = ExtractTopLevelArguments(content, match.Index + match.Length);
                var messageArgIndex = method == "Fail" ? 0 : 1;
                if (args.Count <= messageArgIndex) continue;

                var messageArg = args[messageArgIndex];
                foreach (Match literal in StringLiteralRegex.Matches(messageArg))
                {
                    var messageWithoutQuotedSamples = QuotedSampleRegex.Replace(literal.Groups[1].Value, string.Empty);
                    if (CjkRegex.IsMatch(messageWithoutQuotedSamples))
                    {
                        var line = content.AsSpan(0, match.Index).Count('\n') + 1;
                        offenders.Add($"{Path.GetRelativePath(root, file)}:{line}");
                        break;
                    }
                }
            }
        }

        Assert.True(offenders.Count == 0,
            $"Assertion failure messages must be written in English: {string.Join(", ", offenders)}");
    }

    [Fact]
    public void Source_and_test_comments_do_not_contain_simplified_chinese_prose()
    {
        var root = FindRepositoryRoot();
        var offenders = new List<string>();

        foreach (var scope in new[] { "src", "tests" })
        {
            foreach (var file in EnumerateCSharpFiles(Path.Combine(root, scope)))
            {
                if (Path.GetFileName(file).Equals(nameof(ContributionConventionTests) + ".cs", StringComparison.Ordinal))
                    continue;

                var lines = File.ReadAllLines(file);
                for (var index = 0; index < lines.Length; index++)
                {
                    var trimmed = lines[index].TrimStart();
                    if (!trimmed.StartsWith("//", StringComparison.Ordinal)) continue;
                    if (SimplifiedChineseOnlyRegex.IsMatch(trimmed))
                        offenders.Add($"{Path.GetRelativePath(root, file)}:{index + 1}");
                }
            }
        }

        Assert.True(offenders.Count == 0,
            $"Comments must be written in English (keep Japanese samples as-is): {string.Join(", ", offenders)}");
    }

    [Fact]
    public void Central_package_management_and_build_settings_are_enforced()
    {
        var root = FindRepositoryRoot();

        var packagesProps = XDocument.Load(Path.Combine(root, "Directory.Packages.props"));
        Assert.Contains(packagesProps.Descendants("ManagePackageVersionsCentrally"),
            el => string.Equals(el.Value.Trim(), "true", StringComparison.OrdinalIgnoreCase));

        var inlineVersionOffenders = new List<string>();
        foreach (var scope in new[] { "src", "tests", "tools" })
        {
            var scopeDir = Path.Combine(root, scope);
            if (!Directory.Exists(scopeDir)) continue;
            foreach (var csproj in Directory.EnumerateFiles(scopeDir, "*.csproj", SearchOption.AllDirectories))
            {
                var doc = XDocument.Load(csproj);
                foreach (var pkgRef in doc.Descendants("PackageReference"))
                {
                    if (pkgRef.Attribute("Version") is not null || pkgRef.Element("Version") is not null)
                        inlineVersionOffenders.Add($"{Path.GetRelativePath(root, csproj)} -> {pkgRef.Attribute("Include")?.Value}");
                }
            }
        }
        Assert.True(inlineVersionOffenders.Count == 0,
            $"PackageReference entries must not specify inline versions: {string.Join(", ", inlineVersionOffenders)}");

        var rootProps = XDocument.Load(Path.Combine(root, "Directory.Build.props"));
        Assert.Contains(rootProps.Descendants("ImplicitUsings"),
            el => string.Equals(el.Value.Trim(), "enable", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(rootProps.Descendants("Nullable"),
            el => string.Equals(el.Value.Trim(), "enable", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(rootProps.Descendants("TreatWarningsAsErrors"),
            el => string.Equals(el.Value.Trim(), "true", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(rootProps.Descendants("EnableNETAnalyzers"),
            el => string.Equals(el.Value.Trim(), "true", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(rootProps.Descendants("AnalysisLevel"),
            el => string.Equals(el.Value.Trim(), "latest-recommended", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(rootProps.Descendants("EnforceCodeStyleInBuild"),
            el => string.Equals(el.Value.Trim(), "true", StringComparison.OrdinalIgnoreCase));

        Assert.False(File.Exists(Path.Combine(root, "src", "Directory.Build.props")),
            "src/Directory.Build.props should be removed now that TreatWarningsAsErrors is enforced in root Directory.Build.props.");

        var editorConfig = File.ReadAllText(Path.Combine(root, ".editorconfig"));
        Assert.Matches(new Regex(@"^\s*dotnet_diagnostic\.IDE0130\.severity\s*=\s*error\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase), editorConfig);
    }

    [Fact]
    public void Source_files_must_not_declare_async_void()
    {
        var root = FindRepositoryRoot();
        var offenders = new List<string>();

        foreach (var file in EnumerateCSharpFiles(Path.Combine(root, "src")))
        {
            var lines = File.ReadAllLines(file);
            for (var index = 0; index < lines.Length; index++)
            {
                var line = lines[index];
                if (line.TrimStart().StartsWith("//", StringComparison.Ordinal)) continue;
                if (AsyncVoidRegex.IsMatch(line))
                    offenders.Add($"{Path.GetRelativePath(root, file)}:{index + 1}");
            }
        }

        Assert.True(offenders.Count == 0,
            $"Source files must not declare async void methods; delegate to a Task-returning helper or use AsyncRelayCommand: {string.Join(", ", offenders)}");
    }

    [Fact]
    public void Behavior_tests_must_not_use_Thread_Sleep_or_non_public_reflection()
    {
        var root = FindRepositoryRoot();
        var offenders = new List<string>();
        var architectureTestsDir = Path.Combine(root, "tests", "KotobaSenpai.Architecture.Tests") + Path.DirectorySeparatorChar;

        foreach (var file in EnumerateCSharpFiles(Path.Combine(root, "tests")))
        {
            if (file.StartsWith(architectureTestsDir, StringComparison.OrdinalIgnoreCase))
                continue;

            var lines = File.ReadAllLines(file);
            for (var index = 0; index < lines.Length; index++)
            {
                var line = lines[index];
                if (line.TrimStart().StartsWith("//", StringComparison.Ordinal)) continue;
                if (BehaviorTestSmellRegex.IsMatch(line))
                    offenders.Add($"{Path.GetRelativePath(root, file)}:{index + 1}");
            }
        }

        Assert.True(offenders.Count == 0,
            $"Behavior tests must not use Thread.Sleep or BindingFlags.NonPublic reflection; use deterministic synchronization and public/internal seams: {string.Join(", ", offenders)}");
    }

    [Fact]
    public void Production_nuget_packages_are_documented_in_third_party_notices()
    {
        var root = FindRepositoryRoot();
        var notices = File.ReadAllText(Path.Combine(root, "THIRD-PARTY-NOTICES"));
        var packages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var csproj in Directory.EnumerateFiles(Path.Combine(root, "src"), "*.csproj", SearchOption.AllDirectories))
        {
            var doc = XDocument.Load(csproj);
            foreach (var pkgRef in doc.Descendants("PackageReference"))
            {
                var name = pkgRef.Attribute("Include")?.Value;
                if (!string.IsNullOrWhiteSpace(name))
                    packages.Add(name);
            }
        }

        var missing = packages
            .Where(name => !notices.Contains(name, StringComparison.OrdinalIgnoreCase))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();

        Assert.True(missing.Length == 0,
            $"Every production NuGet package must be attributed in THIRD-PARTY-NOTICES: {string.Join(", ", missing)}");
    }

    [Fact]
    public void Non_interactive_tests_do_not_read_global_desktop_state()
    {
        var root = FindRepositoryRoot();
        var offenders = new List<string>();

        foreach (var file in EnumerateCSharpFiles(Path.Combine(root, "tests")))
        {
            if (Path.GetFileName(file).Equals(nameof(ContributionConventionTests) + ".cs", StringComparison.Ordinal))
                continue;

            var content = File.ReadAllText(file);
            if (content.Contains("InteractiveDesktop", StringComparison.Ordinal))
                continue;

            var lines = content.Split('\n');
            for (var index = 0; index < lines.Length; index++)
            {
                var line = lines[index];
                if (line.TrimStart().StartsWith("//", StringComparison.Ordinal)) continue;
                if (GlobalDesktopStateRegex.IsMatch(line))
                    offenders.Add($"{Path.GetRelativePath(root, file)}:{index + 1}");
            }
        }

        Assert.True(offenders.Count == 0,
            $"Non-InteractiveDesktop tests must not read global desktop state: {string.Join(", ", offenders)}");
    }

    [Fact]
    public void Ocr_image_fixtures_have_copy_to_output_entries_and_rendered_images()
    {
        var root = FindRepositoryRoot();
        var fixturesDir = Path.Combine(root, "tests", "KotobaSenpai.Platform.Windows.Tests", "Fixtures");
        var csprojPath = Path.Combine(root, "tests", "KotobaSenpai.Platform.Windows.Tests", "KotobaSenpai.Platform.Windows.Tests.csproj");
        var doc = XDocument.Load(csprojPath);

        var copiedFixtures = doc.Descendants("None")
            .Where(el => el.Attribute("CopyToOutputDirectory") is not null)
            .Select(el => (el.Attribute("Update")?.Value ?? el.Attribute("Include")?.Value ?? string.Empty).Replace('\\', '/'))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var offenders = new List<string>();
        foreach (var png in Directory.EnumerateFiles(fixturesDir, "*.png", SearchOption.TopDirectoryOnly))
        {
            var entry = "Fixtures/" + Path.GetFileName(png);
            if (!copiedFixtures.Contains(entry))
                offenders.Add($"{entry}: missing CopyToOutputDirectory entry in KotobaSenpai.Platform.Windows.Tests.csproj");
        }

        foreach (var json in Directory.EnumerateFiles(fixturesDir, "*.json", SearchOption.TopDirectoryOnly))
        {
            var png = Path.ChangeExtension(json, ".png");
            if (!File.Exists(png))
                offenders.Add($"Fixtures/{Path.GetFileName(json)}: missing rendered fixture PNG {Path.GetFileName(png)}");
        }

        Assert.True(offenders.Count == 0, string.Join(Environment.NewLine, offenders));
    }

    [Fact]
    public void Remaining_markdown_docs_have_no_broken_local_links()
    {
        var root = FindRepositoryRoot();
        var docs = new[] { "README.md", "README.zh-CN.md", "docs/app-updates.md", "docs/ci.md" };
        var linkRegex = new Regex(@"\[[^\]]*\]\(([^)#\s]+)(?:#[^)]*)?\)", RegexOptions.Compiled);
        var broken = new List<string>();

        foreach (var relativeDoc in docs)
        {
            var docPath = Path.Combine(root, relativeDoc.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(docPath)) continue;

            var docDir = Path.GetDirectoryName(docPath)!;
            var content = File.ReadAllText(docPath);
            foreach (Match match in linkRegex.Matches(content))
            {
                var target = match.Groups[1].Value;
                if (target.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                    || target.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                    || target.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var resolved = Path.GetFullPath(Path.Combine(docDir, target.Replace('/', Path.DirectorySeparatorChar)));
                if (!File.Exists(resolved) && !Directory.Exists(resolved))
                    broken.Add($"{relativeDoc} -> {target}");
            }
        }

        Assert.True(broken.Count == 0, $"Broken relative links in markdown docs: {string.Join(", ", broken)}");
    }

    [Fact]
    public void Repository_has_no_orphan_gitlinks_without_gitmodules()
    {
        var root = FindRepositoryRoot();
        var startInfo = new System.Diagnostics.ProcessStartInfo("git")
        {
            WorkingDirectory = root,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        startInfo.ArgumentList.Add("ls-files");
        startInfo.ArgumentList.Add("--stage");

        using var process = System.Diagnostics.Process.Start(startInfo)
            ?? throw new InvalidOperationException("Failed to start git ls-files.");
        var stdout = process.StandardOutput.ReadToEnd();
        var stderr = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, $"git ls-files --stage failed ({process.ExitCode}): {stderr}");

        var gitlinks = stdout.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Where(line => line.StartsWith("160000 ", StringComparison.Ordinal))
            .Select(line =>
            {
                var tabIndex = line.IndexOf('\t');
                return tabIndex >= 0 ? line[(tabIndex + 1)..] : line;
            })
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToArray();

        if (gitlinks.Length == 0)
            return;

        var gitmodulesPath = Path.Combine(root, ".gitmodules");
        Assert.True(File.Exists(gitmodulesPath),
            $"Repository contains gitlink entries without a .gitmodules file: {string.Join(", ", gitlinks)}");

        var mappedPaths = File.ReadLines(gitmodulesPath)
            .Select(line => line.Trim())
            .Where(line => line.StartsWith("path", StringComparison.Ordinal))
            .Select(line =>
            {
                var equalsIndex = line.IndexOf('=');
                return equalsIndex >= 0 ? line[(equalsIndex + 1)..].Trim().Replace('\\', '/') : string.Empty;
            })
            .ToHashSet(StringComparer.Ordinal);

        var unmapped = gitlinks.Where(path => !mappedPaths.Contains(path.Replace('\\', '/'))).ToArray();
        Assert.True(unmapped.Length == 0,
            $"Every gitlink entry must be declared in .gitmodules: {string.Join(", ", unmapped)}");
    }

    private static List<string> ExtractTopLevelArguments(string source, int openParenEndIndex)
    {
        var args = new List<string>();
        var depth = 0;
        var inString = false;
        var verbatim = false;
        var argStart = openParenEndIndex;

        for (var i = openParenEndIndex; i < source.Length; i++)
        {
            var ch = source[i];
            if (inString)
            {
                if (verbatim)
                {
                    if (ch == '"')
                    {
                        if (i + 1 < source.Length && source[i + 1] == '"') { i++; continue; }
                        inString = false;
                        verbatim = false;
                    }
                }
                else
                {
                    if (ch == '\\') { i++; continue; }
                    if (ch == '"') inString = false;
                }
                continue;
            }

            if (ch == '"')
            {
                inString = true;
                verbatim = i > 0 && (source[i - 1] == '@' || (i > 1 && source[i - 1] == '$' && source[i - 2] == '@') || (i > 1 && source[i - 1] == '@' && source[i - 2] == '$'));
                continue;
            }

            if (ch is '(' or '[' or '{') depth++;
            else if (ch is ')' or ']' or '}')
            {
                if (depth == 0 && ch == ')')
                {
                    var last = source[argStart..i].Trim();
                    if (last.Length > 0) args.Add(last);
                    return args;
                }
                if (depth > 0) depth--;
            }
            else if (ch == ',' && depth == 0)
            {
                args.Add(source[argStart..i].Trim());
                argStart = i + 1;
            }
        }

        return args;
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
