using System.Drawing;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace KotobaSenpai.Platform.Windows.Ocr.MeikiOcr;

/// <summary>
/// Second recognition attempt for uncertain lines. <c>meiki.text.rec</c> reads a fixed <c>32px</c> strip, which
/// struggles with faint, semi-transparent or glowing text. For lines whose confidence stayed low, this type builds two
/// pure-managed pixel variants of the line crop (percentile contrast stretch plus a mild unsharp mask, and contrast
/// stretch plus luminance inversion), runs them as one extra recognition batch, and only accepts a variant that
/// improves confidence without losing text.
/// </summary>
internal static class MeikiLineEnhancementRetry
{
    /// <summary>Maximum number of lines re-recognized per frame (latency guard).</summary>
    internal const int MaxEnhancedLinesPerFrame = 6;

    /// <summary>A line at or above both thresholds is already confident and is never re-recognized.</summary>
    internal const float ConfidentMeanThreshold = 0.80f;

    /// <summary>Per-character confidence at or above which a line is considered confident.</summary>
    internal const float ConfidentMinThreshold = 0.65f;

    /// <summary>Required mean-confidence improvement over the first pass.</summary>
    internal const float MinimumMeanConfidenceGain = 0.05f;

    /// <summary>Fraction of the original characters a variant must retain.</summary>
    internal const float MinimumCharacterRetention = 0.60f;

    /// <summary>Unsharp-mask strength of the contrast/sharpen variant.</summary>
    internal const float UnsharpAmount = 0.6f;

    /// <summary>Lower luminance percentile of the contrast stretch.</summary>
    internal const double ContrastLowPercentile = 0.02;

    /// <summary>Upper luminance percentile of the contrast stretch.</summary>
    internal const double ContrastHighPercentile = 0.98;

    /// <summary>The two complementary enhancement variants tried for each uncertain line.</summary>
    internal enum EnhancementVariant
    {
        /// <summary>Percentile contrast stretch followed by a mild 3x3 unsharp mask.</summary>
        ContrastSharpen,

        /// <summary>Percentile contrast stretch followed by luminance inversion (<c>255 - c</c>).</summary>
        ContrastInverted,
    }

    /// <summary>One enhanced recognition input plus the line and variant it belongs to.</summary>
    internal sealed record EnhancedCrop(int LineIndex, EnhancementVariant Variant, float[] Tensor, CropMeta Meta);

    /// <summary>
    /// Returns the indices of the least confident lines worth re-recognizing, lowest mean confidence first, capped at
    /// <see cref="MaxEnhancedLinesPerFrame"/>. Lines that already meet both confident thresholds are never selected, so a
    /// fully confident frame costs no extra crops or inference.
    /// </summary>
    internal static IReadOnlyList<int> SelectUncertainLineIndices(IReadOnlyList<MeikiLine> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);

        var candidates = new List<(int Index, float Mean)>();
        for (var index = 0; index < lines.Count; index++)
        {
            var chars = lines[index].Chars;
            if (chars.Count == 0)
                continue;

            var (mean, min) = ComputeLineConfidence(chars);
            if (mean >= ConfidentMeanThreshold && min >= ConfidentMinThreshold)
                continue;

            candidates.Add((index, mean));
        }

