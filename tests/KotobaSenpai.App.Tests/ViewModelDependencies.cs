using KotobaSenpai.App.Localization;
using KotobaSenpai.App.Guidance;
using KotobaSenpai.App.Onboarding;
using KotobaSenpai.App.Reading;
using KotobaSenpai.App.Shortcuts;
using KotobaSenpai.App.Support;
using KotobaSenpai.App.ViewModels;
using KotobaSenpai.Core.Anki;
using KotobaSenpai.Core.Assets;
using KotobaSenpai.Core.Diagnostics;
using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.Llm;
using KotobaSenpai.Core.Localization;
using KotobaSenpai.Core.Logging;
using KotobaSenpai.Core.Ocr;
using KotobaSenpai.Core.Overlay;
using KotobaSenpai.Core.Settings;
using KotobaSenpai.Core.Shortcuts;
using KotobaSenpai.Core.Speech;
using KotobaSenpai.Core.TargetWindow;
using KotobaSenpai.Core.Threading;
using KotobaSenpai.Core.Updates;

namespace KotobaSenpai.App.Tests;

/// <summary>Explicit test composition for page dependencies that are required in production.</summary>
internal static class ViewModelDependencies
{
    public static ILogger Logger { get; } = new SilentLogger();
    public static IStringLocalizer Localizer() => new ResourceManagerStringLocalizer();
    public static ISettingsService Settings() => new MemorySettings();
    public static SupportService Support() => new(Settings(), Localizer(), Logger);
    public static ContextualGuidance Guidance() => new(Settings(), Logger);
    public static AboutPageViewModel About()
    {
        var localizer = Localizer();
        return new(new UpdateSource(), new UpdateInstaller(), localizer, new UserMessageResolver(localizer), Logger, new Version(1, 0, 1));
    }
    public static ShortcutSettingsViewModel Shortcuts()
        => new(new ReadingShortcutCoordinator(Settings(), new Registrar()), Localizer());
    public static SpeechSettingsViewModel Speech(ISettingsService? settings = null, IStringLocalizer? localizer = null)
    {
        var effectiveSettings = settings ?? Settings();
        var effectiveLocalizer = localizer ?? Localizer();
        var prefs = new SpeechPreferences(effectiveSettings);
        var coordinator = new SpeechPlaybackCoordinator(new UnavailableSpeechSynthesizer(), new NullAudioPlayer(), prefs, Logger);
        return new(prefs, coordinator, new NullVoicePackInstaller(), effectiveLocalizer, UiThread(), Logger);
    }
    public static OcrSettingsViewModel Ocr(ISettingsService? settings = null, IStringLocalizer? localizer = null)
    {
        var effectiveSettings = settings ?? Settings();
        var effectiveLocalizer = localizer ?? Localizer();
        var prefs = new OcrOrientationPreferences(effectiveSettings);
        return new(prefs, new NullNdlocrLiteModelInstaller(), effectiveLocalizer, UiThread(), Logger);
    }
    public static AnkiConnectSettingsViewModel Anki(ISettingsService? settings = null, IStringLocalizer? localizer = null)
    {
        var effectiveSettings = settings ?? Settings();
        var effectiveLocalizer = localizer ?? Localizer();
        var prefs = new AnkiConnectPreferences(effectiveSettings);
        return new(prefs, new NullAnkiConnectClient(), new UnavailableSpeechSynthesizer(), effectiveLocalizer, UiThread(), Logger, static _ => { });
    }
    public static LlmConfigurationService Configuration(ISettingsService settings, ILlmModelCatalog catalog)
        => new(settings, new Detector(), catalog);
    public static LlmSettingsViewModel Llm(ISettingsService settings, ILlmModelCatalog catalog, IStringLocalizer localizer)
        => new(settings, catalog, localizer, Configuration(settings, catalog), new LlmAnalysisPreferences(settings));
    public static AssetManagementViewModel Assets(IStringLocalizer? localizer = null, FakeAssetPackageManager? manager = null)
    {
        var effectiveLocalizer = localizer ?? Localizer();
        return new(manager ?? new FakeAssetPackageManager(), effectiveLocalizer, new UserMessageResolver(effectiveLocalizer), UiThread(), Logger);
    }
    public static OnboardingViewModel Onboarding(ISettingsService settings, IStringLocalizer localizer,
        Func<OnboardingReadiness> readiness, Func<CancellationToken, Task> prepare, Func<Task> start,
        AssetManagementViewModel? assets = null, Action? skipModel = null, LlmSettingsViewModel? llm = null)
        => new(settings, localizer, readiness, prepare, start, static () => { }, assets ?? Assets(localizer),
            skipModel ?? (() => new LlmAnalysisPreferences(settings).Enabled = false),
            llm ?? Llm(settings, new DesktopPresentationFixture.EmptyCatalog(), localizer));
    public static VerticalSceneRecommendationCoordinator VerticalRecommendation(
        ISettingsService? settings = null,
        IOverlayRenderer? overlay = null,
        IStringLocalizer? localizer = null,
        FakeAssetPackageManager? packageManager = null,
        IAssetSettingsNavigator? settingsNavigator = null,
        Func<bool>? isVerticalInstalled = null,
        Func<DateTimeOffset>? clock = null)
    {
        var effectiveSettings = settings ?? Settings();
        var effectiveLocalizer = localizer ?? Localizer();
        var effectiveManager = packageManager ?? new FakeAssetPackageManager();
        var assets = Assets(effectiveLocalizer, effectiveManager);
        var verticalPackage = assets.OptionalPackages.Single(
            item => string.Equals(item.PackageId, AssetPackageIds.OcrVerticalNdlocr, StringComparison.Ordinal));
        var prefs = new SceneRecommendationPreferences(effectiveSettings);
        var policy = new VerticalSceneRecommendationPolicy(prefs, clock);
        var orientationPrefs = new OcrOrientationPreferences(effectiveSettings);
        return new VerticalSceneRecommendationCoordinator(
            policy,
            orientationPrefs,
            isVerticalInstalled ?? (() => false),
            overlay ?? new NoOpOverlayRenderer(),
            effectiveManager,
            verticalPackage,
            settingsNavigator ?? new NoOpSettingsNavigator(),
            effectiveLocalizer,
            UiThread());
    }
    public static ITargetWindowTracker Tracker() => new TrackerStub();
    public static IWindowFrameCapture Capture() => new CaptureStub();
    public static IAppElevationService Elevation() => new ElevationStub();
    public static IDiagnosticBundleExporter DiagnosticBundleExporter() => new DiagnosticBundleExporterStub();
    public static IUiThread UiThread() => new InlineUiThread();

