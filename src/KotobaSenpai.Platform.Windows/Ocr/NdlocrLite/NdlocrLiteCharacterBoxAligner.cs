using System.Text;
using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.TargetWindow;

namespace KotobaSenpai.Platform.Windows.Ocr.NdlocrLite;

/// <summary>
/// Aligns line-level PARSeq runes onto pixel-accurate character boxes using a background-adaptive 1D ink profile
/// and a pruned dynamic program weighted by Japanese typographic priors. Falls back to typographically weighted
/// slicing when pixels are unavailable, low-contrast, or densely noisy.
/// </summary>
internal static class NdlocrLiteCharacterBoxAligner
{
    private readonly record struct RuneMetrics(
        float CellAdvance,
        float InkExtent,
        float LeadPad,
        float TrailPad,
        float MinInkRatio,
        float MaxInkRatio,
        bool IsPunctuation,
        bool IsWhitespace);

    internal static ScreenRect[] Align(
        CapturedFrame? frame,
        ScreenRect lineBounds,
        IReadOnlyList<Rune> runes,
        TextOrientation orientation)
    {
        ArgumentNullException.ThrowIfNull(runes);

        var count = runes.Count;
        if (count == 0)
            return [];

        var isVertical = orientation == TextOrientation.Vertical;
        if (lineBounds.Width <= 0 || lineBounds.Height <= 0)
            return [];

        var metrics = new RuneMetrics[count];
        var expectedAdvances = new float[count];
        var totalEm = 0f;
        for (var i = 0; i < count; i++)
        {
            metrics[i] = GetMetrics(runes[i], orientation);
            var advance = metrics[i].CellAdvance
                - (i == 0 ? metrics[i].LeadPad : 0f)
                - (i == count - 1 ? metrics[i].TrailPad : 0f);
            expectedAdvances[i] = Math.Max(0.15f, advance);
            totalEm += expectedAdvances[i];
        }

        if (frame is null || frame.Width <= 0 || frame.Height <= 0)
            return WeightedFallback(lineBounds.X, lineBounds.Y, lineBounds.Width, lineBounds.Height, 0, isVertical ? lineBounds.Height : lineBounds.Width, expectedAdvances, totalEm, isVertical);

        var bx1 = Math.Clamp(lineBounds.X, 0, frame.Width - 1);
        var by1 = Math.Clamp(lineBounds.Y, 0, frame.Height - 1);
        var bx2 = Math.Clamp(lineBounds.Right, bx1 + 1, frame.Width);
        var by2 = Math.Clamp(lineBounds.Bottom, by1 + 1, frame.Height);
        var boxWidth = bx2 - bx1;
        var boxHeight = by2 - by1;
        var primaryLength = isVertical ? boxHeight : boxWidth;
        var crossThickness = isVertical ? boxWidth : boxHeight;

        if (primaryLength < count * 2 || crossThickness < 2)
            return WeightedFallback(bx1, by1, boxWidth, boxHeight, 0, primaryLength, expectedAdvances, totalEm, isVertical);

        var pixels = frame.Bgra32.Span;
        var frameWidth = frame.Width;
        if (pixels.Length < frameWidth * frame.Height * 4)
            return WeightedFallback(bx1, by1, boxWidth, boxHeight, 0, primaryLength, expectedAdvances, totalEm, isVertical);

        var (sliceBgR, sliceBgG, sliceBgB) = EstimateSliceBackgrounds(pixels, frameWidth, bx1, by1, primaryLength, crossThickness, isVertical);

        var histogram = new int[256];
        for (var p = 0; p < primaryLength; p++)
        {
            var br = (int)sliceBgR[p];
            var bg = (int)sliceBgG[p];
            var bb = (int)sliceBgB[p];
            for (var q = 0; q < crossThickness; q++)
            {
                var sx = isVertical ? bx1 + q : bx1 + p;
                var sy = isVertical ? by1 + p : by1 + q;
                var offset = (sy * frameWidth + sx) * 4;
                var dist = MaxChannelDistance(pixels[offset], pixels[offset + 1], pixels[offset + 2], bb, bg, br);
                histogram[dist > 255 ? 255 : dist]++;
            }
        }

        var totalSamples = primaryLength * crossThickness;
        var p50 = Percentile(histogram, totalSamples, 0.50);
        var p95 = Percentile(histogram, totalSamples, 0.95);
        var contrast = p95 - p50;
        // Uniform noise has a large median distance from the background relative to its tail contrast.
        if (contrast < 16 || p50 > contrast * 2)
            return WeightedFallback(bx1, by1, boxWidth, boxHeight, 0, primaryLength, expectedAdvances, totalEm, isVertical);

        var threshold = p50 + Math.Max(12f, contrast * 0.25f);
        var invContrast = 1f / contrast;

        var inkCount = new int[primaryLength];
        var inkStrength = new float[primaryLength];
        for (var p = 0; p < primaryLength; p++)
        {
            var br = (int)sliceBgR[p];
            var bg = (int)sliceBgG[p];
            var bb = (int)sliceBgB[p];
            var countAtSlice = 0;
            var strengthSum = 0f;
            for (var q = 0; q < crossThickness; q++)
            {
                var sx = isVertical ? bx1 + q : bx1 + p;
                var sy = isVertical ? by1 + p : by1 + q;
                var offset = (sy * frameWidth + sx) * 4;
                var dist = MaxChannelDistance(pixels[offset], pixels[offset + 1], pixels[offset + 2], bb, bg, br);
                if (dist > threshold)
                {
                    countAtSlice++;
                    strengthSum += Math.Min(1f, (dist - p50) * invContrast);
                }
            }
            inkCount[p] = countAtSlice;
            inkStrength[p] = strengthSum / crossThickness;
        }

        var inkStart = 0;
        while (inkStart < primaryLength && inkCount[inkStart] == 0)
            inkStart++;
        var inkEnd = primaryLength;
        while (inkEnd > inkStart && inkCount[inkEnd - 1] == 0)
            inkEnd--;

        var spanLength = inkEnd - inkStart;
        if (spanLength < count * 2)
            return WeightedFallback(bx1, by1, boxWidth, boxHeight, 0, primaryLength, expectedAdvances, totalEm, isVertical);

        if (count == 1)
        {
            var rS = inkStart;
            var rE = inkEnd;
            if (!metrics[0].IsPunctuation && !metrics[0].IsWhitespace)
            {
                var singleEmPixels = spanLength / totalEm;
                var minDisplay = (int)MathF.Round(0.55f * metrics[0].CellAdvance * singleEmPixels);
                if (rE - rS < minDisplay && primaryLength > rE - rS)
                {
                    var target = Math.Min(primaryLength, minDisplay);
                    var center = (rS + rE) / 2;
                    rS = Math.Clamp(center - target / 2, 0, Math.Max(0, primaryLength - target));
                    rE = Math.Min(primaryLength, rS + Math.Max(1, target));
                }
            }
            return [MakeRect(bx1, by1, boxWidth, boxHeight, rS, rE, isVertical)];
        }

        // Bail out to typographically weighted slicing when the background is densely textured or flat.
        var sortedStrength = new float[spanLength];
        Array.Copy(inkStrength, inkStart, sortedStrength, 0, spanLength);
        Array.Sort(sortedStrength);
        var p15Strength = sortedStrength[(int)(spanLength * 0.15)];
        var p85Strength = sortedStrength[(int)(spanLength * 0.85)];
        if (p15Strength > 0.35f || p85Strength - p15Strength < 0.03f)
            return WeightedFallback(bx1, by1, boxWidth, boxHeight, inkStart, inkEnd, expectedAdvances, totalEm, isVertical);

        var nextInk = new int[spanLength + 1];
        nextInk[spanLength] = spanLength;
        for (var i = spanLength - 1; i >= 0; i--)
            nextInk[i] = inkCount[inkStart + i] > 0 ? i : nextInk[i + 1];

        var prevInk = new int[spanLength + 1];
        prevInk[0] = -1;
        for (var i = 1; i <= spanLength; i++)
            prevInk[i] = inkCount[inkStart + i - 1] > 0 ? i - 1 : prevInk[i - 1];

        var prefixInk = new float[spanLength + 1];
        for (var i = 0; i < spanLength; i++)
            prefixInk[i + 1] = prefixInk[i] + inkStrength[inkStart + i];

        var emPixels = spanLength / totalEm;
        if (emPixels < 3.5f)
            return WeightedFallback(bx1, by1, boxWidth, boxHeight, inkStart, inkEnd, expectedAdvances, totalEm, isVertical);

        var step = Math.Max(1, (int)MathF.Floor(emPixels / 12f));
        var gridCount = (spanLength + step - 1) / step;
        var gridPositions = new int[gridCount + 1];
        for (var g = 0; g < gridCount; g++)
            gridPositions[g] = g * step;
        gridPositions[gridCount] = spanLength;

        var cutCosts = new float[gridCount + 1];
        for (var g = 1; g < gridCount; g++)
        {
            var pos = gridPositions[g];
            var lo = Math.Max(1, pos - step / 2);
            var hi = Math.Min(spanLength - 1, pos + step / 2);
            var best = float.MaxValue;
            for (var k = lo; k <= hi; k++)
            {
                var leftStrength = inkStrength[inkStart + k - 1];
                var rightStrength = inkStrength[inkStart + k];
                var cost = Math.Min(leftStrength, rightStrength) + 0.05f * (leftStrength + rightStrength);
                if (cost < best)
                    best = cost;
            }
            cutCosts[g] = best * 30f;
        }

        var minSteps = new int[count];
        var maxSteps = new int[count];
        for (var i = 0; i < count; i++)
        {
            var m = metrics[i];
            minSteps[i] = Math.Max(1, (int)MathF.Floor((m.IsPunctuation || m.IsWhitespace ? 0.12f : 0.25f) * emPixels / step));
            maxSteps[i] = Math.Max(minSteps[i] + 2, (int)MathF.Ceiling(Math.Max(3.0f, expectedAdvances[i] * 2.5f) * emPixels / step));
        }

        var suffixMin = new int[count + 1];
        var suffixMax = new int[count + 1];
        for (var i = count - 1; i >= 0; i--)
        {
            suffixMin[i] = suffixMin[i + 1] + minSteps[i];
            suffixMax[i] = suffixMax[i + 1] + maxSteps[i];
        }

        const float InfinityCost = 1e18f;
        var rowStride = gridCount + 1;
        var dp = new float[(count + 1) * rowStride];
        var back = new int[(count + 1) * rowStride];
        Array.Fill(dp, InfinityCost);
        dp[0] = 0f;

        var invEmPixels = 1f / emPixels;
        var curMin = 0;
        var curMax = 0;
        for (var i = 0; i < count; i++)
        {
            var m = metrics[i];
            var targetAdvance = expectedAdvances[i];
            var minG = minSteps[i];
            var maxG = maxSteps[i];
            var remMin = suffixMin[i + 1];
            var remMax = suffixMax[i + 1];
            var rowOffset = i * rowStride;
            var nextOffset = (i + 1) * rowStride;
            var nextMin = gridCount + 1;
            var nextMax = -1;

            var aLo = i == count - 1 ? curMin : Math.Max(curMin, gridCount - suffixMax[i]);
            var aHi = i == count - 1 ? curMax : Math.Min(curMax, gridCount - suffixMin[i]);

            for (var a = aLo; a <= aHi; a++)
            {
                var baseCost = dp[rowOffset + a];
                if (baseCost >= InfinityCost * 0.5f)
                    continue;

                var pa = gridPositions[a];
                int bLo;
                int bHi;
                if (i == count - 1)
                {
                    if (gridCount - a < 1)
                        continue;
                    bLo = gridCount;
                    bHi = gridCount;
                }
                else
                {
                    bLo = Math.Max(a + minG, gridCount - remMax);
                    bHi = Math.Min(a + maxG, gridCount - remMin);
                }

                for (var b = bLo; b <= bHi; b++)
                {
                    var pb = gridPositions[b];
                    var cellAdvance = (pb - pa) * invEmPixels;
                    var segCost = i < count - 1 ? cutCosts[b] : 0f;

                    if (m.IsWhitespace)
                    {
                        segCost += 25f * (prefixInk[pb] - prefixInk[pa]) * invEmPixels;
                    }
                    else
                    {
                        var gS = nextInk[pa];
                        var gE = prevInk[pb] + 1;
                        if (gS >= pb || gE <= pa || gS >= gE)
                        {
                            segCost += 30f;
                        }
                        else
                        {
                            var glyphRatio = (gE - gS) * invEmPixels;
                            var deltaInk = glyphRatio - m.InkExtent;
                            segCost += 1.2f * deltaInk * deltaInk;
                            if (glyphRatio > m.MaxInkRatio)
                            {
                                var over = glyphRatio - m.MaxInkRatio;
                                segCost += 24f * over * over;
                            }
                            else if (glyphRatio < m.MinInkRatio)
                            {
                                var under = m.MinInkRatio - glyphRatio;
                                segCost += 20f * under * under;
                            }
                        }
                    }

                    var advDiff = cellAdvance - targetAdvance;
                    if (advDiff < 0f)
                    {
                        if (m.IsPunctuation)
                        {
                            var minFree = Math.Min(targetAdvance, 0.45f);
                            if (cellAdvance < minFree)
                            {
                                var under = minFree - cellAdvance;
                                segCost += 10f * under * under;
                            }
                            else
                            {
                                segCost += 0.25f * advDiff * advDiff;
                            }
                        }
                        else
                        {
                            segCost += 3.5f * advDiff * advDiff;
                        }
                    }
                    else
                    {
                        // Huber loss keeps a dropped space from stretching neighboring character cells.
                        const float delta = 0.35f;
                        segCost += advDiff <= delta
                            ? 2.0f * advDiff * advDiff
                            : 2.0f * (2f * delta * advDiff - delta * delta);
                    }

                    var total = baseCost + segCost;
                    if (total < dp[nextOffset + b])
                    {
                        dp[nextOffset + b] = total;
                        back[nextOffset + b] = a;
                        if (b < nextMin)
                            nextMin = b;
                        if (b > nextMax)
                            nextMax = b;
                    }
                }
            }

            if (nextMax < nextMin)
                break;
            curMin = nextMin;
            curMax = nextMax;
        }

        if (dp[count * rowStride + gridCount] >= InfinityCost * 0.5f)
            return WeightedFallback(bx1, by1, boxWidth, boxHeight, inkStart, inkEnd, expectedAdvances, totalEm, isVertical);

        var cuts = new int[count + 1];
        cuts[count] = spanLength;
        var cursor = gridCount;
        for (var i = count; i >= 1; i--)
        {
            cursor = back[i * rowStride + cursor];
            cuts[i - 1] = gridPositions[cursor];
        }
        cuts[0] = 0;

        if (step > 1)
        {
            for (var i = 1; i < count; i++)
            {
                var lo = Math.Max(cuts[i - 1] + 1, cuts[i] - step);
                var hi = Math.Min(cuts[i + 1] - 1, cuts[i] + step);
                var bestK = cuts[i];
                var bestCost = float.MaxValue;
                for (var k = lo; k <= hi; k++)
                {
                    var leftStrength = inkStrength[inkStart + k - 1];
                    var rightStrength = inkStrength[inkStart + k];
                    var cost = Math.Min(leftStrength, rightStrength) + 0.05f * (leftStrength + rightStrength);
                    if (cost < bestCost)
                    {
                        bestCost = cost;
                        bestK = k;
                    }
                }
                cuts[i] = bestK;
            }
        }

        var result = new ScreenRect[count];
        for (var i = 0; i < count; i++)
        {
            var segStart = cuts[i];
            var segEnd = cuts[i + 1];
            var gS = nextInk[segStart];
            var gE = prevInk[segEnd] + 1;
            int rS;
            int rE;
            if (gS < segEnd && gE > segStart && gS < gE)
            {
                rS = gS;
                rE = gE;
                if (!metrics[i].IsPunctuation && !metrics[i].IsWhitespace)
                {
                    var minDisplay = (int)MathF.Round(0.55f * metrics[i].CellAdvance * emPixels);
                    if (rE - rS < minDisplay && segEnd - segStart > rE - rS)
                    {
                        var pad = segEnd - segStart >= 4 ? 1 : 0;
                        var availStart = segStart + pad;
                        var availEnd = segEnd - pad;
                        var target = Math.Min(availEnd - availStart, minDisplay);
                        var center = (rS + rE) / 2;
                        rS = Math.Clamp(center - target / 2, availStart, Math.Max(availStart, availEnd - target));
                        rE = Math.Min(availEnd, rS + Math.Max(1, target));
                    }
                }
            }
            else
            {
                rS = segStart;
                rE = Math.Max(segStart + 1, segEnd);
            }

            result[i] = MakeRect(bx1, by1, boxWidth, boxHeight, inkStart + rS, inkStart + rE, isVertical);
        }

        return result;
    }

