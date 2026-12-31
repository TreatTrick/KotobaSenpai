using KotobaSenpai.Core.TargetWindow;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace KotobaSenpai.Platform.Windows.Ocr.NdlocrLite;

/// <summary>
/// Builds NCHW float32 input tensors for NDLOCR-Lite v2 DEIMv2 layout detection and PARSeq line recognition
/// directly from <see cref="CapturedFrame"/> (<c>Bgra32</c>) pixels, matching upstream <c>src/deim.py</c> and <c>src/parseq.py</c>.
/// </summary>
internal static class NdlocrLitePreprocessor
{
    private const float MeanR = 0.485f;
    private const float MeanG = 0.456f;
    private const float MeanB = 0.406f;
    private const float InvStdR = 1f / 0.229f;
    private const float InvStdG = 1f / 0.224f;
    private const float InvStdB = 1f / 0.225f;
    private const float Inv255 = 1f / 255f;
    private const float Inv127Point5 = 1f / 127.5f;

    /// <summary>
    /// Top-left zero-pads the frame into a square <c>(maxWh, maxWh)</c> canvas, resizes to <c>(inputWidth, inputHeight)</c>,
    /// and emits an ImageNet-normalized RGB NCHW tensor plus <c>orig_target_sizes = [[inputHeight, inputWidth]]</c>.
    /// </summary>
    public static (DenseTensor<float> ImageTensor, DenseTensor<long> OrigTargetSizes, int MaxWh) CreateDetectionInput(
        CapturedFrame frame,
        int inputWidth,
        int inputHeight,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(inputWidth);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(inputHeight);

        var srcW = frame.Width;
        var srcH = frame.Height;
        var maxWh = Math.Max(srcW, srcH);
        var pixels = frame.Bgra32.Span;

        var tensor = new DenseTensor<float>([1, 3, inputHeight, inputWidth]);
        var planeSize = inputWidth * inputHeight;
        var buffer = tensor.Buffer.Span;
        var rPlane = buffer[..planeSize];
        var gPlane = buffer.Slice(planeSize, planeSize);
        var bPlane = buffer.Slice(planeSize * 2, planeSize);

        var scaleX = maxWh / (double)inputWidth;
        var scaleY = maxWh / (double)inputHeight;

        for (var dy = 0; dy < inputHeight; dy++)
        {
            if ((dy & 63) == 0)
                cancellationToken.ThrowIfCancellationRequested();

            var sy = (dy + 0.5) * scaleY - 0.5;
            var y0 = (int)Math.Floor(sy);
            var y1 = y0 + 1;
            var fy = (float)(sy - y0);
            var wy0 = 1f - fy;
            var dstRow = dy * inputWidth;

            for (var dx = 0; dx < inputWidth; dx++)
            {
                var sx = (dx + 0.5) * scaleX - 0.5;
                var x0 = (int)Math.Floor(sx);
                var x1 = x0 + 1;
                var fx = (float)(sx - x0);
                var wx0 = 1f - fx;

                float r = 0f, g = 0f, b = 0f;
                SamplePaddedRgb(pixels, srcW, srcH, x0, y0, wx0 * wy0, ref r, ref g, ref b);
                SamplePaddedRgb(pixels, srcW, srcH, x1, y0, fx * wy0, ref r, ref g, ref b);
                SamplePaddedRgb(pixels, srcW, srcH, x0, y1, wx0 * fy, ref r, ref g, ref b);
                SamplePaddedRgb(pixels, srcW, srcH, x1, y1, fx * fy, ref r, ref g, ref b);

                var dstIndex = dstRow + dx;
                rPlane[dstIndex] = (r * Inv255 - MeanR) * InvStdR;
                gPlane[dstIndex] = (g * Inv255 - MeanG) * InvStdG;
                bPlane[dstIndex] = (b * Inv255 - MeanB) * InvStdB;
            }
        }

        var origSizes = new DenseTensor<long>([1, 2]);
        origSizes[0, 0] = inputHeight;
        origSizes[0, 1] = inputWidth;
        return (tensor, origSizes, maxWh);
    }

