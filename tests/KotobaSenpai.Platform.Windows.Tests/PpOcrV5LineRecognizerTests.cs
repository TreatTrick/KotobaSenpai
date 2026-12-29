using System.Drawing;
using Microsoft.ML.OnnxRuntime;
using KotobaSenpai.Platform.Windows.Ocr.MeikiOcr;

namespace KotobaSenpai.Platform.Windows.Tests;

/// <summary>
/// PP-OCRv5 fallback contract: optional-asset loading without throwing, the <c>[1, 3, 48, W]</c> BGR
/// <c>[-1, 1]</c> tensor, and greedy CTC decoding for both probability and logit outputs and both vocabulary layouts.
/// The ONNX model is not in git: the real-model test runs only after <c>scripts/Prepare-PpOcrV5.ps1</c> has prepared the
/// pinned assets, and is skipped in a clean CI checkout.
/// </summary>
public sealed class PpOcrV5LineRecognizerTests
{
    [Fact]
    public void Ctc_decoder_preserves_non_bmp_vocabulary_entries_and_skips_lone_surrogates()
    {
        // Valid supplementary-plane CJK extension entries must be preserved as single Unicode scalar values,
        // while malformed lone surrogates remain filtered out.
        string[] dictionary = ["あ", "𬉼", "\uD842", "い"];
        var probabilities = new float[4 * 5];
        SetRow(probabilities, 0, 5, [0.02f, 0.90f, 0.02f, 0.02f, 0.02f]); // あ
        SetRow(probabilities, 1, 5, [0.02f, 0.02f, 0.90f, 0.02f, 0.02f]); // 𬉼 -> preserved
        SetRow(probabilities, 2, 5, [0.02f, 0.02f, 0.02f, 0.90f, 0.02f]); // lone surrogate -> dropped
        SetRow(probabilities, 3, 5, [0.02f, 0.02f, 0.02f, 0.02f, 0.80f]); // い

        var result = PpOcrV5LineRecognizer.DecodeCtc(probabilities, 4, 5, dictionary);

        Assert.Equal("あ𬉼い", result.Text);
        Assert.Equal(["あ", "𬉼", "い"], result.Chars.Select(character => character.Text));
    }

    [RequiresAssetsFact(TestAssetRequirement.PpOcrV5)]
    [Trait("Category", "RequiresAssets")]
    public void Real_model_reads_japanese_lines_from_the_golden_fixture()
    {
        var modelDirectory = TestAssetLocator.TryResolvePpOcrV5ModelDirectory();
        Assert.True(TestAssetLocator.HasPpOcrV5Assets(modelDirectory),
            $"Expected PP-OCRv5 assets in '{modelDirectory ?? "<missing>"}'. Run scripts/Prepare-PpOcrV5.ps1.");

        using var recognizer = PpOcrV5LineRecognizer.TryOpen(modelDirectory!, logger: null);
        Assert.NotNull(recognizer);
        using var frame = new Bitmap(Path.Combine(AppContext.BaseDirectory, "Fixtures", "meikiocr-leading-stroke.png"));
        using var options = new RunOptions();

        var first = recognizer!.Recognize(frame, new MeikiBox(0, 24, 120, 64), options, CancellationToken.None);
        var second = recognizer.Recognize(frame, new MeikiBox(10, 118, 200, 160), options, CancellationToken.None);

        Assert.NotNull(first);
        Assert.Equal("金額", first!.Text);
        Assert.True(first.MeanConfidence > 0.9f, $"expected a confident result, got {first.MeanConfidence}");
        Assert.NotNull(second);
        Assert.Equal("頭を垂れる", second!.Text);
        Assert.All(first.Chars, character => Assert.True(System.Text.Rune.TryGetRuneAt(character.Text, 0, out _)));
    }