    private static (float[] BgR, float[] BgG, float[] BgB) EstimateSliceBackgrounds(
        ReadOnlySpan<byte> pixels,
        int frameWidth,
        int bx1,
        int by1,
        int primaryLength,
        int crossThickness,
        bool isVertical)
    {
        var windowLength = Math.Max(Math.Min(primaryLength, Math.Max(3 * crossThickness, 64)), 1);
        var anchorCount = Math.Max(1, (primaryLength + windowLength - 1) / windowLength);
        var bgR = new float[anchorCount];
        var bgG = new float[anchorCount];
        var bgB = new float[anchorCount];
        var anchorPositions = new float[anchorCount];
        var rSamples = new byte[512];
        var gSamples = new byte[512];
        var bSamples = new byte[512];

        for (var a = 0; a < anchorCount; a++)
        {
            var windowStart = a * primaryLength / anchorCount;
            var windowEnd = (a + 1) * primaryLength / anchorCount;
            anchorPositions[a] = (windowStart + windowEnd - 1) * 0.5f;
            var totalPixels = Math.Max(1, windowEnd - windowStart) * crossThickness;
            var stride = Math.Max(1, totalPixels / 400);
            var sampleCount = 0;
            for (var k = 0; k < totalPixels && sampleCount < rSamples.Length; k += stride)
            {
                var lp = windowStart + k / crossThickness;
                var lq = k % crossThickness;
                var sx = isVertical ? bx1 + lq : bx1 + lp;
                var sy = isVertical ? by1 + lp : by1 + lq;
                var offset = (sy * frameWidth + sx) * 4;
                bSamples[sampleCount] = pixels[offset];
                gSamples[sampleCount] = pixels[offset + 1];
                rSamples[sampleCount] = pixels[offset + 2];
                sampleCount++;
            }

            Array.Sort(rSamples, 0, sampleCount);
            Array.Sort(gSamples, 0, sampleCount);
            Array.Sort(bSamples, 0, sampleCount);
            var mid = sampleCount / 2;
            bgR[a] = rSamples[mid];
            bgG[a] = gSamples[mid];
            bgB[a] = bSamples[mid];
        }

        var sliceBgR = new float[primaryLength];
        var sliceBgG = new float[primaryLength];
        var sliceBgB = new float[primaryLength];
        for (var p = 0; p < primaryLength; p++)
        {
            if (anchorCount == 1)
            {
                sliceBgR[p] = bgR[0];
                sliceBgG[p] = bgG[0];
                sliceBgB[p] = bgB[0];
                continue;
            }

            var a = 0;
            while (a + 1 < anchorCount && anchorPositions[a + 1] < p)
                a++;

            if (a + 1 >= anchorCount || p <= anchorPositions[a])
            {
                sliceBgR[p] = bgR[a];
                sliceBgG[p] = bgG[a];
                sliceBgB[p] = bgB[a];
            }
            else
            {
                var t = Math.Clamp((p - anchorPositions[a]) / Math.Max(1f, anchorPositions[a + 1] - anchorPositions[a]), 0f, 1f);
                sliceBgR[p] = bgR[a] + (bgR[a + 1] - bgR[a]) * t;
                sliceBgG[p] = bgG[a] + (bgG[a + 1] - bgG[a]) * t;
                sliceBgB[p] = bgB[a] + (bgB[a + 1] - bgB[a]) * t;
            }
        }

        return (sliceBgR, sliceBgG, sliceBgB);
    }

