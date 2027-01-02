using System.Text;
using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.Ocr;
using KotobaSenpai.Core.TargetWindow;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace KotobaSenpai.Platform.Windows.Ocr.NdlocrLite;

internal readonly record struct NdlocrLiteDetection(
    int ClassIndex,
    float Confidence,
    int X1,
    int Y1,
    int X2,
    int Y2,
    float PredictedCharCount = 0f);

internal readonly record struct NdlocrLiteRecognitionResult(
    string Text,
    float MeanConfidence,
    int RawCharacterCount);

/// <summary>
/// Decodes NDLOCR-Lite v2 DEIMv2 detections and PARSeq outputs into reading-ordered <see cref="OcrLine"/>s,
/// strictly matching upstream <c>src/deim.py</c>, <c>src/parseq.py</c>, and <c>src/config/ndl.yaml</c>.
/// </summary>
internal static class NdlocrLitePostprocessor
{
    public const float DefaultConfidenceThreshold = 0.25f;
    public const float DefaultOverlapThreshold = 0.9f;
    public const float CrossClassLineContainmentThreshold = 0.80f;
    public const float CrossClassLineDuplicateIouThreshold = 0.5f;
    public const int LongLineSplitCharacterThreshold = 98;
    private const int TextBlockClassIndex = 0;
    private const int MainTextLineClassIndex = 1;

    // Text-line class indices from upstream src/config/ndl.yaml:
    // 1=line_main, 2=line_caption, 3=line_ad, 4=line_note, 5=line_note_tochu, 16=line_title.
    // Non-line classes (including block_rubi=10, block_fig=6, block_table=15) are excluded.
    private static readonly HashSet<int> TextLineClasses = [1, 2, 3, 4, 5, 16];

    public static IReadOnlyList<NdlocrLiteDetection> ParseDetections(
        IReadOnlyList<NamedOnnxValue> outputs,
        int maxWh,
        int inputWidth,
        int inputHeight,
        int frameWidth,
        int frameHeight,
        float confidenceThreshold = DefaultConfidenceThreshold,
        float overlapThreshold = DefaultOverlapThreshold)
    {
        ArgumentNullException.ThrowIfNull(outputs);
        if (outputs.Count < 3)
            throw new InvalidOperationException($"Expected at least 3 DEIMv2 outputs, received {outputs.Count}.");

        var labels = ReadLabels(outputs[0]);
        var boxesTensor = outputs[1].AsTensor<float>();
        var scores = ReadScores(outputs[2]);
        var charCounts = outputs.Count >= 4 ? ReadScores(outputs[3]) : null;

        var count = Math.Min(labels.Length, scores.Length);
        var scaleX = maxWh / (float)inputWidth;
        var scaleY = maxWh / (float)inputHeight;
        var boxDims = boxesTensor.Dimensions;
        var isBatched3D = boxDims.Length == 3;
        var boxCount = isBatched3D ? boxDims[1] : boxDims[0];
        count = Math.Min(count, boxCount);

        var raw = new List<NdlocrLiteDetection>();
        for (var i = 0; i < count; i++)
        {
            var score = scores[i];
            if (score <= confidenceThreshold)
                continue;

            var classIndex = labels[i] - 1;
            if (classIndex < 0)
                continue;
            var rawX1 = isBatched3D ? boxesTensor[0, i, 0] : boxesTensor[i, 0];
            var rawY1 = isBatched3D ? boxesTensor[0, i, 1] : boxesTensor[i, 1];
            var rawX2 = isBatched3D ? boxesTensor[0, i, 2] : boxesTensor[i, 2];
            var rawY2 = isBatched3D ? boxesTensor[0, i, 3] : boxesTensor[i, 3];

            var x1 = Math.Clamp((int)(rawX1 * scaleX), 0, frameWidth);
            var y1 = Math.Clamp((int)(rawY1 * scaleY), 0, frameHeight);
            var x2 = Math.Clamp((int)(rawX2 * scaleX), 0, frameWidth);
            var y2 = Math.Clamp((int)(rawY2 * scaleY), 0, frameHeight);
            if (x2 <= x1 || y2 <= y1)
                continue;

            var predictedChars = charCounts is not null && i < charCounts.Length ? charCounts[i] : 0f;
            raw.Add(new NdlocrLiteDetection(classIndex, score, x1, y1, x2, y2, predictedChars));
        }

        var suppressed = SuppressOverlappingRegions(raw, overlapThreshold);
        var textLines = suppressed.Where(d => TextLineClasses.Contains(d.ClassIndex)).ToArray();
        if (textLines.Length > 0)
            return textLines;

        return suppressed.Where(d => d.ClassIndex == TextBlockClassIndex).ToArray();
    }

