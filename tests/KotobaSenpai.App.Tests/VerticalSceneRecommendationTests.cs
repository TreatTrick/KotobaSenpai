using KotobaSenpai.App.Localization;
using KotobaSenpai.App.Reading;
using KotobaSenpai.App.ViewModels;
using KotobaSenpai.Core.Assets;
using KotobaSenpai.Core.Dictionary;
using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.Localization;
using KotobaSenpai.Core.Ocr;
using KotobaSenpai.Core.Overlay;
using KotobaSenpai.Core.Settings;
using KotobaSenpai.Core.TargetWindow;
using KotobaSenpai.Core.TextAnalysis;
using KotobaSenpai.Core.Tokenization;
using KotobaSenpai.Core.WordGrouping;
using KotobaSenpai.Core.Workflow;
using Microsoft.Extensions.DependencyInjection;

namespace KotobaSenpai.App.Tests;

public sealed class VerticalSceneRecommendationTests
{
    [Fact]
    public void Coordinator_shows_recommendation_dismisses_opts_out_and_navigates_to_vertical_ocr_settings()
    {
        var settings = new DesktopPresentationFixture.MemorySettings();
        var overlay = new RecordingOverlay();
        var navigator = new RecordingNavigator();
        var localizer = new ResourceManagerStringLocalizer();
        var now = new DateTimeOffset(2027, 1, 1, 10, 0, 0, TimeSpan.Zero);
        using var coordinator = ViewModelDependencies.VerticalRecommendation(
            settings, overlay, localizer, settingsNavigator: navigator, clock: () => now);

        var target = new WindowTarget(new WindowHandle((nint)101), "Manga", new ScreenRect(0, 0, 800, 600));
        var blank = new OcrOrientationDecision(TextOrientation.Vertical, 0, 0, 0, 0);
        var strongVertical = new OcrOrientationDecision(TextOrientation.Vertical, 0, 0, 3, 9000);

        coordinator.OnOrientationEvaluated(target, blank);
        Assert.False(coordinator.IsActive);
        Assert.Equal(0, overlay.ShowRecommendationCount);

        coordinator.OnOrientationEvaluated(target, strongVertical);
        Assert.True(coordinator.IsActive);
        Assert.Equal(1, overlay.ShowRecommendationCount);
        Assert.NotNull(overlay.LastRecommendation);

        coordinator.OpenSettings();
        Assert.False(coordinator.IsActive);
        Assert.Equal(1, overlay.HideRecommendationCount);
        Assert.Equal([SettingsSection.VerticalOcr], navigator.Navigated);

        coordinator.OnOrientationEvaluated(target, strongVertical);
        Assert.True(coordinator.IsActive);
        coordinator.Dismiss();
        Assert.False(coordinator.IsActive);

        // Cooldown suppresses repeats.
        coordinator.OnOrientationEvaluated(new WindowTarget(new WindowHandle((nint)102), "Other", target.Bounds), strongVertical);
        Assert.False(coordinator.IsActive);

        now = now.AddHours(25);
        coordinator.OnOrientationEvaluated(new WindowTarget(new WindowHandle((nint)102), "Other", target.Bounds), strongVertical);
        Assert.True(coordinator.IsActive);

        coordinator.OptOut();
        Assert.False(coordinator.IsActive);
        Assert.True(new SceneRecommendationPreferences(settings).VerticalRecommendationOptOut);
    }