    /// <summary>
    /// Crops <c>[x1..x2, y1..y2]</c> from <paramref name="frame"/>, rotates 90 degrees counter-clockwise when
    /// <c>cropHeight &gt; cropWidth * 0.8</c> (matching <c>cv2.ROTATE_90_COUNTERCLOCKWISE</c>), resizes to
    /// <c>(inputWidth, inputHeight)</c>, and emits a BGR <c>[-1, 1]</c> NCHW tensor.
    /// </summary>
    public static DenseTensor<float> CreateRecognitionInput(
        CapturedFrame frame,
        int x1,
        int y1,
        int x2,
        int y2,
        int inputWidth,
        int inputHeight,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(inputWidth);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(inputHeight);

        var clampedX1 = Math.Clamp(x1, 0, frame.Width - 1);
        var clampedY1 = Math.Clamp(y1, 0, frame.Height - 1);
        var clampedX2 = Math.Clamp(x2, clampedX1 + 1, frame.Width);
        var clampedY2 = Math.Clamp(y2, clampedY1 + 1, frame.Height);
        var cropW = clampedX2 - clampedX1;
        var cropH = clampedY2 - clampedY1;

        var rotateCcw = cropH > cropW * 0.8;
        var orientedW = rotateCcw ? cropH : cropW;
        var orientedH = rotateCcw ? cropW : cropH;

        var pixels = frame.Bgra32.Span;
        var frameWidth = frame.Width;
        var tensor = new DenseTensor<float>([1, 3, inputHeight, inputWidth]);
        var planeSize = inputWidth * inputHeight;
        var buffer = tensor.Buffer.Span;
        // Upstream parseq.py swaps RGB -> BGR via resized[:, :, ::-1]; Bgra32 already stores [B, G, R, A].
        var bPlane = buffer[..planeSize];
        var gPlane = buffer.Slice(planeSize, planeSize);
        var rPlane = buffer.Slice(planeSize * 2, planeSize);

        var scaleX = orientedW / (double)inputWidth;
        var scaleY = orientedH / (double)inputHeight;

        for (var dy = 0; dy < inputHeight; dy++)
        {
            if ((dy & 15) == 0)
                cancellationToken.ThrowIfCancellationRequested();

            var sy = Math.Clamp((dy + 0.5) * scaleY - 0.5, 0, orientedH - 1);
            var y0 = (int)Math.Floor(sy);
            var y1Idx = Math.Min(y0 + 1, orientedH - 1);
            var fy = (float)(sy - y0);
            var wy0 = 1f - fy;
            var dstRow = dy * inputWidth;

            for (var dx = 0; dx < inputWidth; dx++)
            {
                var sx = Math.Clamp((dx + 0.5) * scaleX - 0.5, 0, orientedW - 1);
                var x0 = (int)Math.Floor(sx);
                var x1Idx = Math.Min(x0 + 1, orientedW - 1);
                var fx = (float)(sx - x0);
                var wx0 = 1f - fx;

                float b = 0f, g = 0f, r = 0f;
                SampleCropBgr(pixels, frameWidth, clampedX1, clampedY1, cropW, rotateCcw, x0, y0, wx0 * wy0, ref b, ref g, ref r);
                SampleCropBgr(pixels, frameWidth, clampedX1, clampedY1, cropW, rotateCcw, x1Idx, y0, fx * wy0, ref b, ref g, ref r);
                SampleCropBgr(pixels, frameWidth, clampedX1, clampedY1, cropW, rotateCcw, x0, y1Idx, wx0 * fy, ref b, ref g, ref r);
                SampleCropBgr(pixels, frameWidth, clampedX1, clampedY1, cropW, rotateCcw, x1Idx, y1Idx, fx * fy, ref b, ref g, ref r);

                var dstIndex = dstRow + dx;
                bPlane[dstIndex] = b * Inv127Point5 - 1f;
                gPlane[dstIndex] = g * Inv127Point5 - 1f;
                rPlane[dstIndex] = r * Inv127Point5 - 1f;
            }
        }

        return tensor;
    }

    private static void SamplePaddedRgb(
        ReadOnlySpan<byte> bgra,
        int width,
        int height,
        int x,
        int y,
        float weight,
        ref float r,
        ref float g,
        ref float b)
    {
        if (weight <= 0f || x < 0 || y < 0 || x >= width || y >= height)
            return;

        var offset = (y * width + x) * 4;
        b += bgra[offset] * weight;
        g += bgra[offset + 1] * weight;
        r += bgra[offset + 2] * weight;
    }

    private static void SampleCropBgr(
        ReadOnlySpan<byte> bgra,
        int frameWidth,
        int cropX1,
        int cropY1,
        int cropW,
        bool rotateCcw,
        int orientedX,
        int orientedY,
        float weight,
        ref float b,
        ref float g,
        ref float r)
    {
        if (weight <= 0f)
            return;

        // cv2.ROTATE_90_COUNTERCLOCKWISE maps source (sx, sy) -> dest (dx = sy, dy = cropW - 1 - sx).
        var sx = rotateCcw ? cropW - 1 - orientedY : orientedX;
        var sy = rotateCcw ? orientedX : orientedY;
        var offset = ((cropY1 + sy) * frameWidth + (cropX1 + sx)) * 4;
        b += bgra[offset] * weight;
        g += bgra[offset + 1] * weight;
        r += bgra[offset + 2] * weight;
    }
}