    public static NdlocrLiteRecognitionResult DecodeRecognitionOutput(
        Tensor<float> logits,
        IReadOnlyList<string> charset)
    {
        ArgumentNullException.ThrowIfNull(logits);
        ArgumentNullException.ThrowIfNull(charset);

        var dims = logits.Dimensions;
        if (dims.Length != 3)
            throw new InvalidOperationException($"Expected 3D PARSeq output [1, seqLen, vocabSize], got rank {dims.Length}.");

        var seqLen = dims[1];
        var vocabSize = dims[2];
        var builder = new StringBuilder(seqLen);
        var confidenceSum = 0d;
        var rawCount = 0;

        for (var step = 0; step < seqLen; step++)
        {
            var maxIndex = 0;
            var maxValue = logits[0, step, 0];
            for (var v = 1; v < vocabSize; v++)
            {
                var value = logits[0, step, v];
                if (value > maxValue)
                {
                    maxValue = value;
                    maxIndex = v;
                }
            }

            if (maxIndex == 0)
                break;

            rawCount++;
            var charIndex = maxIndex - 1;
            if (charIndex < 0 || charIndex >= charset.Count)
                continue;

            builder.Append(charset[charIndex]);
            confidenceSum += ComputeStepProbability(logits, step, vocabSize, maxValue);
        }

        var text = RemoveAsciiSpacesAroundJapanesePunctuation(builder.ToString());
        var meanConfidence = rawCount > 0 ? Math.Clamp((float)(confidenceSum / rawCount), 0f, 1f) : 0f;
        return new NdlocrLiteRecognitionResult(text, meanConfidence, rawCount);
    }

    public static OcrLine? BuildOcrLine(
        string text,
        float confidence,
        int boxX1,
        int boxY1,
        int boxX2,
        int boxY2,
        int frameWidth,
        int frameHeight,
        int offsetX = 0,
        int offsetY = 0,
        CapturedFrame? frame = null)
    {
        if (string.IsNullOrEmpty(text) || frameWidth <= 0 || frameHeight <= 0)
            return null;

        var boxWidth = boxX2 - boxX1;
        var boxHeight = boxY2 - boxY1;
        if (boxWidth <= 0 || boxHeight <= 0)
            return null;

        var orientation = boxHeight > boxWidth ? TextOrientation.Vertical : TextOrientation.Horizontal;
        var lineBounds = new ScreenRect(boxX1, boxY1, boxWidth, boxHeight);

        var runes = new List<Rune>(text.Length);
        foreach (var rune in text.EnumerateRunes())
            runes.Add(rune);
        if (runes.Count == 0)
            return null;

        var alignedRects = NdlocrLiteCharacterBoxAligner.Align(frame, lineBounds, runes, orientation);
        if (alignedRects.Length != runes.Count)
            return null;

        var clampedConfidence = Math.Clamp(confidence, 0f, 1f);
        var words = new List<OcrWord>(runes.Count);
        for (var i = 0; i < runes.Count; i++)
        {
            var token = runes[i].ToString();
            if (string.IsNullOrWhiteSpace(token) || token == "\0" || char.IsControl(token[0]))
                continue;

            var clampedRect = ClampToFrame(alignedRects[i], frameWidth, frameHeight, offsetX, offsetY);
            if (clampedRect is null)
                continue;

            words.Add(new OcrWord(token, clampedRect.Value, clampedConfidence));
        }

        return words.Count == 0 ? null : new OcrLine(words, orientation);
    }

    private static ScreenRect? ClampToFrame(ScreenRect localRect, int frameWidth, int frameHeight, int offsetX, int offsetY)
    {
        var x1 = Math.Max(0, localRect.X + offsetX);
        var y1 = Math.Max(0, localRect.Y + offsetY);
        var x2 = Math.Min(frameWidth, localRect.Right + offsetX);
        var y2 = Math.Min(frameHeight, localRect.Bottom + offsetY);
        if (x2 <= x1 || y2 <= y1)
            return null;

        return new ScreenRect(x1, y1, x2 - x1, y2 - y1);
    }

    private static string RemoveAsciiSpacesAroundJapanesePunctuation(string text)
        => text
            .Replace(" 、", "、", StringComparison.Ordinal)
            .Replace("、 ", "、", StringComparison.Ordinal)
            .Replace(" 。", "。", StringComparison.Ordinal)
            .Replace("。 ", "。", StringComparison.Ordinal);

    private static float ComputeStepProbability(Tensor<float> logits, int step, int vocabSize, float maxValue)
    {
        // PARSeq exports typically emit probabilities directly; fall back to softmax only if outside [0, 1].
        if (maxValue >= 0f && maxValue <= 1f)
        {
            var sum = 0d;
            var allNonNegative = true;
            for (var v = 0; v < vocabSize; v++)
            {
                var value = logits[0, step, v];
                if (value < -1e-4f)
                {
                    allNonNegative = false;
                    break;
                }
                sum += value;
            }

            if (allNonNegative && sum > 0.98 && sum < 1.02)
                return Math.Clamp(maxValue, 0f, 1f);
        }

        var expSum = 0d;
        for (var v = 0; v < vocabSize; v++)
            expSum += Math.Exp(logits[0, step, v] - maxValue);

        return expSum > 0 ? Math.Clamp((float)(1.0 / expSum), 0f, 1f) : 0f;
    }

