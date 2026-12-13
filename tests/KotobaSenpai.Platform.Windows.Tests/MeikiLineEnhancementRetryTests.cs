using System.Drawing;
using KotobaSenpai.Platform.Windows.Ocr.MeikiOcr;

namespace KotobaSenpai.Platform.Windows.Tests;

/// <summary>
/// Pixel-enhancement retry rules: pure-managed contrast/unsharp and inverted transforms, the conservative replacement
/// rule, and the zero-overhead skip for confident lines. No ONNX model is needed.
/// </summary>
public sealed class MeikiLineEnhancementRetryTests
{
    [Fact]
    public void Contrast_stretch_maps_percentiles_and_inversion_flips_luminance()
    {
        var (pixels, width, height) = CreateGradient(8, 8);

        Assert.True(MeikiLineEnhancementRetry.TryGetContrastBounds(pixels, width, height, out var low, out var high));
        Assert.Equal(1, low);   // P2 of 64 single-sample bins
        Assert.Equal(62, high); // P98 of 64 single-sample bins

        MeikiLineEnhancementRetry.ApplyContrastStretchAndInvert(pixels, width, height);

        // The 2nd-percentile sample stretches to 0 and inverts to 255; the 98th-percentile sample does the opposite.
        Assert.Equal(255, pixels[1 * 4]);
        Assert.Equal(0, pixels[62 * 4]);
        // Alpha is untouched.
        Assert.Equal(255, pixels[1 * 4 + 3]);
    }

    [Fact]
    public void Unsharp_mask_sharpens_a_local_bright_spot_without_clipping()
    {
        var (pixels, width, height) = CreateUniform(3, 3, 20);
        SetPixel(pixels, width, 1, 1, 60);

        MeikiLineEnhancementRetry.ApplyUnsharpMask(pixels, width, height);

        // Center 60 in a field of 20: blur ~24.4, delta = (60 - 24.4) * 0.6, so the spot gets brighter...
        Assert.True(pixels[(1 * 3 + 1) * 4] > 60, "the unsharp mask must brighten a local maximum");
        // ...while the surrounding samples are pulled down.
        Assert.True(pixels[0] < 20, "the unsharp mask must darken the neighborhood of a local maximum");
    }

    [Fact]
    public void Flat_crops_are_left_untouched_by_both_variants()
    {
        var (pixels, width, height) = CreateUniform(4, 4, 128);
        var snapshot = (byte[])pixels.Clone();

        Assert.False(MeikiLineEnhancementRetry.TryGetContrastBounds(pixels, width, height, out _, out _));
        MeikiLineEnhancementRetry.ApplyContrastStretchAndSharpen(pixels, width, height);
        MeikiLineEnhancementRetry.ApplyContrastStretchAndInvert(pixels, width, height);

        Assert.Equal(snapshot, pixels);
    }

    [Fact]
    public void Confidence_stats_ignore_punctuation_like_the_line_gate()
    {
        MeikiLine line = CreateLine(("あ", 0.90f), ("。", 0.10f), ("い", 0.70f));

        var (mean, min) = MeikiLineEnhancementRetry.ComputeLineConfidence(line.Chars);

        Assert.Equal(0.80f, mean, 3);
        Assert.Equal(0.70f, min, 3);
    }

    [Fact]
    public void Enhancement_requires_strict_confidence_gain_and_character_retention()
    {
        var original = CreateLine(("あ", 0.70f), ("い", 0.70f), ("う", 0.70f), ("え", 0.70f), ("お", 0.70f));

        Assert.True(MeikiLineEnhancementRetry.IsAcceptable(
            original, CreateLine(("あ", 0.78f), ("い", 0.78f), ("う", 0.78f), ("え", 0.78f), ("お", 0.78f))));

        // Mean gain below the 0.05 margin is rejected.
        Assert.False(MeikiLineEnhancementRetry.IsAcceptable(
            original, CreateLine(("あ", 0.74f), ("い", 0.74f), ("う", 0.74f), ("え", 0.74f), ("お", 0.74f))));

        // A higher mean with a lower minimum character confidence is rejected.
        Assert.False(MeikiLineEnhancementRetry.IsAcceptable(
            original, CreateLine(("あ", 0.95f), ("い", 0.95f), ("う", 0.95f), ("え", 0.95f), ("お", 0.60f))));

        // Losing 60% of the characters (5 -> 2) is rejected even though confidence explodes, while the exact 60%
        // boundary (5 -> 3) is still accepted.
        Assert.False(MeikiLineEnhancementRetry.IsAcceptable(
            original, CreateLine(("あ", 0.95f), ("い", 0.95f))));
        Assert.True(MeikiLineEnhancementRetry.IsAcceptable(
            original, CreateLine(("あ", 0.95f), ("い", 0.95f), ("う", 0.95f))));
        // Empty candidates are rejected.
        Assert.False(MeikiLineEnhancementRetry.IsAcceptable(original, CreateLine()));
    }

