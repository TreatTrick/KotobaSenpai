using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Text;
using KotobaSenpai.Core.Logging;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace KotobaSenpai.Platform.Windows.Ocr.MeikiOcr;

/// <summary>One character (one Unicode scalar value) decoded from the PP-OCRv5 CTC output, with its step probability.</summary>
internal readonly record struct PpOcrV5Char(string Text, float Conf);

/// <summary>Result of one PP-OCRv5 line recognition.</summary>
internal sealed record PpOcrV5LineResult(string Text, IReadOnlyList<PpOcrV5Char> Chars, float MeanConfidence);

/// <summary>
/// Optional whole-line sequence recognizer used as a fallback for lines meikiocr is unsure about. It loads
/// <c>ppocrv5_mobile_rec.onnx</c> plus its <c>ppocrv5_dict.txt</c> character table from the resolved model directory. The
/// assets are optional: a missing or unusable model only logs a notice and disables the fallback, never failing the
/// Meiki pipeline or a model-less CI run.
/// </summary>
internal sealed class PpOcrV5LineRecognizer : IDisposable
{
    internal const string ModelFileName = "ppocrv5_mobile_rec.onnx";
    internal const string DictionaryFileName = "ppocrv5_dict.txt";
    internal const int InputHeight = 48;
    internal const int MinimumInputWidth = 48;
    internal const int MaximumInputWidth = 1920;
    internal const int InputWidthStep = 32;

    /// <summary>A line at or above both thresholds is confident and never sent to the fallback.</summary>
    internal const float FallbackMeanThreshold = 0.85f;

    /// <summary>Per-character confidence below which a line is still considered uncertain after the enhancement retry.</summary>
    internal const float FallbackMinThreshold = 0.72f;

    /// <summary>Minimum fallback mean confidence accepted from PP-OCRv5.</summary>
    internal const float MinimumAcceptedMeanConfidence = 0.75f;

    /// <summary>Mean-confidence advantage PP-OCRv5 must show over meikiocr (unless meiki's minimum is very low).</summary>
    internal const float ConfidenceMargin = 0.03f;

    /// <summary>Meiki minimum confidence below which a merely comparable fallback result is still accepted.</summary>
    internal const float LowMinimumConfidence = 0.65f;

    /// <summary>Lower bound of the accepted length ratio for lines with at least three characters.</summary>
    internal const float MinimumLengthRatio = 0.5f;

    /// <summary>Upper bound of the accepted length ratio for lines with at least three characters.</summary>
    internal const float MaximumLengthRatio = 1.8f;

    /// <summary>Line length from which the length-drift guard applies.</summary>
    internal const int LengthCheckCharacterCount = 3;

    /// <summary>Maximum number of fallback lines per frame (latency guard).</summary>
    internal const int MaxFallbackLinesPerFrame = 6;

    private readonly InferenceSession _session;
    private readonly string[] _dictionary;
    private readonly ILogger? _logger;
    private bool _disabled;

    private PpOcrV5LineRecognizer(InferenceSession session, string[] dictionary, string modelDirectory, ILogger? logger)
    {
        _session = session;
        _dictionary = dictionary;
        ModelDirectory = modelDirectory;
        _logger = logger;
    }

    internal string ModelDirectory { get; }

    /// <summary>
    /// Opens the optional fallback model from a dynamic directory resolver, or returns <c>null</c> when absent or unusable.
    /// </summary>
    internal static PpOcrV5LineRecognizer? TryOpen(Func<string?> modelDirectoryResolver, ILogger? logger)
    {
        ArgumentNullException.ThrowIfNull(modelDirectoryResolver);
        var resolved = modelDirectoryResolver();
        return string.IsNullOrWhiteSpace(resolved) ? null : TryOpen(resolved, logger);
    }