    private static RuneMetrics GetMetrics(Rune rune, TextOrientation orientation)
    {
        if (Rune.IsWhiteSpace(rune))
        {
            var advance = rune.Value == 0x3000 ? 1.0f : 0.45f;
            return new RuneMetrics(advance, 0f, 0f, 0f, 0f, 0.1f, IsPunctuation: false, IsWhitespace: true);
        }

        var value = rune.Value;
        var isVertical = orientation == TextOrientation.Vertical;

        if (value is '「' or '『' or '（' or '［' or '｛' or '【' or '《' or '〈' or '〔' or '“' or '‘')
            return new RuneMetrics(1.0f, 0.38f, 0.54f, 0.08f, 0.14f, 0.78f, IsPunctuation: true, IsWhitespace: false);
        if (!isVertical && value is '(' or '[' or '{')
            return new RuneMetrics(0.45f, 0.30f, 0.08f, 0.07f, 0.10f, 0.65f, IsPunctuation: true, IsWhitespace: false);

        if (value is '」' or '』' or '）' or '］' or '｝' or '】' or '》' or '〉' or '〕' or '”' or '’')
            return new RuneMetrics(1.0f, 0.38f, 0.08f, 0.54f, 0.14f, 0.78f, IsPunctuation: true, IsWhitespace: false);
        if (!isVertical && value is ')' or ']' or '}')
            return new RuneMetrics(0.45f, 0.30f, 0.07f, 0.08f, 0.10f, 0.65f, IsPunctuation: true, IsWhitespace: false);

        if (value is '。' or '、' or '．' or '，')
            return new RuneMetrics(1.0f, 0.28f, 0.08f, 0.64f, 0.10f, 0.62f, IsPunctuation: true, IsWhitespace: false);

        if (value is '.' or ',' or ':' or ';' or '\'' or '`' or '"')
        {
            return isVertical
                ? new RuneMetrics(0.55f, 0.28f, 0.10f, 0.17f, 0.08f, 0.65f, IsPunctuation: true, IsWhitespace: false)
                : new RuneMetrics(0.35f, 0.22f, 0.06f, 0.07f, 0.06f, 0.55f, IsPunctuation: true, IsWhitespace: false);
        }

        if (value is '・' or '：' or '；')
            return new RuneMetrics(1.0f, 0.32f, 0.34f, 0.34f, 0.10f, 0.72f, IsPunctuation: true, IsWhitespace: false);

        // Kanji '一' is a single thin horizontal stroke in vertical columns.
        if (isVertical && value == '一')
            return new RuneMetrics(1.0f, 0.18f, 0.41f, 0.41f, 0.04f, 0.45f, IsPunctuation: false, IsWhitespace: false);

        if (isVertical && value is '二' or 'ニ' or '＝' or '=')
            return new RuneMetrics(1.0f, 0.55f, 0.22f, 0.23f, 0.22f, 0.92f, IsPunctuation: false, IsWhitespace: false);

        if (value is 'っ' or 'ゃ' or 'ゅ' or 'ょ' or 'ぁ' or 'ぃ' or 'ぅ' or 'ぇ' or 'ぉ' or 'ゎ'
            or 'ッ' or 'ャ' or 'ュ' or 'ョ' or 'ァ' or 'ィ' or 'ゥ' or 'ェ' or 'ォ' or 'ヮ' or 'ヵ' or 'ヶ')
            return new RuneMetrics(1.0f, 0.54f, 0.23f, 0.23f, 0.24f, 0.92f, IsPunctuation: false, IsWhitespace: false);

        // PARSeq normalizes full-width '！'/'？' to ASCII '!'/'?' in vertical Japanese lines.
        if (value is '!' or '?')
        {
            return isVertical
                ? new RuneMetrics(1.0f, 0.76f, 0.12f, 0.12f, 0.32f, 1.08f, IsPunctuation: false, IsWhitespace: false)
                : new RuneMetrics(0.42f, 0.26f, 0.08f, 0.08f, 0.08f, 0.65f, IsPunctuation: false, IsWhitespace: false);
        }

        if (!isVertical && value is 'i' or 'l' or 'I' or '1' or '|' or 'j' or 't' or 'f' or 'r')
            return new RuneMetrics(0.42f, 0.28f, 0.07f, 0.07f, 0.08f, 0.65f, IsPunctuation: false, IsWhitespace: false);

        if (value is (>= 0x21 and <= 0x7E) or (>= 0xFF61 and <= 0xFF9F))
        {
            return isVertical
                ? new RuneMetrics(0.88f, 0.72f, 0.08f, 0.08f, 0.25f, 1.08f, IsPunctuation: false, IsWhitespace: false)
                : new RuneMetrics(0.58f, 0.48f, 0.05f, 0.05f, 0.20f, 0.85f, IsPunctuation: false, IsWhitespace: false);
        }

        return new RuneMetrics(1.0f, 0.84f, 0.08f, 0.08f, 0.42f, 1.12f, IsPunctuation: false, IsWhitespace: false);
    }

