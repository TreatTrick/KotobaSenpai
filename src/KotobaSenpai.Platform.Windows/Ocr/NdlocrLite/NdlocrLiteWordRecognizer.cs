using System.IO;
using KotobaSenpai.Core.Errors;
using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.Logging;
using KotobaSenpai.Core.Ocr;
using KotobaSenpai.Core.Settings;
using KotobaSenpai.Core.TargetWindow;
using KotobaSenpai.Platform.Windows.Capture;
using KotobaSenpai.Platform.Windows.Ocr.MeikiOcr;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace KotobaSenpai.Platform.Windows.Ocr.NdlocrLite;

/// <summary>
/// Vertical Japanese OCR recognizer backed by NDLOCR-Lite v2 (DEIMv2 layout detector + PARSeq line recognizer)
/// via <c>Microsoft.ML.OnnxRuntime</c> on CPU. Binary weights and <c>NDLmoji.yaml</c> are never committed to git;
/// when missing, <see cref="RecognizeAsync"/> throws <see cref="WindowsPlatformException"/> with
/// <see cref="ErrorCodes.OcrModelMissing"/> and setup/license guidance.
/// </summary>
public sealed class NdlocrLiteWordRecognizer : IWindowWordRecognizer, IDisposable
{
    public const string EngineId = "ndlocr-lite";

    private readonly IWindowFrameCapture _capture;
    private readonly ILogger? _logger;
    private readonly string? _modelDirectory;
    private readonly LatestRecognizedFrame? _latestRecognizedFrame;
    private readonly ISettingsService? _settings;
    private readonly NdlocrLiteModelAvailability? _availability;
    private readonly OcrFrameCache<OcrLine> _frameCache = new();
    private readonly object _gate = new();

    private string? _loadedModelDirectory;
    private InferenceSession? _layoutSession;
    private InferenceSession? _rec100Session;
    private InferenceSession? _rec50Session;
    private InferenceSession? _rec30Session;
    private string[]? _charset;
    private int _detInputWidth = 1024;
    private int _detInputHeight = 1024;
    private int _rec100InputWidth = 768;
    private int _rec100InputHeight = 24;
    private int _rec50InputWidth = 384;
    private int _rec50InputHeight = 24;
    private int _rec30InputWidth = 256;
    private int _rec30InputHeight = 24;
    private bool _disposed;

    public NdlocrLiteWordRecognizer(
        IWindowFrameCapture capture,
        ILogger? logger = null,
        string? modelDirectory = null,
        LatestRecognizedFrame? latestRecognizedFrame = null,
        ISettingsService? settings = null,
        NdlocrLiteModelAvailability? availability = null)
    {
        _capture = capture ?? throw new ArgumentNullException(nameof(capture));
        _logger = logger;
        _modelDirectory = modelDirectory;
        _latestRecognizedFrame = latestRecognizedFrame;
        _settings = settings;
        _availability = availability;
    }

    /// <summary>Checks whether required NDLOCR-Lite v2 assets are installed locally.</summary>
    public NdlocrLiteModelStatus GetModelStatus()
        => _modelDirectory is null && _availability is not null
            ? _availability.RefreshAvailability()
            : NdlocrLiteModelAssets.CheckAvailability(_modelDirectory);

    public async Task<WordRecognitionResult> RecognizeAsync(
        Guid recognitionId,
        WindowTarget target,
        CancellationToken cancellationToken = default,
        ScreenRect? region = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        cancellationToken.ThrowIfCancellationRequested();

        var status = GetModelStatus();
        if (!status.IsAvailable)
        {
            var guidance = status.BuildSetupGuidance();
            _logger?.LogWarning("[OCR] {0}", guidance);
            _latestRecognizedFrame?.Clear();
            throw new WindowsPlatformException(ErrorCodes.OcrModelMissing, guidance);
        }

        EnsureSessionsLoaded(status.ModelDirectory);

        int frameWidth = target.Bounds.Width, frameHeight = target.Bounds.Height;
        var crop = CropRegion.Resolve(region, frameWidth, frameHeight);
        var offsetX = crop?.X ?? 0;
        var offsetY = crop?.Y ?? 0;

        try
        {
            var frame = await _capture.CaptureAsync(target, cancellationToken, crop).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return RecognizeCapturedFrame(
                recognitionId,
                target,
                frame,
                crop,
                frameWidth,
                frameHeight,
                offsetX,
                offsetY,
                updateFrameCache: true,
                cancellationToken);
        }
        catch
        {
            _latestRecognizedFrame?.Clear();
            throw;
        }
    }

