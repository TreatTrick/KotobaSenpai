using System.Net.Http;
using System.Reflection;
using KotobaSenpai.App.ViewModels;
using KotobaSenpai.Core.Settings;
using KotobaSenpai.Core.Workflow;
using KotobaSenpai.Platform.Windows.Updates;
using Microsoft.Extensions.DependencyInjection;
using NetArchTest.Rules;

namespace KotobaSenpai.Architecture.Tests;

public sealed class CompositionBoundaryTests
{
    [Fact]
    public void View_model_constructors_do_not_silently_accept_missing_dependencies()
    {
        var optionalDependencies = typeof(RecognitionPageViewModel).Assembly.GetTypes()
            .Where(type => type.Namespace == "KotobaSenpai.App.ViewModels" && type.Name.EndsWith("ViewModel", StringComparison.Ordinal))
            .SelectMany(type => type.GetConstructors().SelectMany(constructor => constructor.GetParameters()
                .Where(parameter => parameter.IsOptional)
                .Select(parameter => $"{type.Name}.{parameter.Name}")))
            .ToArray();

        Assert.True(optionalDependencies.Length == 0,
            $"View model dependencies must be explicitly composed: {string.Join(", ", optionalDependencies)}");
    }

    [Fact]
    public void Wpf_entry_point_delegates_container_access_to_composition()
    {
        var result = Types.InAssembly(typeof(KotobaSenpai.App.App).Assembly).That().HaveName("App")
            .ShouldNot().HaveDependencyOnAny("Microsoft.Extensions.DependencyInjection", "System.IServiceProvider")
            .GetResult();

        Assert.True(result.IsSuccessful, "WPF startup must delegate object graph assembly to the composition root.");
    }

    [Fact]
    public void Startup_and_page_state_do_not_resolve_services_or_depend_on_the_container()
    {
        var result = Types.InAssembly(typeof(KotobaSenpai.App.App).Assembly).That()
            .ResideInNamespaceMatching(@"^KotobaSenpai\.App\.(Startup|ViewModels)(\..*)?$")
            .ShouldNot().HaveDependencyOnAny("Microsoft.Extensions.DependencyInjection", "System.IServiceProvider")
            .GetResult();

        Assert.True(result.IsSuccessful,
            $"Runtime orchestration must receive typed dependencies: {string.Join(", ", result.FailingTypeNames ?? [])}");
    }

    [Theory]
    [InlineData(typeof(RecognitionPageViewModel), typeof(RecognitionSessionController))]
    [InlineData(typeof(RecognitionPageViewModel), typeof(KotobaSenpai.App.Reading.ReadingActions))]
    [InlineData(typeof(SettingsPageViewModel), typeof(CaptureBorderPreferences))]
    [InlineData(typeof(SettingsPageViewModel), typeof(SentenceTranslationPreferences))]
    [InlineData(typeof(SettingsPageViewModel), typeof(SpeechSettingsViewModel))]
    [InlineData(typeof(SettingsPageViewModel), typeof(KotobaSenpai.Core.Diagnostics.IDiagnosticBundleExporter))]
    [InlineData(typeof(AboutPageViewModel), typeof(KotobaSenpai.Core.Updates.IAppUpdateSource))]
    [InlineData(typeof(AboutPageViewModel), typeof(KotobaSenpai.Core.Updates.IAppUpdateInstaller))]
    public void Page_dependencies_are_required_constructor_parameters(Type page, Type dependency)
    {
        var parameter = Assert.Single(page.GetConstructors()).GetParameters().Single(value => value.ParameterType == dependency);

        Assert.False(parameter.IsOptional);
    }

    [Fact]
    public void About_page_delegates_network_files_and_process_operations_to_core_ports()
    {
        var result = Types.InAssembly(typeof(AboutPageViewModel).Assembly).That().HaveName(nameof(AboutPageViewModel))
            .ShouldNot().HaveDependencyOnAny("System.Net.Http", "System.IO", "System.Diagnostics.Process")
            .GetResult();
        Assert.True(result.IsSuccessful, "Update presentation must delegate technical operations to its Core ports.");
    }

    [Fact]
    public void Localization_host_has_no_mutable_static_state()
    {
        var host = typeof(KotobaSenpai.App.App).Assembly.GetType("KotobaSenpai.App.Localization.LocalizationHost", throwOnError: true)!;

        Assert.DoesNotContain(host.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static),
            field => !field.IsLiteral && !field.IsInitOnly);
        Assert.DoesNotContain(host.GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static),
            property => property.SetMethod is not null);
        Assert.True(typeof(IDisposable).IsAssignableFrom(host));
    }

    [Fact]
    public void App_update_source_requires_injected_shared_http_client()
    {
        var constructors = typeof(GitHubAppUpdateSource).GetConstructors();
        Assert.NotEmpty(constructors);
        Assert.All(constructors, ctor =>
            Assert.Contains(ctor.GetParameters(), parameter => parameter.ParameterType == typeof(HttpClient)));

        Assert.True(typeof(IDisposable).IsAssignableFrom(typeof(AppUpdateHttpClient)));

        var services = BuildPlatformAdapterServices();
        var descriptor = Assert.Single(services, d => d.ServiceType == typeof(AppUpdateHttpClient));
        Assert.Equal(ServiceLifetime.Singleton, descriptor.Lifetime);
    }

    [Fact]
    public void Ocr_orientation_detection_services_are_registered_as_scoped()
    {
        var services = BuildPlatformAdapterServices();

        foreach (var serviceType in new[]
                 {
                     typeof(KotobaSenpai.Platform.Windows.Ocr.MeikiOcr.MeikiTextDetector),
                     typeof(KotobaSenpai.Platform.Windows.Ocr.ITextBoxDetector),
                     typeof(KotobaSenpai.Platform.Windows.Ocr.IOcrOrientationDetector),
                 })
        {
            var ocrDescriptor = Assert.Single(services, d => d.ServiceType == serviceType);
            Assert.Equal(ServiceLifetime.Scoped, ocrDescriptor.Lifetime);
        }
    }

    private static ServiceCollection BuildPlatformAdapterServices()
    {
        var registrationType = typeof(KotobaSenpai.App.App).Assembly.GetType(
            "KotobaSenpai.App.Composition.PlatformAdapterRegistration", throwOnError: true)!;
        var addAdapters = registrationType.GetMethod(
            "AddWindowsPlatformAdapters", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)!;
        var services = new ServiceCollection();
        addAdapters.Invoke(null, [services]);
        return services;
    }
}