    private static List<NdlocrLiteDetection> SuppressOverlappingRegions(
        List<NdlocrLiteDetection> detections,
        float overlapThreshold)
    {
        if (overlapThreshold <= 0f || detections.Count <= 1)
            return detections;

        var areas = detections
            .Select(d => (long)Math.Max(0, d.X2 - d.X1) * Math.Max(0, d.Y2 - d.Y1))
            .ToArray();
        var sortedIndices = Enumerable.Range(0, detections.Count)
            .OrderByDescending(i => areas[i])
            .ThenByDescending(i => detections[i].ClassIndex == MainTextLineClassIndex)
            .ThenByDescending(i => detections[i].Confidence)
            .ToArray();

        var keptLines = new List<int>();
        var keptByClass = new Dictionary<int, List<int>>();
        var suppressed = new bool[detections.Count];

        foreach (var index in sortedIndices)
        {
            var area = areas[index];
            if (area <= 0)
            {
                suppressed[index] = true;
                continue;
            }

            var current = detections[index];
            var isLine = TextLineClasses.Contains(current.ClassIndex);
            // Suppress duplicate detections across text-line classes (e.g., DEIMv2 emitting both line_main and
            // line_title for the same column) while keeping text blocks independent from lines.
            List<int> kept;
            if (isLine)
            {
                kept = keptLines;
            }
            else if (keptByClass.TryGetValue(current.ClassIndex, out var existing))
            {
                kept = existing;
            }
            else
            {
                kept = [];
                keptByClass[current.ClassIndex] = kept;
            }

            var isSuppressed = false;
            foreach (var otherIndex in kept)
            {
                var other = detections[otherIndex];
                var ix = Math.Max(0, Math.Min(current.X2, other.X2) - Math.Max(current.X1, other.X1));
                var iy = Math.Max(0, Math.Min(current.Y2, other.Y2) - Math.Max(current.Y1, other.Y1));
                var intersection = (long)ix * iy;
                if (intersection <= 0)
                    continue;

                if (other.ClassIndex == current.ClassIndex
                    && areas[otherIndex] >= area
                    && intersection / (double)area >= overlapThreshold)
                {
                    isSuppressed = true;
                    break;
                }

                if (isLine && other.ClassIndex != current.ClassIndex)
                {
                    if (areas[otherIndex] >= area && intersection / (double)area >= CrossClassLineContainmentThreshold)
                    {
                        isSuppressed = true;
                        break;
                    }

                    var union = area + areas[otherIndex] - intersection;
                    if (union > 0 && intersection / (double)union >= CrossClassLineDuplicateIouThreshold)
                    {
                        isSuppressed = true;
                        break;
                    }
                }
            }

            if (isSuppressed)
                suppressed[index] = true;
            else
                kept.Add(index);
        }

        var result = new List<NdlocrLiteDetection>(detections.Count);
        for (var i = 0; i < detections.Count; i++)
        {
            if (!suppressed[i])
                result.Add(detections[i]);
        }
        return result;
    }

    private static int[] ReadLabels(NamedOnnxValue value)
    {
        if (value.Value is Tensor<long> longTensor)
            return longTensor.Select(v => (int)v).ToArray();
        if (value.Value is Tensor<int> intTensor)
            return intTensor.ToArray();
        if (value.Value is Tensor<float> floatTensor)
            return floatTensor.Select(v => (int)MathF.Round(v)).ToArray();
        if (value.Value is Tensor<double> doubleTensor)
            return doubleTensor.Select(v => (int)Math.Round(v)).ToArray();
        throw new InvalidOperationException($"Unsupported DEIMv2 labels tensor type: {value.Value?.GetType().Name ?? "null"}.");
    }

    private static float[] ReadScores(NamedOnnxValue value)
    {
        if (value.Value is Tensor<float> floatTensor)
            return floatTensor.ToArray();
        if (value.Value is Tensor<long> longTensor)
            return longTensor.Select(v => (float)v).ToArray();
        if (value.Value is Tensor<int> intTensor)
            return intTensor.Select(v => (float)v).ToArray();
        if (value.Value is Tensor<double> doubleTensor)
            return doubleTensor.Select(v => (float)v).ToArray();
        throw new InvalidOperationException($"Unsupported DEIMv2 numeric tensor type: {value.Value?.GetType().Name ?? "null"}.");
    }
}