    private static ScreenRect[] WeightedFallback(
        int bx1,
        int by1,
        int boxWidth,
        int boxHeight,
        int spanStart,
        int spanEnd,
        float[] expectedAdvances,
        float totalEm,
        bool isVertical)
    {
        var spanLength = Math.Max(1, spanEnd - spanStart);
        var rects = new ScreenRect[expectedAdvances.Length];
        var accumulated = 0f;
        for (var i = 0; i < expectedAdvances.Length; i++)
        {
            var start = spanStart + (int)MathF.Round(spanLength * accumulated / totalEm);
            accumulated += expectedAdvances[i];
            var end = spanStart + (int)MathF.Round(spanLength * accumulated / totalEm);
            if (end <= start)
                end = Math.Min(spanEnd, start + 1);
            rects[i] = MakeRect(bx1, by1, boxWidth, boxHeight, start, end, isVertical);
        }
        return rects;
    }

    private static ScreenRect MakeRect(int bx1, int by1, int boxWidth, int boxHeight, int start, int end, bool isVertical)
    {
        var length = Math.Max(1, end - start);
        return isVertical
            ? new ScreenRect(bx1, by1 + start, boxWidth, length)
            : new ScreenRect(bx1 + start, by1, length, boxHeight);
    }

    private static int MaxChannelDistance(int b, int g, int r, int bb, int bg, int br)
        => Math.Max(Math.Abs(b - bb), Math.Max(Math.Abs(g - bg), Math.Abs(r - br)));

    private static int Percentile(int[] histogram, int total, double percentile)
    {
        var target = (int)(total * percentile);
        var accumulated = 0;
        for (var i = 0; i < histogram.Length; i++)
        {
            accumulated += histogram[i];
            if (accumulated >= target)
                return i;
        }
        return histogram.Length - 1;
    }
}
