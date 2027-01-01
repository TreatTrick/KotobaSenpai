using KotobaSenpai.Core.Errors;
using KotobaSenpai.App.Japanese;
using KotobaSenpai.App.Localization;
using KotobaSenpai.Core.Japanese;
using KotobaSenpai.Core.Localization;

namespace KotobaSenpai.App.Tests;

public sealed class UniDicInstallControllerTests
{
    private static UniDicInstallController Create(Func<CancellationToken, Task> install)
        => new(new DictionaryInstallerStub(install), new UserMessageResolver(new FakeLocalizer()));

    [Fact]
    public async Task Successful_install_hides_overlay()
    {
        var controller = Create(_ => Task.CompletedTask);

        await controller.InstallCommand.ExecuteAsync(null);

        Assert.True(controller.IsInstalled);
        Assert.False(controller.HasError);
        Assert.False(controller.IsBlocking);
    }

    [Fact]
    public async Task Failed_install_shows_error_and_blocks()
    {
        var controller = Create(_ => throw new InvalidOperationException("boom"));

        await controller.InstallCommand.ExecuteAsync(null);

        Assert.True(controller.HasError);
        Assert.True(controller.IsBlocking);
        Assert.Equal(ErrorCodes.UniDicInstallFailed, controller.Error);
    }

    [Fact]
    public async Task Retry_after_failure_can_succeed_and_unblock()
    {
        var failOnce = true;
        var controller = Create(_ =>
        {
            if (failOnce)
            {
                failOnce = false;
                throw new InvalidOperationException("boom");
            }
            return Task.CompletedTask;
        });

        await controller.InstallCommand.ExecuteAsync(null);
        Assert.True(controller.HasError);

        await controller.InstallCommand.ExecuteAsync(null);
        Assert.False(controller.HasError);
        Assert.False(controller.IsBlocking);
        Assert.True(controller.IsInstalled);
    }

    [Fact]
    public async Task Local_install_reports_preparation_stages()
    {
        var observedStages = new List<DictionaryInstallStage>();
        var observedChanges = new List<DictionaryInstallStage>();
        StageReportingInstallerStub? installer = null;
        UniDicInstallController? controller = null;
        installer = new StageReportingInstallerStub(
            [DictionaryInstallStage.Validating, DictionaryInstallStage.Extracting, DictionaryInstallStage.Installing, DictionaryInstallStage.Ready],
            () => observedStages.Add(controller!.Stage));
        controller = new UniDicInstallController(installer, new UserMessageResolver(new FakeLocalizer()));
        using (controller)
        {
            controller.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(UniDicInstallController.Stage))
                    observedChanges.Add(controller.Stage);
            };

            var previousContext = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(new InlineSynchronizationContext());
            try
            {
                await controller.InstallAsync();
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(previousContext);
            }

            Assert.Equal(
                [DictionaryInstallStage.Validating, DictionaryInstallStage.Extracting, DictionaryInstallStage.Installing, DictionaryInstallStage.Ready],
                observedStages);
            Assert.Equal(
                [DictionaryInstallStage.Extracting, DictionaryInstallStage.Installing, DictionaryInstallStage.Ready],
                observedChanges);
            Assert.Equal(DictionaryInstallStage.Ready, controller.Stage);
            Assert.True(controller.IsInstalled);
        }
    }

    private sealed class StageReportingInstallerStub(DictionaryInstallStage[] stagesToReport, Action onStageReported) : IUniDicDictionaryInstaller
    {
        public bool IsInstalled { get; private set; }

        public Task EnsureInstalledAsync(CancellationToken ct = default,
            IProgress<DictionaryInstallProgress>? stages = null)
        {
            foreach (var stage in stagesToReport)
            {
                stages?.Report(new(stage));
                onStageReported();
            }
            IsInstalled = true;
            return Task.CompletedTask;
        }
    }

    private sealed class InlineSynchronizationContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state) => d(state);
    }

    private sealed class FakeLocalizer : IStringLocalizer
    {
#pragma warning disable CS0067 // event required by the interface; tests do not subscribe
        public event EventHandler? CultureChanged;
#pragma warning restore CS0067
        public string Get(string key, params object[] args) => key;
    }
}