    [Fact]
    public void Coordinator_clears_automatically_when_orientation_changes_or_vertical_model_installs()
    {
        var settings = new DesktopPresentationFixture.MemorySettings();
        var overlay = new RecordingOverlay();
        var manager = new FakeAssetPackageManager(coreInstalled: true);
        var installed = false;
        var localizer = new ResourceManagerStringLocalizer();
        using var assets = ViewModelDependencies.Assets(localizer, manager);
        var verticalPackage = assets.OptionalPackages.Single(
            item => string.Equals(item.PackageId, AssetPackageIds.OcrVerticalNdlocr, StringComparison.Ordinal));
        var prefs = new SceneRecommendationPreferences(settings);
        var policy = new VerticalSceneRecommendationPolicy(prefs);
        var orientationPrefs = new OcrOrientationPreferences(settings);
        using var coordinator = new VerticalSceneRecommendationCoordinator(
            policy,
            orientationPrefs,
            () => installed,
            overlay,
            manager,
            verticalPackage,
            new RecordingNavigator(),
            localizer,
            ViewModelDependencies.UiThread());

        var target = new WindowTarget(new WindowHandle((nint)55), "Novel", new ScreenRect(0, 0, 800, 600));
        var strongVertical = new OcrOrientationDecision(TextOrientation.Vertical, 0, 0, 2, 8000);

        coordinator.OnOrientationEvaluated(target, strongVertical);
        Assert.True(coordinator.IsActive);

        orientationPrefs.Current = OcrOrientationMode.Horizontal;
        Assert.False(coordinator.IsActive);

        orientationPrefs.Current = OcrOrientationMode.Auto;
        coordinator.OnOrientationEvaluated(target, strongVertical);
        Assert.True(coordinator.IsActive);

        installed = true;
        manager.SetStatus(
            AssetPackageIds.OcrVerticalNdlocr,
            AssetPackageState.Installed,
            FakeAssetPackageManager.MakeInstalled(AssetPackageIds.OcrVerticalNdlocr, "1.0.0", 20_000_000),
            null);
        manager.RaisePackageChanged(AssetPackageIds.OcrVerticalNdlocr);
        Assert.False(coordinator.IsActive);
    }

    [Fact]
    public async Task Coordinator_dismiss_during_download_keeps_download_running_without_reopening_banner()
    {
        var settings = new DesktopPresentationFixture.MemorySettings();
        var overlay = new RecordingOverlay();
        var manager = new FakeAssetPackageManager(coreInstalled: true);
        var localizer = new ResourceManagerStringLocalizer();
        using var assets = ViewModelDependencies.Assets(localizer, manager);
        var verticalPackage = assets.OptionalPackages.Single(
            item => string.Equals(item.PackageId, AssetPackageIds.OcrVerticalNdlocr, StringComparison.Ordinal));
        var prefs = new SceneRecommendationPreferences(settings);
        var policy = new VerticalSceneRecommendationPolicy(prefs);
        var orientationPrefs = new OcrOrientationPreferences(settings);
        using var coordinator = new VerticalSceneRecommendationCoordinator(
            policy,
            orientationPrefs,
            () => false,
            overlay,
            manager,
            verticalPackage,
            new RecordingNavigator(),
            localizer,
            ViewModelDependencies.UiThread());

        var target = new WindowTarget(new WindowHandle((nint)77), "Manga", new ScreenRect(0, 0, 800, 600));
        var strongVertical = new OcrOrientationDecision(TextOrientation.Vertical, 0, 0, 2, 8000);

        coordinator.OnOrientationEvaluated(target, strongVertical);
        Assert.True(coordinator.IsActive);

        var installStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseInstall = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        IProgress<AssetInstallProgress>? capturedProgress = null;
        manager.SetInstallHandler(AssetPackageIds.OcrVerticalNdlocr, async (packageId, progress, ct) =>
        {
            Assert.Equal(AssetPackageIds.OcrVerticalNdlocr, packageId);
            capturedProgress = progress;
            progress?.Report(new AssetInstallProgress(packageId, AssetInstallStage.Downloading, 25, 100));
            installStarted.SetResult();
            await releaseInstall.Task.WaitAsync(ct);
        });

        coordinator.StartDownload();
        await installStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(coordinator.IsDownloading);
        Assert.True(verticalPackage.IsInstalling);

        var showsBeforeOpenSettings = overlay.ShowRecommendationCount;
        coordinator.OpenSettings();
        Assert.False(coordinator.IsActive);
        Assert.True(verticalPackage.IsInstalling);

        // Progress ticks after OpenSettings must NEVER pop the floating banner back open.
        capturedProgress?.Report(new AssetInstallProgress(AssetPackageIds.OcrVerticalNdlocr, AssetInstallStage.Downloading, 75, 100));
        Assert.Equal(showsBeforeOpenSettings, overlay.ShowRecommendationCount);
        Assert.False(coordinator.IsActive);

        releaseInstall.SetResult();
        await WaitUntilAsync(() => !verticalPackage.IsInstalling);
        Assert.False(coordinator.IsActive);
    }