    /// <summary>Runs NDLOCR-Lite against an already-captured frame so Auto routing can share a single capture.</summary>
    internal WordRecognitionResult RecognizeCapturedFrame(
        Guid recognitionId,
        WindowTarget target,
        CapturedFrame frame,
        ScreenRect? crop,
        int frameWidth,
        int frameHeight,
        int offsetX,
        int offsetY,
        bool updateFrameCache,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(frame);
        cancellationToken.ThrowIfCancellationRequested();

        var status = GetModelStatus();
        if (!status.IsAvailable)
        {
            var guidance = status.BuildSetupGuidance();
            _logger?.LogWarning("[OCR] {0}", guidance);
            _latestRecognizedFrame?.Clear();
            throw new WindowsPlatformException(ErrorCodes.OcrModelMissing, guidance);
        }

        EnsureSessionsLoaded(status.ModelDirectory);

        IReadOnlyList<OcrLine> ordered;
        if (updateFrameCache && _frameCache.TryGet(target.Handle, crop, frame, out var cachedLines, engineId: EngineId))
        {
            ordered = cachedLines;
        }
        else
        {
            ordered = RunInference(frame, frameWidth, frameHeight, offsetX, offsetY, cancellationToken);
            if (_settings is not null && DiagnosticRecordingSettings.IsEnabled(_settings))
                MeikiOcrWordRecognizer.DumpOcrLineDiagnostics(recognitionId, frame, ordered, target, EngineId);
            if (updateFrameCache)
                _frameCache.Remember(target.Handle, crop, frame, ordered, engineId: EngineId);
        }

        _latestRecognizedFrame?.Record(target.Handle, crop, frameWidth, frameHeight, frame);
        return new WordRecognitionResult(frameWidth, frameHeight, ordered);
    }