    [Fact]
    public void Confident_lines_trigger_no_enhancement_work()
    {
        MeikiLine confident = CreateLine(("あ", 0.92f), ("い", 0.90f));

        Assert.Empty(MeikiLineEnhancementRetry.SelectUncertainLineIndices([confident]));

        using var image = new Bitmap(4, 4);
        Assert.Empty(MeikiLineEnhancementRetry.BuildEnhancedCrops(image, [confident], [], CancellationToken.None));
    }

    [Fact]
    public void Uncertain_lines_are_ordered_by_confidence_and_capped_per_frame()
    {
        var lines = new List<MeikiLine>();
        for (var index = 0; index < 8; index++)
            lines.Add(CreateLine(("あ", 0.50f + index * 0.02f)));

        var selected = MeikiLineEnhancementRetry.SelectUncertainLineIndices(lines);

        Assert.Equal(MeikiLineEnhancementRetry.MaxEnhancedLinesPerFrame, selected.Count);
        Assert.Equal([0, 1, 2, 3, 4, 5], selected);
    }

    [Fact]
    public void Both_enhancement_variants_are_built_for_each_selected_line()
    {
        using var image = CreateFrame(120, 40);
        MeikiLine uncertain = CreateLine(("あ", 0.50f));

        var crops = MeikiLineEnhancementRetry.BuildEnhancedCrops(image, [uncertain], [0], CancellationToken.None);

        Assert.Equal(2, crops.Count);
        Assert.All(crops, crop => Assert.Equal(0, crop.LineIndex));
        Assert.Equal(
            [MeikiLineEnhancementRetry.EnhancementVariant.ContrastSharpen, MeikiLineEnhancementRetry.EnhancementVariant.ContrastInverted],
            crops.Select(crop => crop.Variant));
        Assert.All(crops, crop => Assert.Equal(3 * 32 * 960, crop.Tensor.Length));
        Assert.NotEqual(crops[0].Tensor, crops[1].Tensor);
    }

    [Fact]
    public void Contrast_work_is_applied_to_the_native_crop_before_the_32px_downscale()
    {
        using var image = CreateFrame(120, 80);
        int transformWidth = 0, transformHeight = 0;

        var crop = MeikiOcrPreprocessor.CreateRecognitionCrop(
            image,
            new MeikiBox(10, 10, 90, 50),
            CancellationToken.None,
            (pixels, width, height) =>
            {
                transformWidth = width;
                transformHeight = height;
                Assert.Equal(width * height * 4, pixels.Length);
            });

        // The transform saw the 80x40 native crop, not the 64x32 recognition strip.
        Assert.Equal(80, transformWidth);
        Assert.Equal(40, transformHeight);
        Assert.Equal(64, crop.Width);
        Assert.Equal(32, crop.Height);
    }

    private static MeikiLine CreateLine(params (string Text, float Conf)[] characters)
    {
        var chars = new List<MeikiChar>(characters.Length);
        for (var index = 0; index < characters.Length; index++)
        {
            var x = 10 + index * 20;
            chars.Add(new MeikiChar(characters[index].Text[0], x, 10, x + 20, 30, characters[index].Conf));
        }

        return new MeikiLine(new string(chars.Select(character => character.Char).ToArray()), chars);
    }

    private static (byte[] Pixels, int Width, int Height) CreateGradient(int width, int height)
    {
        var pixels = new byte[width * height * 4];
        for (var index = 0; index < width * height; index++)
        {
            var value = (byte)index;
            var offset = index * 4;
            pixels[offset] = value;
            pixels[offset + 1] = value;
            pixels[offset + 2] = value;
            pixels[offset + 3] = 255;
        }

        return (pixels, width, height);
    }

    private static (byte[] Pixels, int Width, int Height) CreateUniform(int width, int height, byte value)
    {
        var pixels = new byte[width * height * 4];
        for (var index = 0; index < width * height; index++)
        {
            var offset = index * 4;
            pixels[offset] = value;
            pixels[offset + 1] = value;
            pixels[offset + 2] = value;
            pixels[offset + 3] = 255;
        }

        return (pixels, width, height);
    }

    private static void SetPixel(byte[] pixels, int width, int x, int y, byte value)
    {
        var offset = (y * width + x) * 4;
        pixels[offset] = value;
        pixels[offset + 1] = value;
        pixels[offset + 2] = value;
    }

    private static Bitmap CreateFrame(int width, int height)
    {
        var frame = new Bitmap(width, height);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
                frame.SetPixel(x, y, Color.FromArgb(255, 30 + x * 2 % 200, 60, 90));
        }

        return frame;
    }
}
