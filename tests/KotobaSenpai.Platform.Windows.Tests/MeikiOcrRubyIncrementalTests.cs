using System.Drawing;
using System.Globalization;
using KotobaSenpai.Core.Dictionary;
using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.Logging;
using KotobaSenpai.Core.Ocr;
using KotobaSenpai.Core.Overlay;
using KotobaSenpai.Core.PhraseAnalysis;
using KotobaSenpai.Core.TargetWindow;
using KotobaSenpai.Core.Tokenization;
using KotobaSenpai.Core.WordGrouping;
using KotobaSenpai.Core.Workflow;
using KotobaSenpai.Platform.Windows.Ocr;
using KotobaSenpai.Platform.Windows.Ocr.MeikiOcr;
using KotobaSenpai.TestSupport;

namespace KotobaSenpai.Platform.Windows.Tests;

public sealed class MeikiOcrRubyIncrementalTests
{
    [Fact]
    public async Task Newly_visible_sentences_are_analyzed_once_when_ruby_appears_with_the_last_sentence()
    {
        var modelDirectory = Environment.GetEnvironmentVariable("KOTOBA_MEIKIOCR_MODEL_DIR");
        if (string.IsNullOrWhiteSpace(modelDirectory))
        {
            modelDirectory = Path.Combine(AppContext.BaseDirectory, "Models");
            if (!HasModels(modelDirectory))
                return; // ONNX models are optional in CI.
        }

        var fixturePath = Path.Combine(AppContext.BaseDirectory, "Fixtures", "meikiocr-ruby-incremental.png");
        var frames = new SequencedFrameCapture(
            LoadFrame(fixturePath, coverFromY: 72),
            LoadFrame(fixturePath, coverFromY: 132),
            LoadFrame(fixturePath, coverFromY: null),
            LoadFrame(fixturePath, coverFromY: null));
        var logger = new RecordingLogger();
        using var recognizer = new MeikiOcrWordRecognizer(frames, logger, new EmptySettings());
        var analyzer = new RecordingPhraseAnalyzer();
        var overlay = new RecordingOverlay();
        var tokenizer = new CharacterTokenizer();
        var spanResolver = new IdentitySpanResolver();
        using var service = new WordOverlayApplicationService(
            recognizer,
            new WordGroupingService(tokenizer, new SentenceSegmenter(), spanResolver),
            overlay,
            new PhraseAnalysisOrchestrator(
                analyzer,
                new SentenceSegmenter(),
                new SentenceTokenBuilder(tokenizer, spanResolver)));
        var target = new WindowTarget((nint)42, "VN", new ScreenRect(0, 0, frames.Width, frames.Height));

        var first = await service.RecognizeAndShowAsync(target);
        Assert.Single(first.Lines);
        Assert.Single(analyzer.Requests);
        var firstRequest = analyzer.Requests[0];

        var second = await service.RecognizeChangedAndShowAsync(target);
        Assert.NotNull(second);
        Assert.Equal(2, second.Lines.Count);
        Assert.Equal(2, analyzer.Requests.Count);
        Assert.Equal(firstRequest.SegmentText, analyzer.Requests[0].SegmentText);
        var secondRequest = analyzer.Requests[1].SegmentText;
        Assert.Contains("古い商店街", secondRequest, StringComparison.Ordinal);
        Assert.Equal($"translation:{firstRequest.SegmentText}", overlay.LastSession!.GetSentenceTranslation(firstRequest.SegmentId)?.Translation);

        var third = await service.RecognizeChangedAndShowAsync(target);
        Assert.NotNull(third);
        Assert.Equal(3, third.Lines.Count);
        Assert.Equal(3, analyzer.Requests.Count);
        Assert.Equal([firstRequest.SegmentText, secondRequest], analyzer.Requests.Take(2).Select(request => request.SegmentText));
        Assert.Contains("駅前", string.Concat(third.Lines.Select(line => line.Text)), StringComparison.Ordinal);
        Assert.DoesNotContain(third.Lines, line => line.Text.Contains("えきまえ", StringComparison.Ordinal));
        Assert.Contains("MeikiOcr: removed 4 ruby annotation characters", logger.Messages);
        var thirdRequest = analyzer.Requests[2].SegmentText;
        Assert.Contains("駅前", thirdRequest, StringComparison.Ordinal);
        Assert.Equal($"translation:{firstRequest.SegmentText}", overlay.LastSession!.GetSentenceTranslation(firstRequest.SegmentId)?.Translation);

        var repeated = await service.RecognizeChangedAndShowAsync(target);
        Assert.NotNull(repeated);
        Assert.Equal(3, analyzer.Requests.Count);
        Assert.Equal([firstRequest.SegmentText, secondRequest, thirdRequest], analyzer.Requests.Select(request => request.SegmentText));
    }

