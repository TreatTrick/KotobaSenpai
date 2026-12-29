using System.IO;
using System.Text.Json;
using System.Xml.Linq;

namespace KotobaSenpai.Architecture.Tests;

public sealed class ThirdPartyNoticesTests
{
    private static readonly HashSet<string> TestOnlyPackages = new(StringComparer.OrdinalIgnoreCase)
    {
        "Microsoft.NET.Test.Sdk",
        "NetArchTest.Rules",
        "xunit",
        "xunit.runner.visualstudio",
    };

    private static readonly string[] RequiredBundledLicenses =
    [
        "Apache-2.0.txt",
        "LGPL-3.0.txt",
        "LGPL-2.1.txt",
        "GPL-2.0.txt",
        "BSD-3-Clause-UniDic.txt",
    ];

    private static string FindRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "KotobaSenpai.slnx")))
            directory = directory.Parent;
        return directory?.FullName ?? throw new DirectoryNotFoundException("Unable to locate repository root.");
    }

    [Fact]
    public void Notices_cover_all_production_nuget_packages_without_stale_entries()
    {
        var root = FindRepoRoot();
        var notices = File.ReadAllText(Path.Combine(root, "THIRD-PARTY-NOTICES"));
        var packagesDoc = XDocument.Load(Path.Combine(root, "Directory.Packages.props"));
        var packages = packagesDoc.Descendants("PackageVersion")
            .Select(element => element.Attribute("Include")?.Value)
            .Where(name => !string.IsNullOrWhiteSpace(name) && !TestOnlyPackages.Contains(name))
            .ToArray();

        Assert.NotEmpty(packages);
        foreach (var package in packages)
            Assert.Contains(package!, notices, StringComparison.Ordinal);

        Assert.DoesNotContain("Microsoft.ML.OnnxRuntime.DirectML", notices, StringComparison.Ordinal);
        Assert.DoesNotContain("是否可商用", notices, StringComparison.Ordinal);
    }

    [Fact]
    public void Required_full_license_texts_are_bundled_and_referenced()
    {
        var root = FindRepoRoot();
        var notices = File.ReadAllText(Path.Combine(root, "THIRD-PARTY-NOTICES"));
        var licensesDir = Path.Combine(root, "src", "KotobaSenpai.App", "Assets", "Licenses");

        foreach (var fileName in RequiredBundledLicenses)
        {
            var fullPath = Path.Combine(licensesDir, fileName);
            Assert.True(File.Exists(fullPath), $"Missing bundled license file: {fullPath}");
            Assert.True(new FileInfo(fullPath).Length > 500, $"Bundled license file appears truncated: {fullPath}");
            Assert.Contains($"Assets/Licenses/{fileName}", notices, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Website_runtime_dependencies_are_documented_in_notices()
    {
        var root = FindRepoRoot();
        var notices = File.ReadAllText(Path.Combine(root, "THIRD-PARTY-NOTICES"));
        using var packageJson = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "website", "package.json")));
        var dependencies = packageJson.RootElement.GetProperty("dependencies");

        foreach (var dependency in dependencies.EnumerateObject())
            Assert.Contains(dependency.Name, notices, StringComparison.Ordinal);
    }
}