    [Fact]
    public void Culture_change_updates_only_visible_banner_and_never_reopens_auto_hidden_banner()
    {
        var settings = new DesktopPresentationFixture.MemorySettings();
        var overlay = new RecordingOverlay();
        var localizer = new ResourceManagerStringLocalizer();
        localizer.ApplyCulture(new System.Globalization.CultureInfo("en"));
        using var coordinator = ViewModelDependencies.VerticalRecommendation(settings, overlay, localizer);
        var target = new WindowTarget(new WindowHandle((nint)64), "Manga", new ScreenRect(0, 0, 800, 600));
        var strongVertical = new OcrOrientationDecision(TextOrientation.Vertical, 0, 0, 2, 8000);

        coordinator.OnOrientationEvaluated(target, strongVertical);
        Assert.Equal(1, overlay.ShowRecommendationCount);

        localizer.ApplyCulture(new System.Globalization.CultureInfo("zh-CN"));
        Assert.Equal(1, overlay.ShowRecommendationCount);
        Assert.Equal(1, overlay.UpdateIfVisibleCount);
    }

    [Fact]
    public async Task RecognitionPageViewModel_mirrors_recommendation_hint_and_clears_on_hide()
    {
        var settings = new DesktopPresentationFixture.MemorySettings();
        var overlay = new RecordingOverlay();
        var navigator = new RecordingNavigator();
        var localizer = new ResourceManagerStringLocalizer();
        using var coordinator = ViewModelDependencies.VerticalRecommendation(
            settings, overlay, localizer, settingsNavigator: navigator);
        var resolver = new UserMessageResolver(localizer);
        var tracker = ViewModelDependencies.Tracker();
        var capture = ViewModelDependencies.Capture();
        var support = ViewModelDependencies.Support();
        var target = new WindowTarget(new WindowHandle((nint)88), "Manga", new ScreenRect(0, 0, 800, 600));
        var selection = new TargetSelectionViewModel(
            new NoOpPicker(target), localizer, resolver, ViewModelDependencies.Logger, frame => frame,
            tracker, capture, ViewModelDependencies.Elevation());
        var region = new NoOpRegionSelector();
        var workflow = new WordOverlayApplicationService(
            new NoOpRecognizer(),
            new WordGroupingService(new NoOpTokenizer(), new SentenceSegmenter(), new NoOpSpanResolver()),
            overlay,
            KotobaSenpai.TestSupport.PhraseAnalysisStub.Create());
        var session = new RecognitionSessionController(workflow, settings, logger: ViewModelDependencies.Logger);
        var actions = new ReadingActions(selection, session, region, settings, tracker, support);
        using var vm = new RecognitionPageViewModel(
            selection, session, actions, region, settings, localizer, resolver,
            ViewModelDependencies.Logger, capture, support, ViewModelDependencies.Shortcuts(), coordinator);

        var strongVertical = new OcrOrientationDecision(TextOrientation.Vertical, 0, 0, 2, 8000);
        vm.Selection.SelectedWindow = target;
        await vm.StartRecognitionAsync();

        Assert.False(vm.IsVerticalRecommendationVisible);
        coordinator.OnOrientationEvaluated(target, strongVertical);
        Assert.True(vm.IsVerticalRecommendationVisible);
        Assert.Equal(localizer.Get("Recommendation_Vertical_Title"), vm.VerticalRecommendationTitle);

        vm.HideCommand.Execute(null);
        Assert.False(vm.IsVerticalRecommendationVisible);
        Assert.True(overlay.HideRecommendationCount >= 1);

        coordinator.OnOrientationEvaluated(target, strongVertical);
        Assert.True(vm.IsVerticalRecommendationVisible);
        vm.OpenVerticalRecommendationSettingsCommand.Execute(null);
        Assert.False(vm.IsVerticalRecommendationVisible);
        Assert.Equal([SettingsSection.VerticalOcr], navigator.Navigated);
    }