    [Fact]
    public async Task New_lines_do_not_reanalyze_a_completed_block_after_ocr_resegmentation()
    {
        var modelDirectory = Environment.GetEnvironmentVariable("KOTOBA_MEIKIOCR_MODEL_DIR");
        if (string.IsNullOrWhiteSpace(modelDirectory))
        {
            modelDirectory = Path.Combine(AppContext.BaseDirectory, "Models");
            if (!HasModels(modelDirectory))
                return; // ONNX models are optional in CI.
        }

        var fixtureDirectory = Path.Combine(AppContext.BaseDirectory, "Fixtures");
        var initialFixturePath = Path.Combine(fixtureDirectory, "meikiocr-completed-block-resegmentation-initial.png");
        var updatedFixturePath = Path.Combine(fixtureDirectory, "meikiocr-completed-block-resegmentation.png");
        var frames = new SequencedFrameCapture(
            LoadFrame(initialFixturePath, coverFromY: null),
            LoadFrame(updatedFixturePath, coverFromY: null));
        using var recognizer = new MeikiOcrWordRecognizer(frames, new RecordingLogger(), new EmptySettings());
        var analyzer = new RecordingPhraseAnalyzer();
        var tokenizer = new CharacterTokenizer();
        var spanResolver = new IdentitySpanResolver();
        using var service = new WordOverlayApplicationService(
            recognizer,
            new WordGroupingService(tokenizer, new SentenceSegmenter(), spanResolver),
            new RecordingOverlay(),
            new PhraseAnalysisOrchestrator(
                analyzer,
                new SentenceSegmenter(),
                new SentenceTokenBuilder(tokenizer, spanResolver)));
        var target = new WindowTarget((nint)42, "VN", new ScreenRect(0, 0, frames.Width, frames.Height));

        var first = await service.RecognizeAndShowAsync(target);
        Assert.Contains("新校舎", string.Concat(first.Lines.Select(line => line.Text)), StringComparison.Ordinal);
        Assert.Single(analyzer.Requests);

        var second = await service.RecognizeChangedAndShowAsync(target);
        Assert.NotNull(second);
        var secondText = string.Concat(second.Lines.Select(line => line.Text));
        var previousTextInSecondFrame = string.Concat(second.Lines.Take(first.Lines.Count).Select(line => line.Text));
        Assert.NotEqual(string.Concat(first.Lines.Select(line => line.Text)), previousTextInSecondFrame);
        Assert.Contains("かくて", secondText, StringComparison.Ordinal);
        Assert.Contains("再び学舎", secondText, StringComparison.Ordinal);
        Assert.Equal(2, analyzer.Requests.Count);
        Assert.DoesNotContain("遠い", analyzer.Requests[1].SegmentText, StringComparison.Ordinal);
    }

    private static bool HasModels(string directory)
        => File.Exists(Path.Combine(directory, "meiki.text.detect.v0.1.960x544.onnx"))
            && File.Exists(Path.Combine(directory, "meiki.text.rec.v0.960x32.onnx"));

    private static CapturedFrame LoadFrame(string path, int? coverFromY)
    {
        using var image = new Bitmap(path);
        if (coverFromY is int top)
        {
            using var graphics = Graphics.FromImage(image);
            using var brush = new SolidBrush(Color.FromArgb(36, 38, 42));
            graphics.FillRectangle(brush, 0, top, image.Width, image.Height - top);
        }

        return new CapturedFrame(image.Width, image.Height, OcrBitmap.CopyPixels(image));
    }

    private sealed class SequencedFrameCapture(params CapturedFrame[] frames) : IWindowFrameCapture
    {
        private int _index;

        public int Width => frames[0].Width;
        public int Height => frames[0].Height;

        public Task<CapturedFrame> CaptureAsync(
            WindowTarget target,
            CancellationToken cancellationToken = default,
            ScreenRect? region = null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var frame = frames[Math.Min(_index++, frames.Length - 1)];
            return Task.FromResult(frame);
        }

        public void Stop() { }
    }

    private sealed class EmptySettings : SettingsStub
    {
        public override string? GetValue(string key) => null;
        public override void SetValue(string key, string? value) { }
    }

    private sealed class RecordingLogger : ILogger
    {
        public List<string> Messages { get; } = [];

        public void Log(LogLevel level, Exception? exception, string message, params object[] args)
            => Messages.Add(string.Format(CultureInfo.InvariantCulture, message, args));
    }

    private sealed class RecordingPhraseAnalyzer : ILlmPhraseAnalyzer
    {
        public List<PhraseAnalysisRequest> Requests { get; } = [];

        public Task<PhraseAnalysisResult> AnalyzeAsync(
            PhraseAnalysisRequest request,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Requests.Add(request);
            return Task.FromResult(new PhraseAnalysisResult(PhraseAnalysisOutcome.Success, [])
            {
                Translation = $"translation:{request.SegmentText}",
            });
        }
    }

    private sealed class RecordingOverlay : IOverlayRenderer
    {
        public WordOverlaySession? LastSession { get; private set; }

        public void Show(WordOverlaySession session, Func<bool>? canRender = null) => LastSession = session;
        public void Hide() => LastSession = null;
        public void Suspend() { }
    }

    private sealed class CharacterTokenizer : ITokenizer
    {
        public IReadOnlyList<Token> Tokenize(string? text)
            => (text ?? string.Empty)
                .Select((character, index) =>
                {
                    var surface = character.ToString();
                    return new Token(surface, surface, surface, surface, surface, surface,
                        new PartsOfSpeech("", "", "", ""), "", "", "", index);
                })
                .ToArray();
    }

    private sealed class IdentitySpanResolver : ITokenSpanResolver
    {
        public IReadOnlyList<LookupSpan> Resolve(IReadOnlyList<Token> tokens)
            => tokens.Select(token => new LookupSpan([token], token.Surface, [])).ToArray();
    }
}