    /// <summary>
    /// Opens the optional fallback model, or returns <c>null</c> after logging when the assets are absent or unusable.
    /// Never throws for a missing optional asset.
    /// </summary>
    internal static PpOcrV5LineRecognizer? TryOpen(string modelDirectory, ILogger? logger)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modelDirectory);
        var modelPath = Path.Combine(modelDirectory, ModelFileName);
        var dictionaryPath = Path.Combine(modelDirectory, DictionaryFileName);
        if (!File.Exists(modelPath) || !File.Exists(dictionaryPath))
        {
            logger?.LogInformation(
                "PP-OCRv5 fallback disabled: optional assets are absent in '{0}' (expected {1} and {2}).",
                modelDirectory,
                ModelFileName,
                DictionaryFileName);
            return null;
        }

        InferenceSession? session = null;
        try
        {
            var dictionary = LoadDictionary(dictionaryPath);
            if (dictionary.Length == 0)
            {
                logger?.LogWarning("PP-OCRv5 fallback disabled: the character dictionary '{0}' is empty.", dictionaryPath);
                return null;
            }

            using var options = MeikiOcrInferenceSession.CreateSessionOptions();
            session = new InferenceSession(modelPath, options);
            var recognizer = new PpOcrV5LineRecognizer(session, dictionary, Path.GetFullPath(modelDirectory), logger);
            logger?.LogInformation(
                "PP-OCRv5 fallback enabled from '{0}' ({1} dictionary entries).",
                modelDirectory,
                dictionary.Length);
            return recognizer;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            session?.Dispose();
            logger?.LogWarning("PP-OCRv5 fallback disabled: failed to load the optional assets ({0}).", exception.Message);
            return null;
        }
    }

    /// <summary>Recognizes one line crop, or returns <c>null</c> when the fallback is disabled or inference failed.</summary>
    internal PpOcrV5LineResult? Recognize(
        Bitmap frame,
        MeikiBox lineBox,
        RunOptions options,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(frame);
        if (_disabled)
            return null;

        try
        {
            var tensor = CreateInputTensor(frame, lineBox, cancellationToken);
            var inputNames = _session.InputNames.ToArray();
            using var outputs = _session.Run(
                [NamedOnnxValue.CreateFromTensor(inputNames[0], tensor)],
                _session.OutputNames,
                options);
            if (outputs.Count == 0)
                return null;

            var output = outputs[0].AsTensor<float>();
            var dimensions = output.Dimensions;
            int timeSteps, classes;
            if (dimensions.Length == 3)
            {
                timeSteps = dimensions[1];
                classes = dimensions[2];
            }
            else if (dimensions.Length == 2)
            {
                timeSteps = dimensions[0];
                classes = dimensions[1];
            }
            else
            {
                Disable("the CTC output rank is not 2 or 3");
                return null;
            }

            if (timeSteps <= 0 || classes <= 1)
                return null;

            return DecodeCtc(output.ToArray(), timeSteps, classes, _dictionary);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (OnnxRuntimeException) when (cancellationToken.IsCancellationRequested)
        {
            // A run terminated through RunOptions.Terminate (automatic recognition preempted by a new frame) surfaces as
            // OnnxRuntimeException. Rethrowing keeps OnnxRunCancellation's OperationCanceledException contract and stops
            // this catch from permanently disabling the optional fallback for the rest of the process lifetime.
            throw;
        }
        catch (Exception exception)
        {
            // A malformed optional model must never break the main OCR path: disable the fallback and keep going.
            Disable(exception.Message);
            return null;
        }
    }

    /// <summary>
    /// Builds the <c>[1, 3, 48, W]</c> input tensor for one line crop: the crop is scaled to height 48 with its aspect
    /// ratio preserved (a narrow crop is never stretched wider), padded on the right with neutral pixels to at least
    /// <see cref="MinimumInputWidth"/> and to a multiple of <see cref="InputWidthStep"/>, and every pixel is normalized as
    /// <c>(value / 255 - 0.5) / 0.5</c> — that is <c>[-1, 1]</c> — in BGR channel order.
    /// </summary>
    internal static DenseTensor<float> CreateInputTensor(Bitmap frame, MeikiBox lineBox, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(frame);
        var rect = Rectangle.Intersect(
            new Rectangle(0, 0, frame.Width, frame.Height),
            new Rectangle(lineBox.X1, lineBox.Y1, lineBox.X2 - lineBox.X1, lineBox.Y2 - lineBox.Y1));
        if (rect.Width <= 0 || rect.Height <= 0)
            throw new ArgumentException("The line crop box must intersect the frame.", nameof(lineBox));

        var scale = (float)InputHeight / rect.Height;
        var contentWidth = Math.Clamp((int)Math.Round(rect.Width * scale), 1, MaximumInputWidth);
        var paddedWidth = Math.Clamp(RoundUpToStep(contentWidth), MinimumInputWidth, MaximumInputWidth);

        cancellationToken.ThrowIfCancellationRequested();
        using var crop = frame.Clone(rect, PixelFormat.Format32bppArgb);
        using var resized = OcrBitmap.Resize(crop, contentWidth, InputHeight);
        var pixels = OcrBitmap.CopyPixels(resized);

        var tensor = new DenseTensor<float>(new[] { 1, 3, InputHeight, paddedWidth });
        for (var y = 0; y < InputHeight; y++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (var x = 0; x < contentWidth; x++)
            {
                var offset = (y * contentWidth + x) * 4;
                tensor[0, 0, y, x] = pixels[offset] / 127.5f - 1f; // B
                tensor[0, 1, y, x] = pixels[offset + 1] / 127.5f - 1f; // G
                tensor[0, 2, y, x] = pixels[offset + 2] / 127.5f - 1f; // R
            }
        }

        return tensor;
    }

    /// <summary>
    /// Greedy CTC decode of a <c>[T, V]</c> buffer. The buffer is inspected once to tell probabilities from logits
    /// (first frame non-negative and summing to about 1), softmax is applied when needed, consecutive repeats are
    /// collapsed, class 0 is treated as the blank, and indices map through <paramref name="dictionary"/>. A trailing
    /// space class is honored when the vocabulary is <c>dictionary.Length + 2</c> wide.
    /// </summary>
    internal static PpOcrV5LineResult DecodeCtc(
        ReadOnlySpan<float> output,
        int timeSteps,
        int classes,
        IReadOnlyList<string> dictionary)
    {
        ArgumentNullException.ThrowIfNull(dictionary);
        if (timeSteps <= 0 || classes <= 1 || output.Length < timeSteps * classes)
            return new PpOcrV5LineResult(string.Empty, Array.Empty<PpOcrV5Char>(), 0f);

        var useSoftmax = !LooksLikeProbabilities(output, classes);
        var probabilities = new float[classes];
        var characters = new List<PpOcrV5Char>();
        var previousIndex = -1;

        for (var step = 0; step < timeSteps; step++)
        {
            var row = output.Slice(step * classes, classes);
            ReadOnlySpan<float> scores = row;
            if (useSoftmax)
            {
                ApplySoftmax(row, probabilities);
                scores = probabilities;
            }

            var bestIndex = 0;
            var bestScore = scores[0];
            for (var index = 1; index < classes; index++)
            {
                if (scores[index] > bestScore)
                {
                    bestScore = scores[index];
                    bestIndex = index;
                }
            }

            if (bestIndex == previousIndex)
                continue; // CTC collapse of a repeated index.
            previousIndex = bestIndex;
            if (bestIndex == 0)
                continue; // CTC blank.

            AppendCharacter(characters, bestIndex, bestScore, dictionary, classes);
        }

        if (characters.Count == 0)
            return new PpOcrV5LineResult(string.Empty, Array.Empty<PpOcrV5Char>(), 0f);

        var sum = 0f;
        foreach (var character in characters)
            sum += character.Conf;

        return new PpOcrV5LineResult(
            string.Concat(characters.Select(character => character.Text)),
            characters.ToArray(),
            sum / characters.Count);
    }

    /// <summary>True when a line is still below the high-confidence target and may use the fallback.</summary>
    internal static bool NeedsFallback(MeikiLine line)
    {
        ArgumentNullException.ThrowIfNull(line);
        if (line.Chars.Count == 0)
            return false;

        var (mean, min) = MeikiLineEnhancementRetry.ComputeLineConfidence(line.Chars);
        return min < FallbackMinThreshold || mean < FallbackMeanThreshold;
    }

    /// <summary>
    /// Acceptance gates that keep an over-confident sequence model from replacing usable Meiki text: the fallback must be
    /// confident, must actually beat meikiocr (confidence margin or a very low Meiki minimum), and must not drift in
    /// length.
    /// </summary>
    internal static bool AcceptsFallback(MeikiLine meikiLine, PpOcrV5LineResult candidate)
    {
        ArgumentNullException.ThrowIfNull(meikiLine);
        ArgumentNullException.ThrowIfNull(candidate);
        if (candidate.Chars.Count == 0 || candidate.Text.Length == 0)
            return false;
        if (candidate.MeanConfidence < MinimumAcceptedMeanConfidence)
            return false;

        var (meikiMean, meikiMin) = MeikiLineEnhancementRetry.ComputeLineConfidence(meikiLine.Chars);
        if (candidate.MeanConfidence <= meikiMean + ConfidenceMargin && meikiMin >= LowMinimumConfidence)
            return false;

        if (meikiLine.Chars.Count >= LengthCheckCharacterCount)
        {
            var ratio = candidate.Chars.Count / (float)meikiLine.Chars.Count;
            if (ratio < MinimumLengthRatio || ratio > MaximumLengthRatio)
                return false;
        }

        return true;
    }

    /// <summary>Indices of the least confident uncertain lines, lowest mean confidence first, capped per frame.</summary>
    internal static IReadOnlyList<int> SelectFallbackLineIndices(IReadOnlyList<MeikiLine> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);

        var candidates = new List<(int Index, float Mean)>();
        for (var index = 0; index < lines.Count; index++)
        {
            if (!NeedsFallback(lines[index]))
                continue;

            var (mean, _) = MeikiLineEnhancementRetry.ComputeLineConfidence(lines[index].Chars);
            candidates.Add((index, mean));
        }

        return candidates
            .OrderBy(candidate => candidate.Mean)
            .ThenBy(candidate => candidate.Index)
            .Take(MaxFallbackLinesPerFrame)
            .Select(candidate => candidate.Index)
            .ToArray();
    }

    /// <summary>
    /// Drops whitespace from a fallback result. The sequence model often emits spaces around punctuation, but Meiki
    /// character boxes never carry whitespace downstream (the word recognizer filters it). Keeping them would inflate the
    /// length gate and add bogus slots to the box alignment.
    /// </summary>
    internal static PpOcrV5LineResult WithoutWhitespace(PpOcrV5LineResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var kept = new List<PpOcrV5Char>(result.Chars.Count);
        foreach (var character in result.Chars)
        {
            if (!string.IsNullOrWhiteSpace(character.Text))
                kept.Add(character);
        }

        if (kept.Count == result.Chars.Count)
            return result;

        var sum = 0f;
        foreach (var character in kept)
            sum += character.Conf;
        return new PpOcrV5LineResult(
            string.Concat(kept.Select(character => character.Text)),
            kept.ToArray(),
            kept.Count == 0 ? 0f : sum / kept.Count);
    }

    public void Dispose() => _session.Dispose();

    private static void AppendCharacter(
        List<PpOcrV5Char> characters,
        int index,
        float confidence,
        IReadOnlyList<string> dictionary,
        int classes)
    {
        var dictionaryIndex = index - 1;
        if (dictionaryIndex >= 0 && dictionaryIndex < dictionary.Count)
        {
            var entry = dictionary[dictionaryIndex];
            if (entry.Length == 0)
                return;

            // Emit one PpOcrV5Char per valid Unicode scalar value (preserving BMP and non-BMP CJK extension kanji)
            // while skipping any lone/malformed UTF-16 surrogates.
            var remaining = entry.AsSpan();
            while (!remaining.IsEmpty)
            {
                var status = Rune.DecodeFromUtf16(remaining, out var rune, out var consumed);
                if (status == System.Buffers.OperationStatus.Done)
                    characters.Add(new PpOcrV5Char(rune.ToString(), confidence));
                remaining = remaining[Math.Max(1, consumed)..];
            }
            return;
        }

        // Some conversions append one extra trailing space class after the dictionary entries.
        if (classes == dictionary.Count + 2 && index == dictionary.Count + 1)
            characters.Add(new PpOcrV5Char(" ", confidence));
    }

    private static bool LooksLikeProbabilities(ReadOnlySpan<float> output, int classes)
    {
        var sum = 0f;
        for (var index = 0; index < classes; index++)
        {
            var value = output[index];
            if (value < 0f || value > 1.0001f)
                return false;
            sum += value;
        }

        return sum >= 0.9f && sum <= 1.1f;
    }

    private static void ApplySoftmax(ReadOnlySpan<float> logits, Span<float> destination)
    {
        var max = float.MinValue;
        foreach (var value in logits)
        {
            if (value > max)
                max = value;
        }

        var sum = 0d;
        for (var index = 0; index < logits.Length; index++)
        {
            var exponent = Math.Exp(logits[index] - max);
            destination[index] = (float)exponent;
            sum += exponent;
        }

        if (sum <= 0d)
        {
            destination.Clear();
            return;
        }

        for (var index = 0; index < destination.Length; index++)
            destination[index] /= (float)sum;
    }

    private static int RoundUpToStep(int width)
        => (width + InputWidthStep - 1) / InputWidthStep * InputWidthStep;

    private static string[] LoadDictionary(string path)
    {
        var lines = File.ReadAllLines(path, Encoding.UTF8);
        var entries = new List<string>(lines.Length);
        foreach (var line in lines)
            entries.Add(line.TrimEnd('\r', '\n'));

        // Only trailing blank entries are dropped so the remaining indices stay aligned with the model vocabulary.
        while (entries.Count > 0 && entries[^1].Length == 0)
            entries.RemoveAt(entries.Count - 1);

        return entries.ToArray();
    }

    private void Disable(string reason)
    {
        if (_disabled)
            return;

        _disabled = true;
        _logger?.LogWarning("PP-OCRv5 fallback disabled after an inference failure: {0}", reason);
    }
}
