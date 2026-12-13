using System.Drawing;
using System.Drawing.Imaging;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace KotobaSenpai.Platform.Windows.Ocr.MeikiOcr;

/// <summary>
/// Tensor preparation for the meikiocr models, mirroring the preprocessing steps in <c>ocr.py</c>.
/// Detection letterboxes the whole frame into 960x544; recognition scales each detected line to height 32
/// with a width cap of 960 and zero padding. Both feed the models in BGR order with 0..1 floats.
/// </summary>
internal static class MeikiOcrPreprocessor
{
    internal const int InputDetWidth = 960;
    internal const int InputDetHeight = 544;
    internal const int InputRecHeight = 32;
    internal const int InputRecWidth = 960;

    /// <summary>
    /// Left context added when a decoded line is re-recognized from the original frame. It stays small on purpose: the
    /// first pass already recovered clipped leading strokes, so a wide pad would only pull a neighboring text box or a
    /// dialogue frame border into the crop.
    /// </summary>
    internal const int LineLeftContextPixels = 4;

    /// <summary>Recognition inputs for one batch window plus the mapping back to detection indices.</summary>
    internal sealed record RecognitionBatch(float[][] Tensors, IReadOnlyList<int> ValidIndices, IReadOnlyList<CropMeta> Metadata);

    /// <summary>One line crop already scaled to the recognition input height, before float normalization.</summary>
    internal sealed record RecognitionCrop(byte[] Pixels, int Width, int Height, CropMeta Meta);

    /// <summary>Letterboxes the frame and returns the detection tensor together with the applied scale.</summary>
    internal static (DenseTensor<float> Tensor, float Scale) CreateDetectionInput(Bitmap image, CancellationToken cancellationToken)
    {
        float scale = MathF.Min((float)InputDetWidth / image.Width, (float)InputDetHeight / image.Height);
        int wResized = (int)(image.Width * scale);
        int hResized = (int)(image.Height * scale);
        using var resized = OcrBitmap.Resize(image, wResized, hResized);

        var tensor = new DenseTensor<float>(new[] { 1, 3, InputDetHeight, InputDetWidth });
        var pixels = OcrBitmap.CopyPixels(resized);
        for (int y = 0; y < hResized; y++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (int x = 0; x < wResized; x++)
            {
                var p = (y * wResized + x) * 4;
                tensor[0, 0, y, x] = pixels[p] / 255f; // B (OpenCV BGR order)
                tensor[0, 1, y, x] = pixels[p + 1] / 255f; // G
                tensor[0, 2, y, x] = pixels[p + 2] / 255f; // R
            }
        }
        return (tensor, scale);
    }

    /// <summary>Builds one padded recognition tensor per usable box; returns null when nothing is usable.</summary>
    internal static RecognitionBatch? CreateRecognitionBatch(
        Bitmap image,
        IReadOnlyList<MeikiBox> boxes,
        IReadOnlyList<int> indices,
        CancellationToken cancellationToken)
    {
        var tensors = new List<float[]>();
        var validIndices = new List<int>();
        var metadata = new List<CropMeta>();

        foreach (var index in indices)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var box = boxes[index];
            int width = box.X2 - box.X1, height = box.Y2 - box.Y1;
            if (width <= 0 || height <= 0)
                continue;

            // Keep room for narrow leading strokes clipped by the detector, without pulling in a neighboring text box.
            var left = Math.Max(0, box.X1 - height);
            foreach (var neighbor in boxes)
            {
                if (neighbor.X1 >= box.X1 || neighbor.X2 <= left || neighbor.Y1 >= box.Y2 || neighbor.Y2 <= box.Y1)
                    continue;

                left = Math.Min(box.X1, neighbor.X2);
            }
            box = box with { X1 = left };

            var crop = CreateRecognitionCrop(image, box, cancellationToken);
            tensors.Add(CreateRecognitionTensor(crop, cancellationToken));
            validIndices.Add(index);
            metadata.Add(crop.Meta);
        }

