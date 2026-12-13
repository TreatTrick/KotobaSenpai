namespace KotobaSenpai.Platform.Windows.Ocr.MeikiOcr;

/// <summary>
/// Lightweight pixel-level gate that rejects blank, smooth-gradient, soft-bokeh, and single-line UI border boxes
/// before expensive recognition inference runs.
/// </summary>
internal static class MeikiTextPresenceGate
{
    internal readonly record struct Thresholds(
        float MinMeanHorizontalGradient,
        float StrongEdgeDelta,
        float MinStrongEdgeRatio,
        int MinLuminanceRange,
        float MinOtsuVariance,
        int MinWideTransitions,
        int MinNarrowTransitions)
    {
        public Thresholds()
            : this(3.5f, 18.0f, 0.02f, 24, 80.0f, 4, 2)
        {
        }
    }

    internal static Thresholds DefaultThresholds { get; } = new();

    internal static List<int> FilterBoxes(
        ReadOnlySpan<byte> bgra32,
        int frameWidth,
        int frameHeight,
        IReadOnlyList<MeikiBox> boxes,
        IReadOnlyList<int> horizontalIndices,
        out int rejectedCount,
        Thresholds? thresholds = null)
    {
        var t = thresholds ?? DefaultThresholds;
        var accepted = new List<int>(horizontalIndices.Count);
        rejectedCount = 0;

        foreach (var index in horizontalIndices)
        {
            if (HasTextPresence(bgra32, frameWidth, frameHeight, boxes[index], t))
                accepted.Add(index);
            else
                rejectedCount++;
        }

        return accepted;
    }

    internal static bool HasTextPresence(
        ReadOnlySpan<byte> bgra32,
        int frameWidth,
        int frameHeight,
        MeikiBox box,
        Thresholds? thresholds = null)
    {
        if (frameWidth <= 0 || frameHeight <= 0 || bgra32.Length < frameWidth * frameHeight * 4)
            return false;

        var x1 = Math.Clamp(box.X1, 0, frameWidth);
        var y1 = Math.Clamp(box.Y1, 0, frameHeight);
        var x2 = Math.Clamp(box.X2, 0, frameWidth);
        var y2 = Math.Clamp(box.Y2, 0, frameHeight);
        var w = x2 - x1;
        var h = y2 - y1;
        if (w < 2 || h < 2)
            return false;

        var t = thresholds ?? DefaultThresholds;
        var totalPixels = w * h;
        var luminance = new byte[totalPixels];
        Span<int> histogram = stackalloc int[256];

        double gradSum = 0;
        var strongEdgeCount = 0;
        var edgeSamples = 0;

        for (var row = 0; row < h; row++)
        {
            var srcRow = ((y1 + row) * frameWidth + x1) * 4;
            var dstRow = row * w;
            byte prevLum = 0;

            for (var col = 0; col < w; col++)
            {
                var p = srcRow + col * 4;
                var b = bgra32[p];
                var g = bgra32[p + 1];
                var r = bgra32[p + 2];
                var lum = (byte)Math.Clamp((int)MathF.Round(0.299f * r + 0.587f * g + 0.114f * b), 0, 255);
                luminance[dstRow + col] = lum;
                histogram[lum]++;

                if (col > 0 || row > 0)
                {
                    var gx = col > 0 ? Math.Abs(lum - prevLum) : 0;
                    var gy = row > 0 ? Math.Abs(lum - luminance[(row - 1) * w + col]) : 0;
                    var edge = Math.Max(gx, gy);
                    gradSum += edge;
                    edgeSamples++;
                    if (edge >= t.StrongEdgeDelta)
                        strongEdgeCount++;
                }

                prevLum = lum;
            }
        }

        var meanGrad = (float)(gradSum / edgeSamples);
        var strongRatio = (float)strongEdgeCount / edgeSamples;
        if (meanGrad < t.MinMeanHorizontalGradient || strongRatio < t.MinStrongEdgeRatio)
            return false;

        var p5 = FindPercentileBin(histogram, totalPixels, 0.05);
        var p95 = FindPercentileBin(histogram, totalPixels, 0.95);
        if (p95 - p5 < t.MinLuminanceRange)
            return false;

        var (otsuThreshold, otsuVariance) = ComputeOtsu(histogram, totalPixels);
        if (otsuVariance < t.MinOtsuVariance)
            return false;

        var yStart = (int)(h * 0.2f);
        var yEnd = Math.Max(yStart + 1, Math.Min(h, (int)(h * 0.8f)));
        var maxHorizontalTransitions = 0;

        for (var row = yStart; row < yEnd; row++)
        {
            var rowOffset = row * w;
            var prevForeground = luminance[rowOffset] > otsuThreshold;
            var transitions = 0;
            for (var col = 1; col < w; col++)
            {
                var foreground = luminance[rowOffset + col] > otsuThreshold;
                if (foreground != prevForeground)
                {
                    transitions++;
                    prevForeground = foreground;
                }
            }

            if (transitions > maxHorizontalTransitions)
                maxHorizontalTransitions = transitions;
        }

        if (w > 2.0f * h)
            return maxHorizontalTransitions >= t.MinWideTransitions;

        if (maxHorizontalTransitions >= t.MinNarrowTransitions)
            return true;

        var xStart = (int)(w * 0.2f);
        var xEnd = Math.Max(xStart + 1, Math.Min(w, (int)(w * 0.8f)));
        var maxVerticalTransitions = 0;
        for (var col = xStart; col < xEnd; col++)
        {
            var prevForeground = luminance[col] > otsuThreshold;
            var transitions = 0;
            for (var row = 1; row < h; row++)
            {
                var foreground = luminance[row * w + col] > otsuThreshold;
                if (foreground != prevForeground)
                {
                    transitions++;
                    prevForeground = foreground;
                }
            }

            if (transitions > maxVerticalTransitions)
                maxVerticalTransitions = transitions;
        }

        return maxVerticalTransitions >= t.MinNarrowTransitions;
    }

    private static int FindPercentileBin(ReadOnlySpan<int> histogram, int totalPixels, double percentile)
    {
        var target = percentile * totalPixels;
        var cumulative = 0;
        for (var i = 0; i < 256; i++)
        {
            cumulative += histogram[i];
            if (cumulative >= target)
                return i;
        }

        return 255;
    }

    private static (int Threshold, float BetweenClassVariance) ComputeOtsu(ReadOnlySpan<int> histogram, int totalPixels)
    {
        double totalSum = 0;
        for (var i = 0; i < 256; i++)
            totalSum += (double)i * histogram[i];

        double sumB = 0;
        var weightB = 0;
        double maxVariance = -1;
        var bestThreshold = 127;

        for (var threshold = 0; threshold < 256; threshold++)
        {
            weightB += histogram[threshold];
            if (weightB == 0)
                continue;

            var weightF = totalPixels - weightB;
            if (weightF == 0)
                break;

            sumB += (double)threshold * histogram[threshold];
            var meanB = sumB / weightB;
            var meanF = (totalSum - sumB) / weightF;
            var omegaB = (double)weightB / totalPixels;
            var omegaF = (double)weightF / totalPixels;
            var diff = meanB - meanF;
            var variance = omegaB * omegaF * diff * diff;

            if (variance > maxVariance)
            {
                maxVariance = variance;
                bestThreshold = threshold;
            }
        }

        return (bestThreshold, maxVariance < 0 ? 0f : (float)maxVariance);
    }
}
