using System.Drawing;
using KotobaSenpai.Core.Logging;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace KotobaSenpai.Platform.Windows.Ocr.MeikiOcr;

/// <summary>
/// C# port of the meikiocr local ONNX engine. A faithful reproduction of rtr46/meikiocr's <c>meikiocr/ocr.py</c>
/// (Apache-2.0): text detection → horizontal recognition → per-character NMS → punctuation factor → swapped-pair fixes.
/// Phase one only handles horizontal text (boxes with width &gt;= height); vertical text is a later change. The focus is
/// fidelity; horizontal recognition crops also include limited left context to recover clipped leading strokes.
/// <para>
/// On top of the port the engine adds three local accuracy stages: two-stage high-resolution cluster re-detection for
/// large frames, a pixel-enhancement retry for uncertain lines, and an optional PP-OCRv5 sequence fallback whose text is
/// mapped back onto the meikiocr character boxes.
/// </para>
/// <para>
/// This type is the orchestrator only: tensor preparation lives in <see cref="MeikiOcrPreprocessor"/>, model ownership
/// and inference in <see cref="MeikiOcrInferenceSession"/>, and decoding in <see cref="MeikiOcrResultDecoder"/>.
/// </para>
/// </summary>
public sealed class MeikiOcrEngine : IDisposable
{
    private readonly MeikiOcrInferenceSession _session;
    private readonly PpOcrV5LineRecognizer? _ppRecognizer;
    private readonly int _maxBatchSize;
    private readonly ILogger? _logger;
    private readonly object _gate = new();
    private bool _disposed;