    private sealed class InlineUiThread : IUiThread
    {
        public bool CheckAccess() => true;
        public void Post(Action action) => action();
        public T Invoke<T>(Func<T> action) => action();
    }

    private sealed class NoOpOverlayRenderer : IOverlayRenderer
    {
        public void Show(WordOverlaySession session, Func<bool>? canRender = null) { }
        public void Hide() { }
        public void Suspend() { }
    }

    private sealed class NoOpSettingsNavigator : IAssetSettingsNavigator
    {
        public void NavigateTo(SettingsSection section) { }
    }

    private sealed class UpdateSource : IAppUpdateSource
    {
        public Task<AppRelease?> CheckAsync(Version currentVersion, CancellationToken cancellationToken) => Task.FromResult<AppRelease?>(null);
        public Task<DownloadedAppUpdate> DownloadAsync(AppRelease release, IProgress<AppUpdateProgress> progress, CancellationToken cancellationToken)
            => throw new InvalidOperationException("No update is available in this fixture.");
    }
    private sealed class UpdateInstaller : IAppUpdateInstaller
    {
        public bool IsAvailable => false;
        public Task LaunchAsync(DownloadedAppUpdate update, CancellationToken cancellationToken)
            => throw new InvalidOperationException("Installation must not run in this fixture.");
    }

