using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using KotobaSenpai.Core.Anki;
using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.Overlay;
using KotobaSenpai.Core.PhraseAnalysis;
using KotobaSenpai.Core.Settings;
using KotobaSenpai.Core.TargetWindow;
using KotobaSenpai.Core.Tokenization;
using KotobaSenpai.Core.WordGrouping;
using KotobaSenpai.Presentation.Wpf.Overlay;
using KotobaSenpai.Presentation.Wpf.Threading;

namespace KotobaSenpai.Presentation.Wpf.Tests;

public sealed class VerticalOverlayPresentationTests
{
    [Fact]
    public Task Vertical_pill_renders_rounded_capsule_without_oval_clipping_and_rotated_glyphs_fit_bounds() => RunSta(() =>
    {
        var style = new OverlayAnnotationStyle(OverlayAppearanceSettings.Default with { OutlineEnabled = false });

        var pill = OverlayAnnotation.CreatePill(4, 100, OverlayColorRole.Underline, style);
        Assert.Equal(4, pill.Width);
        Assert.Equal(100, pill.Height);
        pill.Measure(new Size(4, 100));
        pill.Arrange(new Rect(0, 0, 4, 100));
        pill.UpdateLayout();

        var bmp = new RenderTargetBitmap(4, 100, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(pill);
        var pixels = new byte[4 * 100 * 4];
        bmp.CopyPixels(pixels, 4 * 4, 0);
        // Near the vertical ends (y = 8 and y = 92) a radius-2 capsule must fill the full width (unlike a radius-50 oval).
        var alphaTopEdge = pixels[(8 * 4 + 0) * 4 + 3];
        var alphaBottomEdge = pixels[(92 * 4 + 3) * 4 + 3];
        Assert.True(alphaTopEdge > 200, $"Expected vertical pill top edge pixel to be filled, alpha={alphaTopEdge}");
        Assert.True(alphaBottomEdge > 200, $"Expected vertical pill bottom edge pixel to be filled, alpha={alphaBottomEdge}");

        foreach (var ch in new[] { "ー", "「", "あ" })
        {
            var annotation = OverlayAnnotation.CreateText(ch, 20, OverlayColorRole.Furigana, style, vertical: true);
            Assert.True(annotation.Width > 0, $"Expected non-zero width for '{ch}'.");
            Assert.True(annotation.Height > 0, $"Expected non-zero height for '{ch}'.");
            annotation.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            annotation.Arrange(new Rect(0, 0, annotation.DesiredSize.Width, annotation.DesiredSize.Height));
            var rendered = new RenderTargetBitmap(
                Math.Max(1, (int)Math.Ceiling(annotation.Width)),
                Math.Max(1, (int)Math.Ceiling(annotation.Height)),
                96, 96, PixelFormats.Pbgra32);
            rendered.Render(annotation);
        }

        var longVowelVertical = OverlayAnnotation.CreateText("ー", 20, OverlayColorRole.Furigana, style, vertical: true);
        var longVowelHorizontal = OverlayAnnotation.CreateText("ー", 20, OverlayColorRole.Furigana, style, vertical: false);
        Assert.True(longVowelVertical.Height > longVowelVertical.Width,
            $"Expected rotated vertical long-vowel mark 'ー' to be taller than wide, got {longVowelVertical.Width}x{longVowelVertical.Height}.");
        // Horizontal CreateText keeps the font line-box height (26.6px > glyph width), so verify rendered ink bounds for both.
        var verticalInk = MeasureRenderedInkSize(longVowelVertical);
        var horizontalInk = MeasureRenderedInkSize(longVowelHorizontal);
        Assert.True(verticalInk.Height > verticalInk.Width,
            $"Expected vertical 'ー' ink bounds to be taller than wide, got {verticalInk.Width}x{verticalInk.Height}.");
        Assert.True(horizontalInk.Width > horizontalInk.Height,
            $"Expected horizontal 'ー' ink bounds to be wider than tall, got {horizontalInk.Width}x{horizontalInk.Height}.");
    });

    [Fact]
    public Task WpfOverlayRenderer_places_vertical_digraph_furigana_within_bounds_without_top_edge_overlap() => RunSta(() =>
    {
        var windowWidth = 300;
        var windowHeight = 200;
        var target = new WindowTarget(new WindowHandle(new nint(999)), "VerticalGame", new ScreenRect(0, 0, windowWidth, windowHeight));
        // Word with digraph reading きょう placed right at the top-right edge to exercise clamping and left-side fallback.
        var token = new Token("今日", "今日", "今日", "きょう", "きょう", "キョウ",
            new PartsOfSpeech("名詞", "*", "*", "*"), "", "", "1", 0);
        var word = new GroupedWord(token, new ScreenRect(268, 0, 28, 48))
            .WithOrientation(TextOrientation.Vertical);
        var session = WordOverlaySession.Start(target, [word]);

        var host = new FakeOverlayHost(new ScreenRect(0, 0, windowWidth, windowHeight));
        var renderer = new WpfOverlayRenderer(new WpfUiThread(Dispatcher.CurrentDispatcher), windowRegistry: new OverlayWindowRegistry(), nativeHost: host);
        try
        {
            renderer.Show(session);
            Pump();
            Assert.NotNull(host.LastPosition);
            Assert.True(host.LastHandle.IsValid);

            var source = HwndSource.FromHwnd(host.LastHandle.Value);
            Assert.NotNull(source);
            var overlayWindow = Assert.IsAssignableFrom<Window>(source!.RootVisual);
            overlayWindow.UpdateLayout();
            var canvas = Assert.IsType<Canvas>(overlayWindow.Content);
            var annotations = canvas.Children.OfType<OverlayAnnotation>().ToArray();
            Assert.NotEmpty(annotations);

            const double epsilon = 0.5;
            foreach (var annotation in annotations)
            {
                var left = Canvas.GetLeft(annotation);
                var top = Canvas.GetTop(annotation);
                Assert.True(left >= -epsilon && left + annotation.Width <= windowWidth + epsilon,
                    $"Annotation ({annotation.Role}) horizontally out of bounds: left={left}, width={annotation.Width}, windowWidth={windowWidth}.");
                Assert.True(top >= -epsilon && top + annotation.Height <= windowHeight + epsilon,
                    $"Annotation ({annotation.Role}) vertically out of bounds: top={top}, height={annotation.Height}, windowHeight={windowHeight}.");
            }

            var underline = Assert.Single(annotations, a => a.Role == OverlayColorRole.Underline);
            Assert.True(underline.Height > underline.Width,
                $"Expected vertical underline pill to be taller than wide, got {underline.Width}x{underline.Height}.");
            Assert.Equal(word.Rects[0].X, Canvas.GetLeft(underline), precision: 1);

            var furigana = annotations
                .Where(a => a.Role is OverlayColorRole.Furigana or OverlayColorRole.High or OverlayColorRole.Low)
                .OrderBy(Canvas.GetTop)
                .ToArray();
            Assert.Equal(3, furigana.Length); // Digraph きょう splits into き, ょ, う (atamadaka: High, High, Low).
            Assert.Equal(
                [OverlayColorRole.High, OverlayColorRole.High, OverlayColorRole.Low],
                furigana.Select(a => a.Role).ToArray());
            for (var i = 0; i < furigana.Length; i++)
            {
                var left = Canvas.GetLeft(furigana[i]);
                Assert.True(left + furigana[i].Width <= word.Rects[0].X + epsilon,
                    $"Expected right-edge vertical furigana glyph {i} to fall back left of word x={word.Rects[0].X}, got right={left + furigana[i].Width}.");
                if (i > 0)
                {
                    var prevTop = Canvas.GetTop(furigana[i - 1]);
                    var curTop = Canvas.GetTop(furigana[i]);
                    Assert.True(curTop > prevTop,
                        $"Expected vertical furigana glyph {i} top ({curTop}) to be below glyph {i - 1} top ({prevTop}).");
                    Assert.True(curTop >= prevTop + furigana[i - 1].Height - epsilon,
                        $"Expected vertical furigana glyphs {i - 1} and {i} not to overlap vertically.");
                }
            }
        }
        finally
        {
            renderer.Hide();
            renderer.Dispose();
        }
    });

    [Fact]
    public Task PhrasePopup_prefers_left_for_vertical_right_for_horizontal_and_exports_anki_in_vertical_mode() => RunSta(() =>
    {
        var workArea = new ScreenRect(0, 0, 1200, 800);
        var anchor = new ScreenRect(580, 220, 32, 120);
        var settings = new MemorySettings();
        var prefs = new AnkiConnectPreferences(settings);
        prefs.Save(new AnkiConnectConfiguration
        {
            Enabled = true,
            DeckName = "Mining",
            ModelName = "Basic",
            WordField = "Word",
        });
        var ankiClient = new StubAnkiClient();
        var coordinator = new AnkiExportCoordinator(prefs, ankiClient);

        var verticalHost = new FakeOverlayHost(workArea);
        var verticalPopup = new PhrasePopup(windowRegistry: new OverlayWindowRegistry(), nativeHost: verticalHost, anki: coordinator);
        var horizontalHost = new FakeOverlayHost(workArea);
        var horizontalPopup = new PhrasePopup(windowRegistry: new OverlayWindowRegistry(), nativeHost: horizontalHost);
        try
        {
            var meaning = new WordMeaningView("桜", "さくら", "Noun", "cherry blossom", "");
            verticalPopup.ShowWordMeaning(meaning, anchor, orientation: TextOrientation.Vertical);
            horizontalPopup.ShowWordMeaning(meaning, anchor, orientation: TextOrientation.Horizontal);
            Pump();

            Assert.NotNull(verticalHost.LastPosition);
            Assert.NotNull(horizontalHost.LastPosition);
            Assert.True(verticalHost.LastPosition!.Value.Right <= anchor.X,
                $"Expected vertical popup to prefer left side of anchor {anchor}, got {verticalHost.LastPosition.Value}");
            Assert.True(horizontalHost.LastPosition!.Value.X >= anchor.Right,
                $"Expected horizontal popup to prefer right side of anchor {anchor}, got {horizontalHost.LastPosition.Value}");

            var addButton = Assert.IsType<Button>(verticalPopup.FindName("AnkiAddButton"));
            Assert.True(addButton.IsEnabled);
            addButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            PumpUntil(() => addButton.IsEnabled && ankiClient.LastNote is not null);
            Assert.Equal("桜", ankiClient.LastNote!.Fields["Word"]);
            Assert.Equal("Added to Anki", Assert.IsType<TextBlock>(verticalPopup.FindName("AnkiStatusText")).Text);
        }
        finally
        {
            verticalPopup.Close();
            horizontalPopup.Close();
        }
    });

    private static Size MeasureRenderedInkSize(OverlayAnnotation annotation)
    {
        var width = Math.Max(1, (int)Math.Ceiling(annotation.Width));
        var height = Math.Max(1, (int)Math.Ceiling(annotation.Height));
        annotation.Measure(new Size(width, height));
        annotation.Arrange(new Rect(0, 0, width, height));
        annotation.UpdateLayout();

        var bmp = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(annotation);
        var stride = width * 4;
        var pixels = new byte[stride * height];
        bmp.CopyPixels(pixels, stride, 0);

        int minX = width, minY = height, maxX = -1, maxY = -1;
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                if (pixels[y * stride + x * 4 + 3] > 0)
                {
                    if (x < minX) minX = x;
                    if (x > maxX) maxX = x;
                    if (y < minY) minY = y;
                    if (y > maxY) maxY = y;
                }
            }
        }