        return tensors.Count == 0 ? null : new RecognitionBatch(tensors.ToArray(), validIndices, metadata);
    }

    /// <summary>Union of a decoded line's character boxes, clamped to the frame.</summary>
    internal static MeikiBox CreateCharUnionBox(IReadOnlyList<MeikiChar> chars, int frameWidth, int frameHeight)
    {
        ArgumentNullException.ThrowIfNull(chars);
        if (chars.Count == 0)
            return new MeikiBox(0, 0, 0, 0);

        int x1 = int.MaxValue, y1 = int.MaxValue, x2 = int.MinValue, y2 = int.MinValue;
        foreach (var character in chars)
        {
            x1 = Math.Min(x1, character.X1);
            y1 = Math.Min(y1, character.Y1);
            x2 = Math.Max(x2, character.X2);
            y2 = Math.Max(y2, character.Y2);
        }

        return new MeikiBox(
            Math.Clamp(x1, 0, frameWidth),
            Math.Clamp(y1, 0, frameHeight),
            Math.Clamp(x2, 0, frameWidth),
            Math.Clamp(y2, 0, frameHeight));
    }

    /// <summary>
    /// Crop box of a decoded line used when it is re-recognized from the original high-resolution frame: the character
    /// union plus <see cref="LineLeftContextPixels"/> of left context, further bounded by
    /// <paramref name="leftNeighbors"/> so a box sitting immediately to the left is never pulled into the crop (the same
    /// protection the first pass applies in <see cref="CreateRecognitionBatch"/>).
    /// </summary>
    internal static MeikiBox CreateLineCropBox(
        IReadOnlyList<MeikiChar> chars,
        int frameWidth,
        int frameHeight,
        IReadOnlyList<MeikiBox>? leftNeighbors = null)
    {
        var box = CreateCharUnionBox(chars, frameWidth, frameHeight);
        if (box.X2 <= box.X1)
            return box;

        var height = Math.Max(1, box.Y2 - box.Y1);
        var left = Math.Clamp(box.X1 - Math.Min(LineLeftContextPixels, Math.Max(1, height / 4)), 0, frameWidth);
        if (leftNeighbors is not null)
        {
            foreach (var neighbor in leftNeighbors)
            {
                if (neighbor.X1 >= box.X1 || neighbor.X2 <= left)
                    continue;
                if (neighbor.Y1 >= box.Y2 || neighbor.Y2 <= box.Y1)
                    continue;

                left = Math.Min(box.X1, neighbor.X2);
            }
        }

        return box with { X1 = left };
    }

    /// <summary>
    /// Crops one box and scales it to the recognition input geometry (height 32, width capped at 960). When
    /// <paramref name="transformCropPixels"/> is supplied it runs on the full-resolution crop first, so contrast
    /// stretching and sharpening see native glyph edges instead of the already-downscaled 32px strip.
    /// </summary>
    internal static RecognitionCrop CreateRecognitionCrop(
        Bitmap image,
        MeikiBox box,
        CancellationToken cancellationToken,
        Action<byte[], int, int>? transformCropPixels = null)
    {
        var rect = Rectangle.Intersect(
            new Rectangle(0, 0, image.Width, image.Height),
            new Rectangle(box.X1, box.Y1, box.X2 - box.X1, box.Y2 - box.Y1));
        if (rect.Width <= 0 || rect.Height <= 0)
            return new RecognitionCrop(Array.Empty<byte>(), 0, 0, new CropMeta(box.X1, box.Y1, box.X2, box.Y2, 0, 0));

        // Horizontal: scale to height 32, width up to 960, then pad to (960,32).
        int newHeight = InputRecHeight;
        float scale = (float)newHeight / rect.Height;
        int newWidth = Math.Max(1, (int)Math.Round(rect.Width * scale));
        if (newWidth > InputRecWidth)
        {
            float scaleW = (float)InputRecWidth / newWidth;
            newWidth = InputRecWidth;
            newHeight = (int)Math.Round(newHeight * scaleW);
        }

        cancellationToken.ThrowIfCancellationRequested();
        using var crop = image.Clone(rect, PixelFormat.Format32bppArgb);
        Bitmap? transformed = null;
        try
        {
            var source = crop;
            if (transformCropPixels is not null)
            {
                var pixels = OcrBitmap.CopyPixels(crop);
                transformCropPixels(pixels, rect.Width, rect.Height);
                transformed = OcrBitmap.FromBgra(pixels, rect.Width, rect.Height);
                source = transformed;
            }

            using var resized = OcrBitmap.Resize(source, newWidth, newHeight);
            return new RecognitionCrop(
                OcrBitmap.CopyPixels(resized),
                newWidth,
                newHeight,
                new CropMeta(rect.X, rect.Y, rect.X + rect.Width, rect.Y + rect.Height, newWidth, newHeight));
        }
        finally
        {
            transformed?.Dispose();
        }
    }

    /// <summary>Normalizes a resized crop into the <c>[3, 32, 960]</c> padded BGR tensor.</summary>
    internal static float[] CreateRecognitionTensor(RecognitionCrop crop, CancellationToken cancellationToken)
    {
        var pixels = crop.Pixels;
        var tensor = new float[3 * InputRecHeight * InputRecWidth];
        for (int y = 0; y < crop.Height; y++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (int x = 0; x < crop.Width; x++)
            {
                var p = (y * crop.Width + x) * 4;
                tensor[y * InputRecWidth + x] = pixels[p] / 255f;
                tensor[InputRecHeight * InputRecWidth + y * InputRecWidth + x] = pixels[p + 1] / 255f;
                tensor[2 * InputRecHeight * InputRecWidth + y * InputRecWidth + x] = pixels[p + 2] / 255f;
            }
        }

        return tensor;
    }

    /// <summary>Stacks per-line tensors into one batch tensor.</summary>
    internal static DenseTensor<float> StackTensors(ReadOnlySpan<float[]> tensors)
    {
        int batch = tensors.Length;
        var result = new DenseTensor<float>(new[] { batch, 3, InputRecHeight, InputRecWidth });
        var flat = result.Buffer.Span;
        for (int i = 0; i < batch; i++)
            tensors[i].CopyTo(flat.Slice(i * 3 * InputRecHeight * InputRecWidth));
        return result;
    }
}