    public MeikiOcrEngine(string modelDirectory, int maxBatchSize = 8, ILogger? logger = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modelDirectory);
        _maxBatchSize = maxBatchSize;
        _logger = logger;
        _session = MeikiOcrInferenceSession.Open(modelDirectory);
        // Optional asset: when PP-OCRv5 is absent or unusable this only logs a notice and disables the fallback path.
        _ppRecognizer = PpOcrV5LineRecognizer.TryOpen(modelDirectory, logger);
    }

    /// <summary>Result of a single-pass meikiocr run with optional vertical-routing probe.</summary>
    internal readonly record struct MeikiAutoProbeResult(bool ShouldUseVertical, IReadOnlyList<MeikiLine> Lines);

    /// <summary>Runs the meikiocr pipeline over a Bgra32 captured frame and returns horizontal text lines.</summary>
    internal IReadOnlyList<MeikiLine> RunOcr(
        ReadOnlyMemory<byte> bgra32,
        int width,
        int height,
        float detThreshold = 0.75f,
        float recThreshold = 0.2f,
        float punctConfFactor = 0.2f,
        CancellationToken cancellationToken = default)
        => RunOcrWithAutoProbe(
            bgra32,
            width,
            height,
            allowVerticalRedirect: false,
            detThreshold,
            recThreshold,
            punctConfFactor,
            cancellationToken).Lines;

    /// <summary>
    /// Detects text boxes once and either redirects to vertical OCR (when <paramref name="allowVerticalRedirect"/> is
    /// enabled and vertical text dominates or no horizontal text is present) or continues recognition using the
    /// already-detected horizontal boxes with zero extra detection overhead.
    /// </summary>
    internal MeikiAutoProbeResult RunOcrWithAutoProbe(
        ReadOnlyMemory<byte> bgra32,
        int width,
        int height,
        bool allowVerticalRedirect,
        float detThreshold = 0.75f,
        float recThreshold = 0.2f,
        float punctConfFactor = 0.2f,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return OnnxRunCancellation.Execute(cancellationToken, options =>
            {
                using var image = OcrBitmap.FromBgra(bgra32, width, height);
                IReadOnlyList<MeikiBox> boxes = _session.Detect(image, detThreshold, options, cancellationToken);
                _logger?.LogInformation("MeikiOcr: frame {0}x{1}, detected {2} text boxes", width, height, boxes.Count);
                if (boxes.Count == 0)
                    return new MeikiAutoProbeResult(allowVerticalRedirect, Array.Empty<MeikiLine>());

                var horizontal = SelectHorizontalBoxes(boxes);
                var vertical = allowVerticalRedirect ? SelectVerticalBoxes(boxes) : [];
                _logger?.LogInformation(
                    allowVerticalRedirect
                        ? "MeikiOcr: {0} horizontal, {1} vertical (auto-probed)"
                        : "MeikiOcr: {0} horizontal, {1} vertical (skipped)",
                    horizontal.Count,
                    allowVerticalRedirect ? vertical.Count : boxes.Count - horizontal.Count);

                List<int> presentHorizontal;
                var refinedApplied = false;
                if (allowVerticalRedirect)
                {
                    presentHorizontal = MeikiTextPresenceGate.FilterBoxes(
                        bgra32.Span, width, height, boxes, horizontal, out var rejectedByPresence);
                    if (rejectedByPresence > 0)
                        _logger?.LogInformation("MeikiOcr: text-presence gate rejected {0}/{1} horizontal boxes", rejectedByPresence, horizontal.Count);

                    var presentVertical = MeikiTextPresenceGate.FilterBoxes(
                        bgra32.Span, width, height, boxes, vertical, out var rejectedVertical);
                    if (rejectedVertical > 0)
                        _logger?.LogInformation("MeikiOcr: auto-probe rejected {0}/{1} vertical boxes", rejectedVertical, vertical.Count);

                    var horizontalArea = ComputeTotalArea(boxes, presentHorizontal);
                    var verticalArea = ComputeTotalArea(boxes, presentVertical);
                    var shouldUseVertical = (presentVertical.Count > 0 && (presentHorizontal.Count == 0 || verticalArea > horizontalArea))
                        || (presentHorizontal.Count == 0 && presentVertical.Count == 0);
                    if (shouldUseVertical)
                    {
                        _logger?.LogInformation(
                            "MeikiOcr: auto-probe routing to vertical OCR (hBoxes={0} hArea={1}, vBoxes={2} vArea={3})",
                            presentHorizontal.Count, horizontalArea, presentVertical.Count, verticalArea);
                        return new MeikiAutoProbeResult(true, Array.Empty<MeikiLine>());
                    }

                    // Stage 1: re-detect localized text clusters at high resolution before anything else consumes the boxes.
                    var refined = RefineLargeFrameClusters(image, boxes, horizontal, width, height, detThreshold, options, cancellationToken);
                    if (refined is not null)
                    {
                        boxes = refined.Value.Boxes;
                        horizontal = refined.Value.Horizontal;
                        refinedApplied = true;
                    }
                }
                else
                {
                    // Stage 1: re-detect localized text clusters at high resolution before running the presence gate once.
                    var refined = RefineLargeFrameClusters(image, boxes, horizontal, width, height, detThreshold, options, cancellationToken);
                    if (refined is not null)
                    {
                        boxes = refined.Value.Boxes;
                        horizontal = refined.Value.Horizontal;
                    }

                    presentHorizontal = MeikiTextPresenceGate.FilterBoxes(
                        bgra32.Span, width, height, boxes, horizontal, out var rejectedByPresence);
                    if (rejectedByPresence > 0)
                        _logger?.LogInformation("MeikiOcr: text-presence gate rejected {0}/{1} horizontal boxes", rejectedByPresence, horizontal.Count);
                }

                if (refinedApplied)
                {
                    presentHorizontal = MeikiTextPresenceGate.FilterBoxes(
                        bgra32.Span, width, height, boxes, horizontal, out var refinedRejected);
                    if (refinedRejected > 0)
                        _logger?.LogInformation("MeikiOcr: text-presence gate rejected {0}/{1} refined horizontal boxes", refinedRejected, horizontal.Count);
                }

                if (presentHorizontal.Count == 0)
                    return new MeikiAutoProbeResult(false, Array.Empty<MeikiLine>());

                var batch = MeikiOcrPreprocessor.CreateRecognitionBatch(image, boxes, presentHorizontal, cancellationToken);
                if (batch is null)
                    return new MeikiAutoProbeResult(false, Array.Empty<MeikiLine>());

                var labels = new List<Tensor<int>>();
                var boxesOut = new List<Tensor<float>>();
                var scores = new List<Tensor<float>>();
                for (int start = 0; start < batch.Tensors.Length; start += _maxBatchSize)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    int length = Math.Min(_maxBatchSize, batch.Tensors.Length - start);
                    var chunk = MeikiOcrPreprocessor.StackTensors(batch.Tensors.AsSpan(start, length));
                    var (chunkLabels, chunkBoxes, chunkScores) = _session.Recognize(chunk, options);
                    labels.Add(chunkLabels);
                    boxesOut.Add(chunkBoxes);
                    scores.Add(chunkScores);
                }

                var decodedLines = MeikiOcrResultDecoder.Decode(
                    labels, boxesOut, scores, batch.ValidIndices, batch.Metadata, boxes.Count,
                    recThreshold, punctConfFactor);
                var (confidentLines, rejectedLines, rejectedMalformedChars) = MeikiLineConfidenceGate.Filter(decodedLines);
                if (rejectedLines > 0 || rejectedMalformedChars > 0)
                    _logger?.LogInformation("MeikiOcr: line-confidence gate rejected {0} lines and {1} malformed chars",
                        rejectedLines, rejectedMalformedChars);

                // Stages 2 and 3 only see lines that survived the gate: pure background noise is filtered before the
                // more expensive enhancement and sequence-fallback inference runs.
                var enhancedLines = RunEnhancementRetry(image, confidentLines, recThreshold, punctConfFactor, options, cancellationToken);
                var correctedLines = RunFallbackRecognition(image, enhancedLines, options, cancellationToken);

                var (lines, removedRubyCharacters) = MeikiRubyTextFilter.RemoveRubyAnnotations(correctedLines);
                if (removedRubyCharacters > 0)
                    _logger?.LogInformation("MeikiOcr: removed {0} ruby annotation characters", removedRubyCharacters);
                _logger?.LogInformation("MeikiOcr: recognized {0} lines, {1} chars", lines.Count, lines.Sum(line => line.Chars.Count));
                // Diagnostics: print the text actually recognized on each line, to tell a misrecognized character from a mapping offset.
                foreach (var line in lines.Where(line => line.Text.Length > 0))
                    _logger?.Log(LogLevel.Trace, null, "MeikiOcr: line '{0}' ({1} chars)", line.Text, line.Chars.Count);
                cancellationToken.ThrowIfCancellationRequested();
                return new MeikiAutoProbeResult(false, lines);
            });
        }
    }

    /// <summary>
    /// Stage 1: two-stage detection for large frames. Pass-1 horizontal clusters are re-detected from the original
    /// high-resolution frame and merged back. Non-horizontal boxes are preserved so left-context protection and the
    /// recognition line count stay unchanged. Returns <c>null</c> when refinement does not apply.
    /// </summary>
    private (IReadOnlyList<MeikiBox> Boxes, List<int> Horizontal)? RefineLargeFrameClusters(
        Bitmap image,
        IReadOnlyList<MeikiBox> boxes,
        IReadOnlyList<int> horizontal,
        int width,
        int height,
        float detThreshold,
        RunOptions options,
        CancellationToken cancellationToken)
    {
        var horizontalBoxes = horizontal.Select(index => boxes[index]).ToArray();
        var clusters = MeikiClusterRefiner.SelectClusters(horizontalBoxes, width, height);
        if (clusters.Count == 0)
            return null;

        var refinements = new List<(MeikiBox Region, IReadOnlyList<MeikiBox> RefinedBoxes)>(clusters.Count);
        foreach (var cluster in clusters)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var refinedBoxes = _session.DetectRegion(image, cluster.Region, detThreshold, options, cancellationToken);
            refinements.Add((cluster.Region, refinedBoxes));
            _logger?.LogInformation(
                "MeikiOcr: cluster ({0},{1})-({2},{3}) with {4} boxes at scale {5:F2} yielded {6} pass-2 boxes",
                cluster.Region.X1, cluster.Region.Y1, cluster.Region.X2, cluster.Region.Y2,
                cluster.BoxCount, MeikiClusterRefiner.ComputeClusterScale(cluster.Region), refinedBoxes.Count);
        }

        var merged = MeikiClusterRefiner.Merge(horizontalBoxes, refinements);
        var horizontalIndices = horizontal.ToHashSet();
        var combined = new List<MeikiBox>(merged.Count + boxes.Count - horizontal.Count);
        for (var index = 0; index < boxes.Count; index++)
        {
            if (!horizontalIndices.Contains(index))
                combined.Add(boxes[index]);
        }

        combined.AddRange(merged);
        var combinedHorizontal = SelectHorizontalBoxes(combined);
        _logger?.LogInformation("MeikiOcr: cluster refinement left {0} horizontal boxes", combinedHorizontal.Count);
        return (combined, combinedHorizontal);
    }

    /// <summary>
    /// Stage 2: re-recognizes the least confident lines from contrast-enhanced and inverted crops in one extra batched
    /// pass, replacing a line only when the variant is strictly better.
    /// </summary>
    private IReadOnlyList<MeikiLine> RunEnhancementRetry(
        Bitmap image,
        IReadOnlyList<MeikiLine> lines,
        float recThreshold,
        float punctConfFactor,
        RunOptions options,
        CancellationToken cancellationToken)
    {
        var selected = MeikiLineEnhancementRetry.SelectUncertainLineIndices(lines);
        if (selected.Count == 0)
            return lines;

        var crops = MeikiLineEnhancementRetry.BuildEnhancedCrops(image, lines, selected, cancellationToken);
        if (crops.Count == 0)
            return lines;

        var replacements = new Dictionary<int, MeikiLine>();
        for (var start = 0; start < crops.Count; start += _maxBatchSize)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var length = Math.Min(_maxBatchSize, crops.Count - start);
            var tensors = new float[length][];
            for (var index = 0; index < length; index++)
                tensors[index] = crops[start + index].Tensor;

            var (labels, boxes, scores) = _session.Recognize(MeikiOcrPreprocessor.StackTensors(tensors), options);
            for (var index = 0; index < length; index++)
            {
                var crop = crops[start + index];
                var candidate = MeikiLineEnhancementRetry.DecodeCrop(
                    labels, boxes, scores, index, crop.Meta, recThreshold, punctConfFactor);
                if (candidate is null || !MeikiLineEnhancementRetry.IsAcceptable(lines[crop.LineIndex], candidate))
                    continue;

                if (replacements.TryGetValue(crop.LineIndex, out var current)
                    && MeikiLineEnhancementRetry.ComputeLineConfidence(candidate.Chars).Mean
                        <= MeikiLineEnhancementRetry.ComputeLineConfidence(current.Chars).Mean)
                    continue;

                replacements[crop.LineIndex] = candidate;
            }
        }

        if (replacements.Count == 0)
            return lines;

        _logger?.LogInformation(
            "MeikiOcr: enhancement retry replaced {0}/{1} uncertain lines", replacements.Count, selected.Count);
        var result = lines.ToArray();
        foreach (var (index, line) in replacements)
            result[index] = line;
        return result;
    }

    /// <summary>
    /// Stage 3: optional PP-OCRv5 fallback for lines that are still uncertain after the enhancement retry, with the
    /// returned sequence mapped back onto the meikiocr character boxes.
    /// </summary>
    private IReadOnlyList<MeikiLine> RunFallbackRecognition(
        Bitmap image,
        IReadOnlyList<MeikiLine> lines,
        RunOptions options,
        CancellationToken cancellationToken)
    {
        if (_ppRecognizer is null)
            return lines;

        var selected = PpOcrV5LineRecognizer.SelectFallbackLineIndices(lines);
        if (selected.Count == 0)
            return lines;

        var result = lines.ToArray();
        var applied = 0;
        foreach (var index in selected)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var original = lines[index];
            var lineBox = MeikiLineEnhancementRetry.ResolveLineCropBox(lines, index, image.Width, image.Height);
            if (lineBox.X2 <= lineBox.X1 || lineBox.Y2 <= lineBox.Y1)
                continue;

            var candidate = _ppRecognizer.Recognize(image, lineBox, options, cancellationToken);
            if (candidate is null)
                continue;

            var cleaned = PpOcrV5LineRecognizer.WithoutWhitespace(candidate);
            if (!PpOcrV5LineRecognizer.AcceptsFallback(original, cleaned))
                continue;

            var aligned = OcrCharacterBoxAligner.Align(original.Chars, cleaned.Chars, lineBox);
            if (aligned.Count == 0)
                continue;

            var corrected = new MeikiLine(string.Concat(aligned.Select(character => character.Text)), aligned);
            result[index] = corrected;
            applied++;
            _logger?.Log(LogLevel.Trace, null, "MeikiOcr: PP-OCRv5 corrected '{0}' to '{1}'", original.Text, corrected.Text);
        }

        if (applied == 0)
            return lines;

        _logger?.LogInformation(
            "MeikiOcr: PP-OCRv5 fallback corrected {0}/{1} uncertain lines", applied, selected.Count);
        return result;
    }

    /// <summary>Phase one only handles horizontal text (width &gt;= height); vertical boxes are skipped.</summary>
    private static List<int> SelectHorizontalBoxes(IReadOnlyList<MeikiBox> boxes)
    {
        var horizontal = new List<int>();
        for (int i = 0; i < boxes.Count; i++)
        {
            var box = boxes[i];
            if (box.X2 - box.X1 <= 0 || box.Y2 - box.Y1 <= 0)
                continue;
            if (box.Y2 - box.Y1 > box.X2 - box.X1)
                continue;
            horizontal.Add(i);
        }
        return horizontal;
    }

    /// <summary>Selects strongly vertical boxes (height &gt; width * 1.25) for Auto orientation routing.</summary>
    private static List<int> SelectVerticalBoxes(IReadOnlyList<MeikiBox> boxes)
    {
        var vertical = new List<int>();
        for (int i = 0; i < boxes.Count; i++)
        {
            var box = boxes[i];
            var width = box.X2 - box.X1;
            var height = box.Y2 - box.Y1;
            if (width <= 0 || height <= 0)
                continue;
            if (height > width * 1.25f)
                vertical.Add(i);
        }
        return vertical;
    }

    private static long ComputeTotalArea(IReadOnlyList<MeikiBox> boxes, IReadOnlyList<int> indices)
    {
        long total = 0;
        foreach (var index in indices)
        {
            var box = boxes[index];
            total += (long)Math.Max(0, box.X2 - box.X1) * Math.Max(0, box.Y2 - box.Y1);
        }
        return total;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _ppRecognizer?.Dispose();
            _session.Dispose();
            _disposed = true;
        }
    }
}
