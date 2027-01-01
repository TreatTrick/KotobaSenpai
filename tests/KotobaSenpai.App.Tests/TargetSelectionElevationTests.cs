using KotobaSenpai.App.ViewModels;
using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.TargetWindow;

namespace KotobaSenpai.App.Tests;

public sealed class TargetSelectionElevationTests
{
    [Fact]
    public async Task Cancelled_pick_after_hovering_elevated_window_surfaces_status_and_restart_action()
    {
        var elevatedWindow = new WindowTarget(new WindowHandle((nint)1001), "Admin Game", new ScreenRect(0, 0, 800, 600));
        var normalWindow = new WindowTarget(new WindowHandle((nint)1002), "Normal App", new ScreenRect(0, 0, 800, 600));
        var picker = new MutablePicker { BlockedTarget = elevatedWindow };
        var elevation = new RecordingElevationService { NextOutcome = ElevationRestartOutcome.CancelledByUser };
        var localizer = ViewModelDependencies.Localizer();
        using var vm = new TargetSelectionViewModel(
            picker,
            localizer,
            new KotobaSenpai.App.Localization.UserMessageResolver(localizer),
            ViewModelDependencies.Logger,
            frame => frame,
            ViewModelDependencies.Tracker(),
            ViewModelDependencies.Capture(),
            elevation);

        await vm.SelectWindowCommand.ExecuteAsync(null);

        Assert.Null(vm.SelectedWindow);
        Assert.True(vm.HasElevatedTargetHint);
        Assert.True(vm.RestartAsAdministratorCommand.CanExecute(null));
        Assert.Contains("Admin Game", vm.TargetStatus, StringComparison.Ordinal);

        vm.RestartAsAdministratorCommand.Execute(null);
        Assert.Equal(1, elevation.RestartCalls);
        Assert.True(vm.HasElevatedTargetHint);

        picker.BlockedTarget = null;
        picker.SelectedResult = normalWindow;
        await vm.SelectWindowCommand.ExecuteAsync(null);

        Assert.Equal(normalWindow, vm.SelectedWindow);
        Assert.False(vm.HasElevatedTargetHint);
        Assert.False(vm.RestartAsAdministratorCommand.CanExecute(null));
    }

    private sealed class MutablePicker : IWindowPicker
    {
        public WindowTarget? BlockedTarget { get; set; }
        public WindowTarget? SelectedResult { get; set; }
        public WindowTarget? LastBlockedElevatedTarget => SelectedResult is null ? BlockedTarget : null;
        public void Highlight(WindowTarget? target) { }
        public Task<WindowTarget?> PickAsync(CancellationToken cancellationToken = default) => Task.FromResult(SelectedResult);
    }

    private sealed class RecordingElevationService : IAppElevationService
    {
        public bool IsCurrentProcessElevated { get; set; }
        public ElevationRestartOutcome NextOutcome { get; set; } = ElevationRestartOutcome.Started;
        public int RestartCalls { get; private set; }

        public ElevationRestartOutcome RestartAsAdministrator()
        {
            RestartCalls++;
            return NextOutcome;
        }
    }
}
