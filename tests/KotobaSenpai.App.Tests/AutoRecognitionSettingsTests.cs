using KotobaSenpai.App.Localization;
using KotobaSenpai.App.ViewModels;
using KotobaSenpai.Core.Dictionary;
using KotobaSenpai.Core.Localization;
using KotobaSenpai.Core.Logging;
using KotobaSenpai.Core.Ocr;
using KotobaSenpai.Core.Overlay;
using KotobaSenpai.Core.Settings;
using KotobaSenpai.Core.TargetWindow;
using KotobaSenpai.Core.Tokenization;
using KotobaSenpai.Core.WordGrouping;
using KotobaSenpai.Core.Workflow;
using KotobaSenpai.Core.Geometry;

namespace KotobaSenpai.App.Tests;

public sealed class AutoRecognitionSettingsTests
{
    [Fact]
    public void Explicitly_enabling_auto_recognition_starts_a_selected_target()
    {
        var controller = new FakeAutoRecognitionController();
        var target = new WindowTarget(new WindowHandle((nint)2), "Target", new ScreenRect(0, 0, 100, 100));
        var settings = new RecordingSettings();
        settings.SetValue(AutoRecognitionSettings.EnabledKey, "false");
        using var viewModel = Create(settings, controller, target);
        viewModel.Selection.SelectedWindow = target;

        viewModel.AutoRecognitionEnabled = true;

        Assert.True(controller.IsRunning);
        Assert.Equal(1, controller.StartCount);
    }

    [Fact]
    public void Auto_recognition_defaults_to_enabled_without_starting_when_the_setting_is_missing()
    {
        var settings = new RecordingSettings();
        var controller = new FakeAutoRecognitionController();
        using var viewModel = Create(settings, controller);

        Assert.True(viewModel.AutoRecognitionEnabled);
        Assert.False(controller.IsRunning);
        Assert.Null(settings.GetValue(AutoRecognitionSettings.EnabledKey));
    }

    [Fact]
    public void Changing_auto_recognition_persists_the_setting()
    {
        var settings = new RecordingSettings();
        using var viewModel = Create(settings);

        viewModel.AutoRecognitionEnabled = false;

        Assert.Equal("false", settings.GetValue(AutoRecognitionSettings.EnabledKey));

        viewModel.AutoRecognitionEnabled = true;

        Assert.Equal("true", settings.GetValue(AutoRecognitionSettings.EnabledKey));
    }

    [Fact]
    public async Task Default_auto_recognition_starts_after_manual_recognition_and_stops_when_disabled()
    {
        var settings = new RecordingSettings();
        var controller = new FakeAutoRecognitionController();
        var target = new WindowTarget(new WindowHandle((nint)2), "Target", new ScreenRect(0, 0, 100, 100));
        using var viewModel = Create(settings, controller, target);

        viewModel.Selection.SelectedWindow = target;

        Assert.False(controller.IsRunning);

        await viewModel.RecognizeCommand.ExecuteAsync(null);

        Assert.Equal(1, controller.StartCount);
        Assert.True(controller.IsRunning);

        viewModel.AutoRecognitionEnabled = false;

        Assert.False(controller.IsRunning);
        Assert.Equal("false", settings.GetValue(AutoRecognitionSettings.EnabledKey));
    }

    private sealed class RecordingSettings : KotobaSenpai.TestSupport.SettingsStub
    {
        private readonly Dictionary<string, string?> _values = new();

        public override string? GetValue(string key) => _values.TryGetValue(key, out var value) ? value : null;

        public override void SetValue(string key, string? value) => _values[key] = value;
    }

    private static RecognitionPageViewModel Create(
        ISettingsService settings,
        IAutoRecognitionController? controller = null,
        WindowTarget? target = null)
    {
        var localizer = new FakeLocalizer();
        var workflow = new WordOverlayApplicationService(
            new FakeRecognizer(),
            new WordGroupingService(new FakeTokenizer(), new SentenceSegmenter(), new FakeSpanResolver()),
            new FakeOverlay(), KotobaSenpai.TestSupport.PhraseAnalysisStub.Create());
        var logger = new FakeLogger();
        var selection = new TargetSelectionViewModel(new FakeWindowPicker(target), localizer, new UserMessageResolver(localizer), logger, frame => frame, ViewModelDependencies.Tracker(), ViewModelDependencies.Capture(), ViewModelDependencies.Elevation());
        var region = new FakeRegionSelector();
        var session = new RecognitionSessionController(workflow, settings, controller, logger);
        var actions = new KotobaSenpai.App.Reading.ReadingActions(selection, session, region, settings);
        return new RecognitionPageViewModel(selection, session, actions, region, settings, localizer, new UserMessageResolver(localizer), logger, ViewModelDependencies.Capture(), ViewModelDependencies.Support(), ViewModelDependencies.Shortcuts(), ViewModelDependencies.VerticalRecommendation(settings));
    }

    private sealed class FakeWindowPicker(WindowTarget? target) : IWindowPicker
    {
        public void Highlight(WindowTarget? target) { }
        public Task<WindowTarget?> PickAsync(CancellationToken cancellationToken = default) => Task.FromResult(target);
    }

    private sealed class FakeRegionSelector : IRegionSelector
    {
        public bool IsSelecting => false;
        public event EventHandler? SelectionStateChanged { add { } remove { } }
        public void Show(WindowTarget target, RecognitionRegion? initial = null) { }
        public void Flash(WindowTarget target, RecognitionRegion? region = null) { }
        public void StopFlashing() { }
        public void Cancel() { }
    }

    private sealed class FakeRecognizer : IWindowWordRecognizer
    {
        public Task<WordRecognitionResult> RecognizeAsync(
            Guid recognitionId,
            WindowTarget target,
            CancellationToken cancellationToken = default,
            ScreenRect? region = null)
            => Task.FromResult(new WordRecognitionResult(1, 1, []));
    }

    private sealed class FakeOverlay : IOverlayRenderer
    {
        public void Suspend() { }
        public void Show(WordOverlaySession session, Func<bool>? canRender = null) { }

        public void Hide() { }
    }

    private sealed class FakeTokenizer : ITokenizer
    {
        public IReadOnlyList<Token> Tokenize(string? text) => [];
    }

    private sealed class FakeSpanResolver : ITokenSpanResolver
    {
        public IReadOnlyList<LookupSpan> Resolve(IReadOnlyList<Token> tokens) => [];
    }

    private sealed class FakeLocalizer : IStringLocalizer
    {
        private EventHandler? _cultureChanged;

        public event EventHandler? CultureChanged
        {
            add => _cultureChanged += value;
            remove => _cultureChanged -= value;
        }

        public string Get(string key, params object[] args) => key;
    }

    private sealed class FakeLogger : ILogger
    {
        public void Log(LogLevel level, Exception? exception, string message, params object[] args) { }
    }

    private sealed class FakeAutoRecognitionController : IAutoRecognitionController
    {
        private bool _running;

        public int StartCount { get; private set; }

        public bool IsRunning => _running;

        public void Start(WindowTarget target, Func<CancellationToken, Task>? onChange = null)
        {
            StartCount++;
            _running = true;
        }

        public void Stop() => _running = false;

        public void Dispose() => _running = false;
    }
}
