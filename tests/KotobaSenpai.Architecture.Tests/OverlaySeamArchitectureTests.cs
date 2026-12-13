using System.Reflection;
using System.Runtime.InteropServices;
using KotobaSenpai.Core.TargetWindow;
using KotobaSenpai.Presentation.Wpf.Overlay;
using NetArchTest.Rules;

namespace KotobaSenpai.Architecture.Tests;

public sealed class OverlaySeamArchitectureTests
{
    private static readonly Assembly Presentation = typeof(WpfOverlayRenderer).Assembly;

    [Fact]
    public void Presentation_has_no_native_imports_at_all()
    {
        AssertNoNativeImports(Presentation.GetTypes());
    }

    [Fact]
    public void Only_platform_windows_may_declare_native_imports()
    {
        var nonPlatformAssemblies = new[]
        {
            typeof(WindowTarget).Assembly,
            Presentation,
            typeof(KotobaSenpai.App.App).Assembly,
            typeof(KotobaSenpai.Cli.Program).Assembly,
        };

        AssertNoNativeImports(nonPlatformAssemblies.SelectMany(assembly => assembly.GetTypes()));
    }

    [Fact]
    public void Target_tracking_orchestration_delegates_native_imports()
    {
        var tracker = typeof(KotobaSenpai.Platform.Windows.Overlay.WinEventTargetWindowTracker);
        AssertNoNativeImports(tracker.Assembly.GetTypes().Where(type => type == tracker
            || type.FullName?.StartsWith(tracker.FullName + "+", StringComparison.Ordinal) == true));
    }

    [Theory]
    [InlineData("OverlayAnnotationLayer")]
    [InlineData("RegionSelectionVisuals")]
    public void Visual_modules_do_not_manage_native_windows_or_polling(string name)
    {
        var result = Types.InAssembly(Presentation).That().HaveName(name)
            .ShouldNot().HaveDependencyOnAny("KotobaSenpai.Platform.Windows", "System.Windows.Interop",
                "System.Windows.Threading", "System.Windows.Window")
            .GetResult();

        Assert.True(result.IsSuccessful,
            $"Visual modules must remain independent of native hosting and polling: {string.Join(", ", result.FailingTypeNames ?? [])}");
    }

    [Fact]
    public void Geometry_rules_belong_to_the_platform_independent_core()
    {
        var core = typeof(WindowTarget).Assembly;

        Assert.Same(core, typeof(RegionSelectionGeometry).Assembly);
        Assert.Same(core, typeof(RegionDragMode).Assembly);
        Assert.Same(core, typeof(WindowOcclusionGeometry).Assembly);
        Assert.Same(core, typeof(KotobaSenpai.Core.Overlay.WordHoverResolver).Assembly);
    }

    [Fact]
    public void Overlay_window_delegates_visual_diagnostics_to_an_independent_module()
    {
        var diagnostics = Presentation.GetType("KotobaSenpai.Presentation.Wpf.Overlay.OverlayDiagnostics", throwOnError: true)!;
        var overlayWindow = Presentation.GetType("KotobaSenpai.Presentation.Wpf.Overlay.OverlayWindow", throwOnError: true)!;
        Assert.False(typeof(System.Windows.Window).IsAssignableFrom(diagnostics));
        Assert.False(overlayWindow.IsAssignableFrom(diagnostics));
        Assert.Contains(
            overlayWindow.GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly),
            field => field.FieldType == diagnostics);
    }

    private static void AssertNoNativeImports(IEnumerable<Type> types)
    {
        var imports = types
            .SelectMany(type => type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            .Where(method => (method.Attributes & MethodAttributes.PinvokeImpl) != 0
                || method.GetCustomAttribute<DllImportAttribute>() is not null
                || method.GetCustomAttribute<LibraryImportAttribute>() is not null)
            .Select(method => $"{method.DeclaringType!.FullName}.{method.Name}")
            .ToArray();

        Assert.Empty(imports);
    }
}