        return candidates
            .OrderBy(candidate => candidate.Mean)
            .ThenBy(candidate => candidate.Index)
            .Take(MaxEnhancedLinesPerFrame)
            .Select(candidate => candidate.Index)
            .ToArray();
    }

    /// <summary>
    /// Builds the contrast/sharpen and contrast/inverted recognition tensors for every selected line, cropping from the
    /// original high-resolution frame so the retry sees more detail than the pass-1 box did.
    /// </summary>
    internal static IReadOnlyList<EnhancedCrop> BuildEnhancedCrops(
        Bitmap image,
        IReadOnlyList<MeikiLine> lines,
        IReadOnlyList<int> selectedIndices,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(image);
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentNullException.ThrowIfNull(selectedIndices);

        var crops = new List<EnhancedCrop>(selectedIndices.Count * 2);
        foreach (var index in selectedIndices)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (index < 0 || index >= lines.Count)
                continue;

            var box = ResolveLineCropBox(lines, index, image.Width, image.Height);
            if (box.X2 <= box.X1 || box.Y2 <= box.Y1)
                continue;

            // The pixel work runs on the full-resolution crop, before the 32px downscale: sharpening a 1-2px stroke on
            // the already-downscaled strip mostly produces ringing.
            var sharpened = MeikiOcrPreprocessor.CreateRecognitionCrop(
                image, box, cancellationToken, ApplyContrastStretchAndSharpen);
            if (sharpened.Width <= 0 || sharpened.Height <= 0)
                continue;

            crops.Add(new EnhancedCrop(
                index,
                EnhancementVariant.ContrastSharpen,
                MeikiOcrPreprocessor.CreateRecognitionTensor(sharpened, cancellationToken),
                sharpened.Meta));

            var inverted = MeikiOcrPreprocessor.CreateRecognitionCrop(
                image, box, cancellationToken, ApplyContrastStretchAndInvert);
            if (inverted.Width <= 0 || inverted.Height <= 0)
                continue;

            crops.Add(new EnhancedCrop(
                index,
                EnhancementVariant.ContrastInverted,
                MeikiOcrPreprocessor.CreateRecognitionTensor(inverted, cancellationToken),
                inverted.Meta));
        }

        return crops;
    }

    /// <summary>
    /// Crop box of one decoded line with a small, neighbor-safe left context. The other lines of the frame bound the left
    /// context, so a name box or a second column sitting immediately to the left is never pulled into the crop.
    /// </summary>
    internal static MeikiBox ResolveLineCropBox(
        IReadOnlyList<MeikiLine> lines,
        int lineIndex,
        int frameWidth,
        int frameHeight)
    {
        ArgumentNullException.ThrowIfNull(lines);
        if (lineIndex < 0 || lineIndex >= lines.Count)
            return new MeikiBox(0, 0, 0, 0);

        var neighbors = new List<MeikiBox>(lines.Count);
        for (var index = 0; index < lines.Count; index++)
        {
            if (index == lineIndex)
                continue;

            var neighbor = MeikiOcrPreprocessor.CreateCharUnionBox(lines[index].Chars, frameWidth, frameHeight);
            if (neighbor.X2 > neighbor.X1 && neighbor.Y2 > neighbor.Y1)
                neighbors.Add(neighbor);
        }

        return MeikiOcrPreprocessor.CreateLineCropBox(lines[lineIndex].Chars, frameWidth, frameHeight, neighbors);
    }

    /// <summary>
    /// Conservative replacement rule: the variant must produce text, keep at least
    /// <see cref="MinimumCharacterRetention"/> of the original characters, raise the mean confidence by
    /// <see cref="MinimumMeanConfidenceGain"/>, and not lower the minimum character confidence.
    /// </summary>
    internal static bool IsAcceptable(MeikiLine original, MeikiLine candidate)
    {
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(candidate);
        if (candidate.Chars.Count == 0 || candidate.Text.Length == 0)
            return false;

        var (originalMean, originalMin) = ComputeLineConfidence(original.Chars);
        var (candidateMean, candidateMin) = ComputeLineConfidence(candidate.Chars);
        if (candidateMean < originalMean + MinimumMeanConfidenceGain)
            return false;
        if (candidateMin < originalMin)
            return false;
        // The epsilon keeps the 60% boundary (for example 3 of 5 characters) from failing on float rounding.
        return candidate.Chars.Count >= original.Chars.Count * MinimumCharacterRetention - 1e-4f;
    }

    /// <summary>
    /// Mean and minimum confidence of a line. Punctuation is excluded, matching
    /// <see cref="MeikiLineConfidenceGate"/>, whose punctuation confidence factor would otherwise dominate the mean;
    /// punctuation-only lines fall back to all characters.
    /// </summary>
    internal static (float Mean, float Min) ComputeLineConfidence(IReadOnlyList<MeikiChar> chars)
    {
        ArgumentNullException.ThrowIfNull(chars);
        if (chars.Count == 0)
            return (0f, 0f);

        var sum = 0f;
        var min = float.MaxValue;
        var count = 0;
        var punctuationSum = 0f;
        var punctuationMin = float.MaxValue;
        var punctuationCount = 0;

        foreach (var character in chars)
        {
            if (MeikiOcrResultDecoder.IsPunctuation(character.Char))
            {
                punctuationSum += character.Conf;
                punctuationMin = Math.Min(punctuationMin, character.Conf);
                punctuationCount++;
                continue;
            }

            sum += character.Conf;
            min = Math.Min(min, character.Conf);
            count++;
        }

        if (count == 0)
            return punctuationCount == 0 ? (0f, 0f) : (punctuationSum / punctuationCount, punctuationMin);

        return (sum / count, min);
    }

    /// <summary>
    /// Decodes one row of a recognition batch output as a standalone line, so a batched retry can keep each row tied to
    /// the line and variant that produced it.
    /// </summary>
    internal static MeikiLine? DecodeCrop(
        Tensor<int> labels,
        Tensor<float> boxes,
        Tensor<float> scores,
        int row,
        CropMeta meta,
        float recognitionThreshold,
        float punctuationConfFactor)
    {
        ArgumentNullException.ThrowIfNull(labels);
        ArgumentNullException.ThrowIfNull(boxes);
        ArgumentNullException.ThrowIfNull(scores);
        if (row < 0 || row >= labels.Dimensions[0])
            return null;

        var characters = labels.Dimensions[1];
        var labelRow = new DenseTensor<int>(new[] { 1, characters });
        var boxRow = new DenseTensor<float>(new[] { 1, characters, 4 });
        var scoreRow = new DenseTensor<float>(new[] { 1, characters });
        for (var index = 0; index < characters; index++)
        {
            labelRow[0, index] = labels[row, index];
            scoreRow[0, index] = scores[row, index];
            for (var corner = 0; corner < 4; corner++)
                boxRow[0, index, corner] = boxes[row, index, corner];
        }

        var decoded = MeikiOcrResultDecoder.Decode(
            [labelRow],
            [boxRow],
            [scoreRow],
            [0],
            [meta],
            1,
            recognitionThreshold,
            punctuationConfFactor);
        return decoded.Count == 0 ? null : decoded[0];
    }

    /// <summary>
    /// Applies a <c>P2..P98</c> luminance contrast stretch followed by a mild <c>3x3</c> unsharp mask, in place on a
    /// BGRA buffer. Flat or near-flat crops are left untouched.
    /// </summary>
    internal static void ApplyContrastStretchAndSharpen(byte[] bgra, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(bgra);
        if (width <= 0 || height <= 0 || bgra.Length < width * height * 4)
            return;

        if (!TryStretchContrast(bgra, width, height))
            return;

        ApplyUnsharpMask(bgra, width, height);
    }

    /// <summary>
    /// Applies a mild <c>3x3</c> unsharp mask (<c>amount = 0.6</c>) to the luminance of a BGRA buffer in place, adding
    /// the luminance delta to all three color channels so hues are preserved.
    /// </summary>
    internal static void ApplyUnsharpMask(byte[] bgra, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(bgra);
        if (width <= 0 || height <= 0 || bgra.Length < width * height * 4)
            return;

        var count = width * height;
        var luminance = new float[count];
        for (var index = 0; index < count; index++)
        {
            var offset = index * 4;
            luminance[index] = 0.299f * bgra[offset + 2] + 0.587f * bgra[offset + 1] + 0.114f * bgra[offset];
        }

        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var index = y * width + x;
                var blurred = BlurredLuminance(luminance, width, height, x, y);
                var delta = (luminance[index] - blurred) * UnsharpAmount;
                if (delta == 0f)
                    continue;

                var offset = index * 4;
                bgra[offset] = ClampToByte(bgra[offset] + delta);
                bgra[offset + 1] = ClampToByte(bgra[offset + 1] + delta);
                bgra[offset + 2] = ClampToByte(bgra[offset + 2] + delta);
            }
        }
    }

    /// <summary>
    /// Applies the <c>P2..P98</c> luminance contrast stretch and then inverts luminance (<c>255 - c</c>) in place on a
    /// BGRA buffer, to help glowing light-on-dark or engraved text that the model reads poorly in normal polarity.
    /// </summary>
    internal static void ApplyContrastStretchAndInvert(byte[] bgra, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(bgra);
        if (width <= 0 || height <= 0 || bgra.Length < width * height * 4)
            return;

        if (!TryStretchContrast(bgra, width, height))
            return;

        var count = width * height;
        for (var index = 0; index < count; index++)
        {
            var offset = index * 4;
            bgra[offset] = (byte)(255 - bgra[offset]);
            bgra[offset + 1] = (byte)(255 - bgra[offset + 1]);
            bgra[offset + 2] = (byte)(255 - bgra[offset + 2]);
        }
    }

    /// <summary>Luminance bounds of the stretch; returns false (and leaves pixels alone) for flat crops.</summary>
    internal static bool TryGetContrastBounds(byte[] bgra, int width, int height, out int low, out int high)
    {
        low = 0;
        high = 255;
        ArgumentNullException.ThrowIfNull(bgra);
        if (width <= 0 || height <= 0 || bgra.Length < width * height * 4)
            return false;

        var histogram = new int[256];
        var count = width * height;
        for (var index = 0; index < count; index++)
        {
            var offset = index * 4;
            var luminance = (int)MathF.Round(0.299f * bgra[offset + 2] + 0.587f * bgra[offset + 1] + 0.114f * bgra[offset]);
            histogram[Math.Clamp(luminance, 0, 255)]++;
        }

        low = PercentileBin(histogram, count, ContrastLowPercentile);
        high = PercentileBin(histogram, count, ContrastHighPercentile);
        return high > low;
    }

    private static bool TryStretchContrast(byte[] bgra, int width, int height)
    {
        if (!TryGetContrastBounds(bgra, width, height, out var low, out var high))
            return false;

        var count = width * height;
        var range = high - low;
        var lookup = new byte[256];
        for (var value = 0; value < lookup.Length; value++)
            lookup[value] = ClampToByte((value - low) * 255f / range);

        for (var index = 0; index < count; index++)
        {
            var offset = index * 4;
            bgra[offset] = lookup[bgra[offset]];
            bgra[offset + 1] = lookup[bgra[offset + 1]];
            bgra[offset + 2] = lookup[bgra[offset + 2]];
        }

        return true;
    }

    private static float BlurredLuminance(float[] luminance, int width, int height, int x, int y)
    {
        var sum = 0f;
        var samples = 0;
        for (var offsetY = -1; offsetY <= 1; offsetY++)
        {
            var sampleY = y + offsetY;
            if (sampleY < 0 || sampleY >= height)
                continue;

            for (var offsetX = -1; offsetX <= 1; offsetX++)
            {
                var sampleX = x + offsetX;
                if (sampleX < 0 || sampleX >= width)
                    continue;

                sum += luminance[sampleY * width + sampleX];
                samples++;
            }
        }

        return samples == 0 ? 0f : sum / samples;
    }

    private static int PercentileBin(int[] histogram, int totalPixels, double percentile)
    {
        var target = percentile * totalPixels;
        var cumulative = 0;
        for (var value = 0; value < histogram.Length; value++)
        {
            cumulative += histogram[value];
            if (cumulative >= target)
                return value;
        }

        return histogram.Length - 1;
    }

    private static byte ClampToByte(float value)
        => (byte)Math.Clamp((int)MathF.Round(value), 0, 255);
}