    [Fact]
    public async Task Composition_pre_resolves_wpf_dependencies_on_sta_before_thread_pool_ocr_resolution()
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var services = new ServiceCollection();
                KotobaSenpai.App.Composition.DesktopComposition.ConfigureServices(services);
                using var provider = services.BuildServiceProvider();
                using var scope = provider.CreateScope();
                var scoped = scope.ServiceProvider;

                // Mirror DesktopComposition.CreateRecognitionRuntimeAsync STA pre-resolution.
                Assert.NotNull(scoped.GetRequiredService<ITargetWindowTracker>());
                Assert.NotNull(scoped.GetRequiredService<IWindowFrameCapture>());
                Assert.NotNull(scoped.GetRequiredService<IOverlayRenderer>());
                Assert.NotNull(scoped.GetRequiredService<IOcrOrientationObserver>());

                // Ensure the observer can be resolved from an MTA ThreadPool thread with zero STA failure.
                var observerFromPool = Task.Run(() => scoped.GetRequiredService<IOcrOrientationObserver>())
                    .GetAwaiter().GetResult();
                Assert.NotNull(observerFromPool);
                completion.SetResult();
            }
            catch (Exception ex)
            {
                completion.SetException(ex);
            }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await completion.Task.WaitAsync(TimeSpan.FromSeconds(15));
    }

    private static async Task WaitUntilAsync(Func<bool> predicate)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!predicate())
        {
            if (DateTime.UtcNow >= deadline)
                Assert.Fail("Timed out waiting for asynchronous coordinator state transition.");
            await Task.Delay(10);
        }
    }

    private sealed class RecordingOverlay : IOverlayRenderer
    {
        public int ShowRecommendationCount { get; private set; }
        public int UpdateIfVisibleCount { get; private set; }
        public int HideRecommendationCount { get; private set; }
        public OverlayRecommendation? LastRecommendation { get; private set; }
        public void Show(WordOverlaySession session, Func<bool>? canRender = null) { }
        public void Hide() { }
        public void Suspend() { }
        public void ShowRecommendation(OverlayRecommendation recommendation)
        {
            ShowRecommendationCount++;
            LastRecommendation = recommendation;
        }
        public void UpdateRecommendationIfVisible(OverlayRecommendation recommendation)
        {
            UpdateIfVisibleCount++;
            LastRecommendation = recommendation;
        }
        public void HideRecommendation() => HideRecommendationCount++;
    }

    private sealed class RecordingNavigator : IAssetSettingsNavigator
    {
        public List<SettingsSection> Navigated { get; } = [];
        public void NavigateTo(SettingsSection section) => Navigated.Add(section);
    }

    private sealed class NoOpPicker(WindowTarget? target = null) : IWindowPicker
    {
        public void Highlight(WindowTarget? target) { }
        public Task<WindowTarget?> PickAsync(CancellationToken cancellationToken = default) => Task.FromResult(target);
    }

    private sealed class NoOpRegionSelector : IRegionSelector
    {
        public event EventHandler? SelectionStateChanged { add { } remove { } }
        public bool IsSelecting => false;
        public void Show(WindowTarget target, RecognitionRegion? initial = null) { }
        public void Cancel() { }
        public void Flash(WindowTarget target, RecognitionRegion? region = null) { }
        public void StopFlashing() { }
    }

    private sealed class NoOpRecognizer : IWindowWordRecognizer
    {
        public Task<WordRecognitionResult> RecognizeAsync(Guid recognitionId, WindowTarget target, CancellationToken cancellationToken = default, ScreenRect? region = null)
            => Task.FromResult(new WordRecognitionResult(target.Bounds.Width, target.Bounds.Height, []));
    }

    private sealed class NoOpTokenizer : ITokenizer
    {
        public IReadOnlyList<Token> Tokenize(string? text) => [];
    }

    private sealed class NoOpSpanResolver : ITokenSpanResolver
    {
        public IReadOnlyList<LookupSpan> Resolve(IReadOnlyList<Token> tokens) => [];
    }
}