    private sealed class MemorySettings : KotobaSenpai.TestSupport.SettingsStub
    {
        public override string? GetValue(string key) => null;
        public override void SetValue(string key, string? value) { }
    }
    private sealed class SilentLogger : ILogger
    {
        public void Log(LogLevel level, Exception? exception, string message, params object[] args) { }
    }
    private sealed class Detector : ILlmConnectionDetector
    {
        public Task<LlmDetectionResult> DetectAsync(LlmConfiguration candidate, CancellationToken cancellationToken = default)
            => Task.FromResult(new LlmDetectionResult(candidate));
        public Task<LlmDetectionResult> CheckAsync(LlmConfiguration configuration, CancellationToken cancellationToken = default)
            => Task.FromResult(new LlmDetectionResult(configuration));
    }
    private sealed class Registrar : IGlobalShortcutRegistrar
    {
        public event EventHandler<int>? Triggered { add { } remove { } }
        public bool TryRegister(int registrationId, ShortcutGesture gesture, out int error) { error = 0; return true; }
        public void Unregister(int registrationId) { }
        public void Dispose() { }
    }
    private sealed class TrackerStub : ITargetWindowTracker
    {
        public event EventHandler<TargetWindowSnapshot>? Changed { add { } remove { } }
        public TargetWindowSnapshot? Current { get; private set; }
        public TargetWindowSnapshot Attach(WindowTarget target)
            => Current = new(target.Handle, target.Title, target.Bounds, 1, true, false, true);
        public TargetWindowSnapshot Refresh() => Current ?? throw new InvalidOperationException("No target is selected.");
        public void Detach() => Current = null;
        public void Dispose() { }
    }
    private sealed class CaptureStub : IWindowFrameCapture
    {
        public Task<CapturedFrame> CaptureAsync(WindowTarget target, CancellationToken cancellationToken = default, ScreenRect? region = null)
            => Task.FromResult(new CapturedFrame(target.Bounds.Width, target.Bounds.Height,
                new byte[checked(target.Bounds.Width * target.Bounds.Height * 4)]));
        public void Stop() { }
    }
    private sealed class ElevationStub : IAppElevationService
    {
        public bool IsCurrentProcessElevated => false;
        public ElevationRestartOutcome RestartAsAdministrator() => ElevationRestartOutcome.Started;
    }
    private sealed class DiagnosticBundleExporterStub : IDiagnosticBundleExporter
    {
        public IReadOnlyList<DiagnosticBundleFile> Collect() => [];
        public void Create(IReadOnlyList<DiagnosticBundleFile> files, string destinationPath) { }
    }
    private sealed class UnavailableSpeechSynthesizer : ISpeechSynthesizer
    {
        public bool IsAvailable => false;
        public event EventHandler? AvailabilityChanged { add { } remove { } }
        public Task<byte[]> SynthesizeWavAsync(SpeechUtterance utterance, int styleId, CancellationToken cancellationToken = default)
            => Task.FromResult<byte[]>([]);
    }
    private sealed class NullAudioPlayer : IAudioPlayer
    {
        public Task PlayWavAsync(byte[] wavBytes, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void Stop() { }
    }
    private sealed class NullVoicePackInstaller : IVoicePackInstaller
    {
        public bool IsInstalled => false;
        public Task InstallAsync(IProgress<VoicePackInstallProgress>? progress, CancellationToken cancellationToken = default)
            => Task.CompletedTask;
    }
    private sealed class NullNdlocrLiteModelInstaller : INdlocrLiteModelInstaller
    {
        public event EventHandler? AvailabilityChanged { add { } remove { } }
        public bool IsInstalled => false;
        public Task InstallAsync(IProgress<NdlocrLiteInstallProgress>? progress, CancellationToken cancellationToken = default)
            => Task.CompletedTask;
    }
    private sealed class NullAnkiConnectClient : IAnkiConnectClient
    {
        public Task<AnkiConnectResult<int>> GetVersionAsync(AnkiConnectEndpoint endpoint, CancellationToken cancellationToken = default)
            => Task.FromResult(AnkiConnectResult<int>.Success(6));
        public Task<AnkiConnectResult<IReadOnlyList<string>>> GetDeckNamesAsync(AnkiConnectEndpoint endpoint, CancellationToken cancellationToken = default)
            => Task.FromResult(AnkiConnectResult<IReadOnlyList<string>>.Success(["Default"]));
        public Task<AnkiConnectResult<IReadOnlyList<string>>> GetModelNamesAsync(AnkiConnectEndpoint endpoint, CancellationToken cancellationToken = default)
            => Task.FromResult(AnkiConnectResult<IReadOnlyList<string>>.Success(["Basic"]));
        public Task<AnkiConnectResult<IReadOnlyList<string>>> GetModelFieldNamesAsync(AnkiConnectEndpoint endpoint, string modelName, CancellationToken cancellationToken = default)
            => Task.FromResult(AnkiConnectResult<IReadOnlyList<string>>.Success(["Front", "Back"]));
        public Task<AnkiConnectResult<IReadOnlyList<string>>> GetMediaFilesNamesAsync(AnkiConnectEndpoint endpoint, string pattern, CancellationToken cancellationToken = default)
            => Task.FromResult(AnkiConnectResult<IReadOnlyList<string>>.Success([]));
        public Task<AnkiConnectResult<string>> StoreMediaFileAsync(AnkiConnectEndpoint endpoint, string filename, string base64Data, CancellationToken cancellationToken = default)
            => Task.FromResult(AnkiConnectResult<string>.Success(filename));
        public Task<AnkiConnectResult<IReadOnlyList<bool>>> CanAddNotesAsync(AnkiConnectEndpoint endpoint, IReadOnlyList<AnkiNotePayload> notes, CancellationToken cancellationToken = default)
            => Task.FromResult(AnkiConnectResult<IReadOnlyList<bool>>.Success(notes.Select(_ => true).ToArray()));
        public Task<AnkiConnectResult<IReadOnlyList<CanAddNoteDetail>>> CanAddNotesWithErrorDetailAsync(AnkiConnectEndpoint endpoint, IReadOnlyList<AnkiNotePayload> notes, CancellationToken cancellationToken = default)
            => Task.FromResult(AnkiConnectResult<IReadOnlyList<CanAddNoteDetail>>.Success(notes.Select(_ => new CanAddNoteDetail(true)).ToArray()));
        public Task<AnkiConnectResult<long>> AddNoteAsync(AnkiConnectEndpoint endpoint, AnkiNotePayload note, CancellationToken cancellationToken = default)
            => Task.FromResult(AnkiConnectResult<long>.Success(1));
        public Task<AnkiConnectResult<bool>> CreateModelAsync(AnkiConnectEndpoint endpoint, AnkiModelCreationPayload model, CancellationToken cancellationToken = default)
            => Task.FromResult(AnkiConnectResult<bool>.Success(true));
    }
}