    [Fact]
    public void Missing_optional_assets_disable_the_fallback_without_throwing()
    {
        var directory = CreateTempDirectory();
        try
        {
            Assert.Null(PpOcrV5LineRecognizer.TryOpen(directory, logger: null));

            // A model without its character table must be just as harmless.
            File.WriteAllBytes(Path.Combine(directory, PpOcrV5LineRecognizer.ModelFileName), [0, 1, 2, 3]);
            Assert.Null(PpOcrV5LineRecognizer.TryOpen(directory, logger: null));

            // ... and so must a character table without its model.
            File.Delete(Path.Combine(directory, PpOcrV5LineRecognizer.ModelFileName));
            File.WriteAllText(Path.Combine(directory, PpOcrV5LineRecognizer.DictionaryFileName), "あ\nい\n");
            Assert.Null(PpOcrV5LineRecognizer.TryOpen(directory, logger: null));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Unusable_optional_model_is_reported_as_disabled_instead_of_throwing()
    {
        var directory = CreateTempDirectory();
        try
        {
            File.WriteAllBytes(Path.Combine(directory, PpOcrV5LineRecognizer.ModelFileName), [1, 2, 3, 4]);
            File.WriteAllText(Path.Combine(directory, PpOcrV5LineRecognizer.DictionaryFileName), "あ\nい\n");

            Assert.Null(PpOcrV5LineRecognizer.TryOpen(directory, logger: null));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Narrow_crops_are_padded_to_the_minimum_width_instead_of_stretched()
    {
        using var frame = new Bitmap(120, 60);
        using (var graphics = Graphics.FromImage(frame))
            graphics.Clear(Color.FromArgb(255, 0, 0));

        // A 16x32 crop scaled to height 48 is only 24px wide: the glyph must keep its aspect ratio and be padded instead.
        var tensor = PpOcrV5LineRecognizer.CreateInputTensor(
            frame, new MeikiBox(10, 0, 26, 32), CancellationToken.None);

        Assert.Equal([1, 3, 48, 48], tensor.Dimensions.ToArray());
        Assert.Equal(1f, tensor[0, 2, 0, 23], 3);
        Assert.Equal(0f, tensor[0, 2, 0, 24], 3);
        Assert.Equal(0f, tensor[0, 2, 0, 47], 3);
    }

    [Fact]
    public void Whitespace_is_dropped_before_the_fallback_gates_run()
    {
        var withSpaces = new PpOcrV5LineResult(
            "あ い",
            [new PpOcrV5Char("あ", 0.90f), new PpOcrV5Char(" ", 0.90f), new PpOcrV5Char("い", 0.80f)],
            0.90f);

        var cleaned = PpOcrV5LineRecognizer.WithoutWhitespace(withSpaces);

        Assert.Equal("あい", cleaned.Text);
        Assert.Equal(2, cleaned.Chars.Count);
        Assert.Equal(0.85f, cleaned.MeanConfidence, 3);
        // Nothing to drop: the same instance comes back untouched.
        Assert.Same(cleaned, PpOcrV5LineRecognizer.WithoutWhitespace(cleaned));
    }

    [Fact]
    public void Input_tensor_uses_bgr_order_minus_one_to_one_normalization_and_right_padding()
    {
        using var frame = new Bitmap(120, 60);
        using (var graphics = Graphics.FromImage(frame))
            graphics.Clear(Color.FromArgb(255, 0, 0));

        var tensor = PpOcrV5LineRecognizer.CreateInputTensor(
            frame, new MeikiBox(10, 0, 58, 48), CancellationToken.None);

        // 48x48 crop: height 48, width 48 padded up to the next multiple of 32.
        Assert.Equal([1, 3, 48, 64], tensor.Dimensions.ToArray());
        // Opaque red: B -> -1, G -> -1, R -> +1.
        Assert.Equal(-1f, tensor[0, 0, 0, 0], 3);
        Assert.Equal(-1f, tensor[0, 1, 0, 0], 3);
        Assert.Equal(1f, tensor[0, 2, 0, 0], 3);
        // Right-side padding stays at the normalized neutral value (0 maps to 127.5 gray).
        Assert.Equal(0f, tensor[0, 0, 0, 48], 3);
        Assert.Equal(0f, tensor[0, 2, 47, 63], 3);
    }

    [Fact]
    public void Ctc_decoder_collapses_repeats_drops_blanks_and_handles_a_short_vocabulary()
    {
        string[] dictionary = ["あ", "い", "う"];
        // Vocabulary is dictionary.Length + 1 = 4: index 0 is blank, 1..3 map to the dictionary.
        var probabilities = new float[4 * 4];
        SetRow(probabilities, 0, 4, [0.05f, 0.90f, 0.03f, 0.02f]); // あ
        SetRow(probabilities, 1, 4, [0.05f, 0.85f, 0.05f, 0.05f]); // あ again -> collapsed
        SetRow(probabilities, 2, 4, [0.90f, 0.04f, 0.03f, 0.03f]); // blank
        SetRow(probabilities, 3, 4, [0.05f, 0.05f, 0.70f, 0.20f]); // い

        var result = PpOcrV5LineRecognizer.DecodeCtc(probabilities, 4, 4, dictionary);

        Assert.Equal("あい", result.Text);
        Assert.Equal(2, result.Chars.Count);
        Assert.Equal("あ", result.Chars[0].Text);
        Assert.Equal(0.90f, result.Chars[0].Conf, 3);
        Assert.Equal("い", result.Chars[1].Text);
        Assert.Equal(0.70f, result.Chars[1].Conf, 3);
        Assert.Equal(0.80f, result.MeanConfidence, 3);
    }

    [Fact]
    public void Ctc_decoder_softmaxes_logits_before_decoding()
    {
        string[] dictionary = ["あ", "い", "う"];
        var logits = new float[4 * 4];
        SetRow(logits, 0, 4, [0f, 5f, 0f, 0f]); // あ
        SetRow(logits, 1, 4, [0f, 5f, 0f, 0f]); // collapsed
        SetRow(logits, 2, 4, [5f, 0f, 0f, 0f]); // blank
        SetRow(logits, 3, 4, [0f, 0f, 5f, 0f]); // い

        var result = PpOcrV5LineRecognizer.DecodeCtc(logits, 4, 4, dictionary);

        Assert.Equal("あい", result.Text);
        Assert.Equal(2, result.Chars.Count);
        // Softmax(5) over one-hot-ish logits is close to 1.
        Assert.True(result.MeanConfidence > 0.95f, $"expected a near-certain mean, got {result.MeanConfidence}");
    }

    [Fact]
    public void Ctc_decoder_maps_a_trailing_space_class_when_the_vocabulary_has_one()
    {
        string[] dictionary = ["あ", "い", "う"];
        // Vocabulary is dictionary.Length + 2 = 5: index 4 is the extra trailing space class.
        var probabilities = new float[2 * 5];
        SetRow(probabilities, 0, 5, [0.02f, 0.90f, 0.02f, 0.02f, 0.04f]);
        SetRow(probabilities, 1, 5, [0.02f, 0.02f, 0.02f, 0.02f, 0.92f]);

        var result = PpOcrV5LineRecognizer.DecodeCtc(probabilities, 2, 5, dictionary);

        Assert.Equal("あ ", result.Text);
        Assert.Equal(" ", result.Chars[1].Text);
        Assert.Equal(0.92f, result.Chars[1].Conf, 3);
    }

    [Fact]
    public void Ctc_decoder_ignores_indices_outside_the_vocabulary()
    {
        string[] dictionary = ["あ", "い", "う"];
        // Vocabulary is 6 wide while the dictionary only covers indices 1..3 and the space class at 4.
        var probabilities = new float[2 * 6];
        SetRow(probabilities, 0, 6, [0.02f, 0.02f, 0.02f, 0.02f, 0.02f, 0.90f]);
        SetRow(probabilities, 1, 6, [0.02f, 0.90f, 0.02f, 0.02f, 0.02f, 0.04f]);

        var result = PpOcrV5LineRecognizer.DecodeCtc(probabilities, 2, 6, dictionary);

        Assert.Equal("あ", result.Text);
        Assert.Single(result.Chars);
    }

    [Fact]
    public void Ctc_decoder_returns_an_empty_result_for_degenerate_input()
    {
        string[] dictionary = ["あ", "い", "う"];

        Assert.Equal("", PpOcrV5LineRecognizer.DecodeCtc([], 0, 4, dictionary).Text);
        Assert.Equal("", PpOcrV5LineRecognizer.DecodeCtc(new float[4], 1, 4, dictionary).Text);
        Assert.Equal(0f, PpOcrV5LineRecognizer.DecodeCtc(new float[4], 1, 4, dictionary).MeanConfidence);
        // A buffer shorter than timeSteps x classes is rejected instead of reading out of bounds.
        Assert.Equal(string.Empty, PpOcrV5LineRecognizer.DecodeCtc(new float[2], 4, 4, dictionary).Text);
    }

    private static void SetRow(float[] buffer, int row, int classes, float[] values)
    {
        Assert.Equal(classes, values.Length);
        for (var index = 0; index < classes; index++)
            buffer[row * classes + index] = values[index];
    }

    private static string CreateTempDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), "ppocrv5-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }

    private static string ResolveModelDirectory()
    {
        var overrideDirectory = Environment.GetEnvironmentVariable("KOTOBA_MEIKIOCR_MODEL_DIR");
        return string.IsNullOrWhiteSpace(overrideDirectory)
            ? Path.Combine(AppContext.BaseDirectory, "Models")
            : overrideDirectory;
    }
}
