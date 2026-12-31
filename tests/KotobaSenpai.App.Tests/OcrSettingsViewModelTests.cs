using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using KotobaSenpai.App.Localization;
using KotobaSenpai.App.ViewModels;
using KotobaSenpai.Core.Logging;
using KotobaSenpai.Core.Ocr;
using KotobaSenpai.Core.Settings;
using KotobaSenpai.Core.Threading;

namespace KotobaSenpai.App.Tests;

public sealed class OcrSettingsViewModelTests
{
    [Fact]
    public void Orientation_selection_persists_and_surfaces_save_errors_without_corrupting_value()
    {
        var localizer = CreateLocalizer();
        var uiThread = new InlineUiThread();
        var settings = new FaultySettings();
        var preferences = new OcrOrientationPreferences(settings);
        var installer = new StubInstaller();

        using var vm = new OcrSettingsViewModel(preferences, installer, localizer, uiThread, ViewModelDependencies.Logger);
        Assert.Equal(OcrOrientationMode.Auto, vm.SelectedOrientation);
        Assert.Equal(3, vm.Orientations.Count);
        Assert.Equal(
            [OcrOrientationMode.Auto, OcrOrientationMode.Horizontal, OcrOrientationMode.Vertical],
            vm.Orientations.Select(choice => choice.Orientation).ToArray());
        Assert.Contains("Auto", vm.Orientations[0].DisplayLabel, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("CC BY 4.0", vm.AttributionNotice, StringComparison.Ordinal);
        Assert.Contains("DINOv3", vm.AttributionNotice, StringComparison.Ordinal);

        vm.SelectedOrientation = OcrOrientationMode.Vertical;
        Assert.Equal(OcrOrientationMode.Vertical, vm.SelectedOrientation);
        Assert.Equal(OcrOrientationMode.Vertical, preferences.Current);
        Assert.Empty(vm.SaveError);

        foreach (var ex in new Exception[]
        {
            new IOException("disk full"),
            new UnauthorizedAccessException("access denied"),
            new CryptographicException("dpapi error"),
        })
        {
            settings.ThrowOnSet = ex;
            vm.SelectedOrientation = OcrOrientationMode.Horizontal;
            Assert.Equal(OcrOrientationMode.Vertical, vm.SelectedOrientation);
            Assert.NotEmpty(vm.SaveError);
        }

        settings.ThrowOnSet = null;
        vm.SelectedOrientation = OcrOrientationMode.Horizontal;
        Assert.Equal(OcrOrientationMode.Horizontal, vm.SelectedOrientation);
        Assert.Empty(vm.SaveError);
    }

    [Fact]
    public async Task Install_flow_supports_queued_ui_thread_progress_verify_complete_cancel_and_failure()
    {
        var localizer = CreateLocalizer();
        var uiThread = new QueuedUiThread();
        var settings = new FaultySettings();
        var preferences = new OcrOrientationPreferences(settings);
        var installer = new StubInstaller();

        using var vm = new OcrSettingsViewModel(preferences, installer, localizer, uiThread, ViewModelDependencies.Logger);
        Assert.False(vm.IsVerticalModelAvailable);
        Assert.True(vm.ShowInstallButton);

        // 1. Happy path with progress updates posted through a queued IUiThread.
        var gate = new TaskCompletionSource();
        installer.Handler = async (progress, ct) =>
        {
            progress?.Report(new NdlocrLiteInstallProgress(NdlocrLiteInstallStage.Downloading, 35));
            await gate.Task.WaitAsync(ct);
            progress?.Report(new NdlocrLiteInstallProgress(NdlocrLiteInstallStage.Verifying, 70));
            progress?.Report(new NdlocrLiteInstallProgress(NdlocrLiteInstallStage.Installing, 95));
            progress?.Report(new NdlocrLiteInstallProgress(NdlocrLiteInstallStage.Completed, 100));
        };

        var installTask = vm.InstallVerticalModelCommand.ExecuteAsync(null);
        Assert.True(vm.IsInstalling);
        Assert.False(vm.ShowInstallButton);
        uiThread.Drain();
        Assert.False(vm.IsInstallIndeterminate);
        Assert.Equal(35d, vm.InstallProgress);

        gate.SetResult();
        await installTask;
        uiThread.Drain();
        Assert.False(vm.IsInstalling);

        // 2. Failure surfaces failed status.
        installer.Handler = (_, _) => throw new IOException("network reset");
        await vm.InstallVerticalModelCommand.ExecuteAsync(null);
        uiThread.Drain();
        Assert.False(vm.IsInstalling);
        Assert.Contains("Could not install", vm.ModelStatus, StringComparison.Ordinal);

        // 3. Cancellation surfaces cancelled status.
        installer.Handler = (_, _) => throw new OperationCanceledException();
        await vm.InstallVerticalModelCommand.ExecuteAsync(null);
        uiThread.Drain();
        Assert.False(vm.IsInstalling);
        Assert.Contains("cancelled", vm.ModelStatus, StringComparison.OrdinalIgnoreCase);

        // 4. RefreshLanguage updates localized choice labels and notices.
        localizer.ApplyCulture(new CultureInfo("zh-CN"));
        vm.RefreshLanguage();
        Assert.Contains("自动", vm.Orientations[0].DisplayLabel, StringComparison.Ordinal);
        Assert.Contains("NDLOCR-Lite", vm.Orientations[2].DisplayLabel, StringComparison.Ordinal);
        Assert.Contains("CC BY 4.0", vm.AttributionNotice, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Dispose_cancels_inflight_install_and_ignores_late_ui_callbacks()
    {
        var localizer = CreateLocalizer();
        var uiThread = new QueuedUiThread();
        var settings = new FaultySettings();
        var preferences = new OcrOrientationPreferences(settings);
        var cancelledTcs = new TaskCompletionSource();
        var installer = new StubInstaller
        {
            Handler = async (progress, ct) =>
            {
                progress?.Report(new NdlocrLiteInstallProgress(NdlocrLiteInstallStage.Downloading, 10));
                try
                {
                    await Task.Delay(Timeout.Infinite, ct);
                }
                catch (OperationCanceledException)
                {
                    cancelledTcs.TrySetResult();
                    throw;
                }
            },
        };

        var vm = new OcrSettingsViewModel(preferences, installer, localizer, uiThread, ViewModelDependencies.Logger);
        var installTask = vm.InstallVerticalModelCommand.ExecuteAsync(null);
        vm.Dispose();
        vm.Dispose(); // Idempotent.

        await cancelledTcs.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await installTask;
        uiThread.Drain(); // Late queued callbacks must safely no-op.
    }

    private static ResourceManagerStringLocalizer CreateLocalizer()
    {
        var localizer = new ResourceManagerStringLocalizer();
        localizer.ApplyCulture(new CultureInfo("en"));
        return localizer;
    }

    private sealed class InlineUiThread : IUiThread
    {
        public bool CheckAccess() => true;
        public void Post(Action action) => action();
        public T Invoke<T>(Func<T> action) => action();
    }

    private sealed class QueuedUiThread : IUiThread
    {
        private readonly Queue<Action> _queue = new();
        public bool CheckAccess() => false;
        public void Post(Action action)
        {
            lock (_queue)
                _queue.Enqueue(action);
        }
        public T Invoke<T>(Func<T> action) => action();

        public void Drain()
        {
            while (true)
            {
                Action? next;
                lock (_queue)
                {
                    if (_queue.Count == 0)
                        return;
                    next = _queue.Dequeue();
                }
                next();
            }
        }
    }

    private sealed class FaultySettings : ISettingsService
    {
        private readonly Dictionary<string, string?> _values = new(StringComparer.Ordinal);
        public Exception? ThrowOnSet { get; set; }
        public string? GetValue(string key) => _values.TryGetValue(key, out var value) ? value : null;
        public void SetValue(string key, string? value)
        {
            if (ThrowOnSet is not null)
                throw ThrowOnSet;
            if (value is null) _values.Remove(key);
            else _values[key] = value;
        }
        public IReadOnlyDictionary<string, string?> GetSnapshot(IEnumerable<string> keys)
            => keys.Distinct(StringComparer.Ordinal).ToDictionary(key => key, GetValue, StringComparer.Ordinal);
        public bool TryUpdate(IReadOnlyDictionary<string, string?> expected, IReadOnlyDictionary<string, string?> changes)
        {
            foreach (var (key, value) in expected)
                if (GetValue(key) != value) return false;
            foreach (var (key, value) in changes)
                SetValue(key, value);
            return true;
        }
    }

    private sealed class StubInstaller : INdlocrLiteModelInstaller
    {
        public event EventHandler? AvailabilityChanged;
        public bool IsInstalled { get; set; }
        public Func<IProgress<NdlocrLiteInstallProgress>?, CancellationToken, Task>? Handler { get; set; }
        public Task InstallAsync(IProgress<NdlocrLiteInstallProgress>? progress, CancellationToken cancellationToken = default)
            => Handler is not null ? Handler(progress, cancellationToken) : Task.CompletedTask;
        public void RaiseAvailabilityChanged() => AvailabilityChanged?.Invoke(this, EventArgs.Empty);
    }
}