        Assert.True(maxX >= minX && maxY >= minY, "Expected annotation to render visible pixels.");
        return new Size(maxX - minX + 1, maxY - minY + 1);
    }

    private static Task RunSta(Action action)
    {
        var tcs = new TaskCompletionSource();
        var thread = new Thread(() =>
        {
            try
            {
                action();
                tcs.SetResult();
            }
            catch (Exception ex)
            {
                tcs.SetException(ex);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return tcs.Task;
    }

    private static void Pump()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }

    private static void PumpUntil(Func<bool> condition, int timeoutMs = 3000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (!condition() && Environment.TickCount64 < deadline)
        {
            Pump();
            Thread.Yield();
        }
        Assert.True(condition(), "Timed out waiting for async UI action.");
    }

    private sealed class FakeOverlayHost(ScreenRect workArea) : IOverlayNativeHost
    {
        public ScreenRect DesktopBounds => workArea;
        public ScreenRect? LastPosition { get; private set; }
        public WindowHandle LastHandle { get; private set; }
        public void PositionOverDesktop(WindowHandle handle) { }
        public double ReadDpiScale(WindowHandle handle) => 1d;
        public bool TryReadDpiScale(WindowHandle handle, out double scale) { scale = 1d; return true; }
        public void ConfigureInput(WindowHandle hwnd, bool clickThrough) { }
        public void PositionAboveTarget(WindowHandle handle, WindowTarget target, int edgePaddingPixels = 0, KotobaSenpai.Core.Logging.ILogger? logger = null)
        {
            LastHandle = handle;
            LastPosition = target.Bounds;
        }
        public uint ReadDpi(WindowHandle hwnd) => 96;
        public bool TryGetWorkArea(ScreenRect anchor, out ScreenRect area, out int error) { area = workArea; error = 0; return true; }
        public bool TryGetWindowBounds(WindowHandle hwnd, out ScreenRect bounds) { bounds = LastPosition ?? new ScreenRect(0, 0, 320, 220); return true; }
        public bool TrySetWindowPosition(WindowHandle hwnd, ScreenRect position, out int error) { LastPosition = position; error = 0; return true; }
        public bool TryGetCursorPosition(out int x, out int y) { x = 0; y = 0; return false; }
        public void LogDiagnostics(KotobaSenpai.Core.Logging.ILogger logger, WindowHandle handle, WindowHandle ownerHandle, string reason,
            string sessionId, bool isVisible, string visibility, string windowState) { }
    }

    private sealed class MemorySettings : ISettingsService
    {
        private readonly Dictionary<string, string?> _values = new(StringComparer.Ordinal);
        public string? GetValue(string key) => _values.TryGetValue(key, out var value) ? value : null;
        public void SetValue(string key, string? value)
        {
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

    private sealed class StubAnkiClient : IAnkiConnectClient
    {
        public AnkiNotePayload? LastNote { get; private set; }
        public Task<AnkiConnectResult<int>> GetVersionAsync(AnkiConnectEndpoint endpoint, CancellationToken cancellationToken = default)
            => Task.FromResult(AnkiConnectResult<int>.Success(6));
        public Task<AnkiConnectResult<IReadOnlyList<string>>> GetDeckNamesAsync(AnkiConnectEndpoint endpoint, CancellationToken cancellationToken = default)
            => Task.FromResult(AnkiConnectResult<IReadOnlyList<string>>.Success(["Mining"]));
        public Task<AnkiConnectResult<IReadOnlyList<string>>> GetModelNamesAsync(AnkiConnectEndpoint endpoint, CancellationToken cancellationToken = default)
            => Task.FromResult(AnkiConnectResult<IReadOnlyList<string>>.Success(["Basic"]));
        public Task<AnkiConnectResult<IReadOnlyList<string>>> GetModelFieldNamesAsync(AnkiConnectEndpoint endpoint, string modelName, CancellationToken cancellationToken = default)
            => Task.FromResult(AnkiConnectResult<IReadOnlyList<string>>.Success(["Word"]));
        public Task<AnkiConnectResult<IReadOnlyList<string>>> GetMediaFilesNamesAsync(AnkiConnectEndpoint endpoint, string pattern, CancellationToken cancellationToken = default)
            => Task.FromResult(AnkiConnectResult<IReadOnlyList<string>>.Success([]));
        public Task<AnkiConnectResult<string>> StoreMediaFileAsync(AnkiConnectEndpoint endpoint, string filename, string base64Data, CancellationToken cancellationToken = default)
            => Task.FromResult(AnkiConnectResult<string>.Success(filename));
        public Task<AnkiConnectResult<IReadOnlyList<bool>>> CanAddNotesAsync(AnkiConnectEndpoint endpoint, IReadOnlyList<AnkiNotePayload> notes, CancellationToken cancellationToken = default)
            => Task.FromResult(AnkiConnectResult<IReadOnlyList<bool>>.Success(notes.Select(_ => true).ToArray()));
        public Task<AnkiConnectResult<IReadOnlyList<CanAddNoteDetail>>> CanAddNotesWithErrorDetailAsync(AnkiConnectEndpoint endpoint, IReadOnlyList<AnkiNotePayload> notes, CancellationToken cancellationToken = default)
            => Task.FromResult(AnkiConnectResult<IReadOnlyList<CanAddNoteDetail>>.Success(notes.Select(_ => new CanAddNoteDetail(true)).ToArray()));
        public Task<AnkiConnectResult<long>> AddNoteAsync(AnkiConnectEndpoint endpoint, AnkiNotePayload note, CancellationToken cancellationToken = default)
        {
            LastNote = note;
            return Task.FromResult(AnkiConnectResult<long>.Success(1L));
        }
        public Task<AnkiConnectResult<bool>> CreateModelAsync(AnkiConnectEndpoint endpoint, AnkiModelCreationPayload model, CancellationToken cancellationToken = default)
            => Task.FromResult(AnkiConnectResult<bool>.Success(true));
    }
}