    private IReadOnlyList<OcrLine> RunInference(
        CapturedFrame frame,
        int frameWidth,
        int frameHeight,
        int offsetX,
        int offsetY,
        CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var layoutSession = _layoutSession!;
            var rec100Session = _rec100Session!;
            var charset = _charset!;

            try
            {
                return OnnxRunCancellation.Execute(cancellationToken, options =>
                {
                    var detections = RunDetection(layoutSession, frame, options, cancellationToken);
                    var lines = new List<OcrLine>(detections.Count);

                    foreach (var detection in detections)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var (recognized, meanConf) = RecognizeLineWithLongLineSplit(
                            frame, detection, rec100Session, charset, options, cancellationToken);

                        var line = NdlocrLitePostprocessor.BuildOcrLine(
                            recognized,
                            meanConf,
                            detection.X1,
                            detection.Y1,
                            detection.X2,
                            detection.Y2,
                            frameWidth,
                            frameHeight,
                            offsetX,
                            offsetY);
                        if (line is not null)
                            lines.Add(line);
                    }

                    return OcrLineOrdering.OrderForReading(lines);
                });
            }
            catch (OperationCanceledException) { throw; }
            catch (WindowsPlatformException) { throw; }
            catch (Exception ex)
            {
                throw new WindowsPlatformException(
                    ErrorCodes.OcrInferenceFailed,
                    "NDLOCR-Lite vertical OCR inference failed.",
                    ex);
            }
        }
    }

    private IReadOnlyList<NdlocrLiteDetection> RunDetection(
        InferenceSession layoutSession,
        CapturedFrame frame,
        RunOptions options,
        CancellationToken cancellationToken)
    {
        var (imageTensor, origSizes, maxWh) = NdlocrLitePreprocessor.CreateDetectionInput(
            frame, _detInputWidth, _detInputHeight, cancellationToken);

        var inputNames = layoutSession.InputNames;
        var inputs = new List<NamedOnnxValue>(2)
        {
            NamedOnnxValue.CreateFromTensor(inputNames[0], imageTensor),
        };
        if (inputNames.Count > 1)
            inputs.Add(NamedOnnxValue.CreateFromTensor(inputNames[1], origSizes));

        using var outputs = layoutSession.Run(inputs, layoutSession.OutputNames, options);
        return NdlocrLitePostprocessor.ParseDetections(
            outputs.ToArray(),
            maxWh,
            _detInputWidth,
            _detInputHeight,
            frame.Width,
            frame.Height);
    }

    private (string Text, float Confidence) RecognizeLineWithLongLineSplit(
        CapturedFrame frame,
        NdlocrLiteDetection detection,
        InferenceSession rec100Session,
        IReadOnlyList<string> charset,
        RunOptions options,
        CancellationToken cancellationToken)
    {
        var boxW = detection.X2 - detection.X1;
        var boxH = detection.Y2 - detection.Y1;
        NdlocrLiteRecognitionResult result;

        // DEIMv2's pred_char_cnt output is a categorical tier code (not a raw character count) matching upstream src/ocr.py:
        // 3 -> 30-char model (overflow >= 25 to 50-char, then >= 45 to 100-char),
        // 2 -> 50-char model (overflow >= 45 to 100-char),
        // else (including 1, 0, 100, or absent) -> 100-char model.
        var tier = detection.PredictedCharCount > 0f ? (int)MathF.Round(detection.PredictedCharCount) : 0;
        if (tier == 3 && _rec30Session is not null)
        {
            result = RunRecognition(_rec30Session, _rec30InputWidth, _rec30InputHeight,
                frame, detection.X1, detection.Y1, detection.X2, detection.Y2, charset, options, cancellationToken);
            if (result.RawCharacterCount >= 25)
            {
                if (_rec50Session is not null)
                {
                    result = RunRecognition(_rec50Session, _rec50InputWidth, _rec50InputHeight,
                        frame, detection.X1, detection.Y1, detection.X2, detection.Y2, charset, options, cancellationToken);
                    if (result.RawCharacterCount >= 45)
                    {
                        result = RunRecognition(rec100Session, _rec100InputWidth, _rec100InputHeight,
                            frame, detection.X1, detection.Y1, detection.X2, detection.Y2, charset, options, cancellationToken);
                    }
                }
                else
                {
                    result = RunRecognition(rec100Session, _rec100InputWidth, _rec100InputHeight,
                        frame, detection.X1, detection.Y1, detection.X2, detection.Y2, charset, options, cancellationToken);
                }
            }
        }
        else if (tier == 2 && _rec50Session is not null)
        {
            result = RunRecognition(_rec50Session, _rec50InputWidth, _rec50InputHeight,
                frame, detection.X1, detection.Y1, detection.X2, detection.Y2, charset, options, cancellationToken);
            if (result.RawCharacterCount >= 45)
            {
                result = RunRecognition(rec100Session, _rec100InputWidth, _rec100InputHeight,
                    frame, detection.X1, detection.Y1, detection.X2, detection.Y2, charset, options, cancellationToken);
            }
        }
        else
        {
            result = RunRecognition(rec100Session, _rec100InputWidth, _rec100InputHeight,
                frame, detection.X1, detection.Y1, detection.X2, detection.Y2, charset, options, cancellationToken);
        }

        // Upstream src/ocr.py splits very long horizontal lines in half when the 100-char decoder hits its limit.
        if (result.RawCharacterCount >= NdlocrLitePostprocessor.LongLineSplitCharacterThreshold && boxH < boxW && boxW >= 4)
        {
            var midX = detection.X1 + boxW / 2;
            var left = RunRecognition(rec100Session, _rec100InputWidth, _rec100InputHeight,
                frame, detection.X1, detection.Y1, midX, detection.Y2, charset, options, cancellationToken);
            var right = RunRecognition(rec100Session, _rec100InputWidth, _rec100InputHeight,
                frame, midX, detection.Y1, detection.X2, detection.Y2, charset, options, cancellationToken);

            var combinedText = left.Text + right.Text;
            var combinedCount = left.RawCharacterCount + right.RawCharacterCount;
            var combinedConf = combinedCount > 0
                ? (left.MeanConfidence * left.RawCharacterCount + right.MeanConfidence * right.RawCharacterCount) / combinedCount
                : result.MeanConfidence;
            return (combinedText, combinedConf);
        }

        return (result.Text, result.MeanConfidence);
    }

    private static NdlocrLiteRecognitionResult RunRecognition(
        InferenceSession session,
        int inputWidth,
        int inputHeight,
        CapturedFrame frame,
        int x1,
        int y1,
        int x2,
        int y2,
        IReadOnlyList<string> charset,
        RunOptions options,
        CancellationToken cancellationToken)
    {
        var inputTensor = NdlocrLitePreprocessor.CreateRecognitionInput(
            frame, x1, y1, x2, y2, inputWidth, inputHeight, cancellationToken);
        var inputName = session.InputNames[0];
        using var outputs = session.Run([NamedOnnxValue.CreateFromTensor(inputName, inputTensor)], session.OutputNames, options);
        var logits = outputs[0].AsTensor<float>();
        return NdlocrLitePostprocessor.DecodeRecognitionOutput(logits, charset);
    }

    private void EnsureSessionsLoaded(string modelDirectory)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_layoutSession is not null
                && _rec100Session is not null
                && _charset is not null
                && string.Equals(_loadedModelDirectory, modelDirectory, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            DisposeSessions();

            try
            {
                using var sessionOptions = MeikiOcrInferenceSession.CreateSessionOptions();
                var layoutPath = Path.Combine(modelDirectory, NdlocrLiteModelAssets.DetectionModelFileName);
                var rec100Path = Path.Combine(modelDirectory, NdlocrLiteModelAssets.RecognitionModel100FileName);
                var charsetPath = Path.Combine(modelDirectory, NdlocrLiteModelAssets.CharsetFileName);

                var charset = NdlocrLiteCharset.LoadFromFile(charsetPath);
                var layout = new InferenceSession(layoutPath, sessionOptions);
                InferenceSession? rec100 = null;
                InferenceSession? rec50 = null;
                InferenceSession? rec30 = null;
                try
                {
                    rec100 = new InferenceSession(rec100Path, sessionOptions);

                    var rec50Path = Path.Combine(modelDirectory, NdlocrLiteModelAssets.RecognitionModel50FileName);
                    if (File.Exists(rec50Path))
                        rec50 = new InferenceSession(rec50Path, sessionOptions);

                    var rec30Path = Path.Combine(modelDirectory, NdlocrLiteModelAssets.RecognitionModel30FileName);
                    if (File.Exists(rec30Path))
                        rec30 = new InferenceSession(rec30Path, sessionOptions);

                    (_detInputWidth, _detInputHeight) = ReadImageInputSize(layout, defaultWidth: 1024, defaultHeight: 1024);
                    (_rec100InputWidth, _rec100InputHeight) = ReadImageInputSize(rec100, defaultWidth: 768, defaultHeight: 24);
                    if (rec50 is not null)
                        (_rec50InputWidth, _rec50InputHeight) = ReadImageInputSize(rec50, defaultWidth: 384, defaultHeight: 24);
                    if (rec30 is not null)
                        (_rec30InputWidth, _rec30InputHeight) = ReadImageInputSize(rec30, defaultWidth: 256, defaultHeight: 24);

                    _layoutSession = layout;
                    _rec100Session = rec100;
                    _rec50Session = rec50;
                    _rec30Session = rec30;
                    _charset = charset;
                    _loadedModelDirectory = modelDirectory;
                }
                catch
                {
                    rec30?.Dispose();
                    rec50?.Dispose();
                    rec100?.Dispose();
                    layout.Dispose();
                    throw;
                }
            }
            catch (Exception ex) when (ex is not WindowsPlatformException)
            {
                throw new WindowsPlatformException(
                    ErrorCodes.OcrInferenceFailed,
                    $"Failed to initialize NDLOCR-Lite ONNX Runtime sessions from '{modelDirectory}'.",
                    ex);
            }
        }
    }

    private static (int Width, int Height) ReadImageInputSize(InferenceSession session, int defaultWidth, int defaultHeight)
    {
        var metadata = session.InputMetadata.FirstOrDefault().Value;
        if (metadata is null || metadata.Dimensions.Length < 4)
            return (defaultWidth, defaultHeight);

        var height = metadata.Dimensions[2] > 0 ? metadata.Dimensions[2] : defaultHeight;
        var width = metadata.Dimensions[3] > 0 ? metadata.Dimensions[3] : defaultWidth;
        return (width, height);
    }

    private void DisposeSessions()
    {
        _layoutSession?.Dispose();
        _layoutSession = null;
        _rec100Session?.Dispose();
        _rec100Session = null;
        _rec50Session?.Dispose();
        _rec50Session = null;
        _rec30Session?.Dispose();
        _rec30Session = null;
        _charset = null;
        _loadedModelDirectory = null;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            _frameCache.Clear();
            DisposeSessions();
        }
    }
}
