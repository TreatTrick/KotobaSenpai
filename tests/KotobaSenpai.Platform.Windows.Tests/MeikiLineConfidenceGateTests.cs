using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.Ocr;
using KotobaSenpai.Platform.Windows.Ocr.MeikiOcr;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace KotobaSenpai.Platform.Windows.Tests;

public sealed class MeikiLineConfidenceGateTests
{
    [Fact]
    public void Decoder_preserves_raw_confidence_on_punctuation_while_applying_factor_to_nms()
    {
        var labels = new DenseTensor<int>(new[] { 1, 2 });
        var boxes = new DenseTensor<float>(new[] { 1, 2, 4 });
        var scores = new DenseTensor<float>(new[] { 1, 2 });

        // Overlapping punctuation '、' (raw 0.90) vs kana 'あ' (raw 0.80):
        // With punctConfFactor = 0.2, NMS scores are 0.18 vs 0.80 so 'あ' wins;
        // add a separate non-overlapping '。' (raw 0.85) to assert raw conf is preserved on MeikiChar.
        labels[0, 0] = '、';
        boxes[0, 0, 0] = 10; boxes[0, 0, 1] = 2; boxes[0, 0, 2] = 26; boxes[0, 0, 3] = 28;
        scores[0, 0] = 0.90f;

        labels[0, 1] = 'あ';
        boxes[0, 1, 0] = 11; boxes[0, 1, 1] = 2; boxes[0, 1, 2] = 27; boxes[0, 1, 3] = 28;
        scores[0, 1] = 0.80f;

        var lines = MeikiOcrResultDecoder.Decode(
            [labels], [boxes], [scores],
            validIndices: [0],
            metadata: [new CropMeta(0, 0, 100, 32, 100, 32)],
            lineCount: 1,
            recognitionThreshold: 0.2f,
            punctuationConfFactor: 0.2f);

        var line = Assert.Single(lines);
        Assert.Equal("あ", line.Text);
        Assert.Equal(0.80f, line.Chars[0].Conf, 3);

        // Now decode a non-overlapping quoted character '「あ」' with punctConfFactor = 0.2.
        var labels2 = new DenseTensor<int>(new[] { 1, 3 });
        var boxes2 = new DenseTensor<float>(new[] { 1, 3, 4 });
        var scores2 = new DenseTensor<float>(new[] { 1, 3 });
        labels2[0, 0] = '「'; boxes2[0, 0, 0] = 5; boxes2[0, 0, 1] = 2; boxes2[0, 0, 2] = 15; boxes2[0, 0, 3] = 28; scores2[0, 0] = 0.88f;
        labels2[0, 1] = 'あ'; boxes2[0, 1, 0] = 20; boxes2[0, 1, 1] = 2; boxes2[0, 1, 2] = 40; boxes2[0, 1, 3] = 28; scores2[0, 1] = 0.92f;
        labels2[0, 2] = '」'; boxes2[0, 2, 0] = 45; boxes2[0, 2, 1] = 2; boxes2[0, 2, 2] = 55; boxes2[0, 2, 3] = 28; scores2[0, 2] = 0.86f;

        var quoted = Assert.Single(MeikiOcrResultDecoder.Decode(
            [labels2], [boxes2], [scores2],
            validIndices: [0],
            metadata: [new CropMeta(0, 0, 100, 32, 100, 32)],
            lineCount: 1,
            recognitionThreshold: 0.2f,
            punctuationConfFactor: 0.2f));

        Assert.Equal("「あ」", quoted.Text);
        Assert.Equal(0.88f, quoted.Chars[0].Conf, 3);
        Assert.Equal(0.92f, quoted.Chars[1].Conf, 3);
        Assert.Equal(0.86f, quoted.Chars[2].Conf, 3);
    }

    [Fact]
    public void Line_gate_rejects_ghost_lines_with_low_mean_or_low_max_confidence()
    {
        var lowMeanLine = new MeikiLine("あいう",
        [
            new MeikiChar('あ', 0, 0, 20, 20, 0.72f),
            new MeikiChar('い', 20, 0, 40, 20, 0.30f),
            new MeikiChar('う', 40, 0, 60, 20, 0.35f),
        ]);
        var lowMaxLine = new MeikiLine("えおか",
        [
            new MeikiChar('え', 0, 30, 20, 50, 0.60f),
            new MeikiChar('お', 20, 30, 40, 50, 0.62f),
            new MeikiChar('か', 40, 30, 60, 50, 0.65f),
        ]);

        var (surviving, rejectedLines, _) = MeikiLineConfidenceGate.Filter([lowMeanLine, lowMaxLine]);

        Assert.Empty(surviving);
        Assert.Equal(2, rejectedLines);
    }

    [Fact]
    public void Line_gate_rejects_low_confidence_short_fragments_and_punctuation_only_fragments()
    {
        var lowShortFragment = new MeikiLine("あ", [new MeikiChar('あ', 0, 0, 20, 20, 0.70f)]);
        var punctuationOnlyFragment = new MeikiLine("、。",
        [
            new MeikiChar('、', 0, 0, 10, 20, 0.90f),
            new MeikiChar('。', 10, 0, 20, 20, 0.90f),
        ]);
        var validShortWord = new MeikiLine("金額",
        [
            new MeikiChar('金', 0, 30, 20, 50, 0.85f),
            new MeikiChar('額', 20, 30, 40, 50, 0.88f),
        ]);
        var validQuotedSingle = new MeikiLine("「あ」",
        [
            new MeikiChar('「', 0, 60, 10, 80, 0.85f),
            new MeikiChar('あ', 10, 60, 30, 80, 0.85f),
            new MeikiChar('」', 30, 60, 40, 80, 0.85f),
        ]);

        var (surviving, rejectedLines, _) = MeikiLineConfidenceGate.Filter(
            [lowShortFragment, punctuationOnlyFragment, validShortWord, validQuotedSingle]);

        Assert.Equal(2, rejectedLines);
        Assert.Equal(["金額", "「あ」"], surviving.Select(l => l.Text));
    }

    [Fact]
    public void Line_gate_strips_malformed_low_confidence_chars_while_exempting_valid_thin_and_wide_glyphs()
    {
        var lineWithMalformedNoise = new MeikiLine("あ亜",
        [
            new MeikiChar('あ', 0, 0, 20, 20, 0.90f),
            // Aspect ratio 120 / 10 = 12.0 > 4.5 with low confidence 0.50 -> stripped.
            new MeikiChar('亜', 20, 0, 140, 10, 0.50f),
        ]);
        var lineWithExemptWideGlyph = new MeikiLine("一ー…",
        [
            new MeikiChar('一', 0, 30, 60, 10, 0.65f),
            new MeikiChar('ー', 65, 30, 125, 10, 0.65f),
            new MeikiChar('…', 130, 30, 190, 10, 0.65f),
        ]);
        // Wait: lineWithExemptWideGlyph meanConf is 0.65 (non-punct) and maxConf is 0.65 (< 0.68), so boost one glyph to 0.72.
        lineWithExemptWideGlyph = new MeikiLine("一ー…",
        [
            new MeikiChar('一', 0, 30, 60, 38, 0.72f),
            new MeikiChar('ー', 65, 30, 125, 38, 0.64f),
            new MeikiChar('…', 130, 30, 190, 38, 0.64f),
        ]);

        var (surviving, rejectedLines, rejectedMalformed) = MeikiLineConfidenceGate.Filter(
            [lineWithMalformedNoise, lineWithExemptWideGlyph]);

        // After stripping '亜', line 1 has only 1 char 'あ' with conf 0.90 >= 0.75 -> survives as "あ".
        Assert.Equal(0, rejectedLines);
        Assert.Equal(1, rejectedMalformed);
        Assert.Equal(["あ", "一ー…"], surviving.Select(l => l.Text));
    }

    [Fact]
    public void Core_ocr_word_validates_confidence_and_ocr_line_computes_aggregates()
    {
        var defaultWord = new OcrWord("日", new ScreenRect(0, 0, 20, 20));
        Assert.Equal(1.0f, defaultWord.Confidence);

        Assert.Throws<ArgumentOutOfRangeException>(() => new OcrWord("日", new ScreenRect(0, 0, 20, 20), -0.01f));
        Assert.Throws<ArgumentOutOfRangeException>(() => new OcrWord("日", new ScreenRect(0, 0, 20, 20), 1.01f));
        Assert.Throws<ArgumentOutOfRangeException>(() => new OcrWord("日", new ScreenRect(0, 0, 20, 20), float.NaN));

        var emptyLine = new OcrLine([]);
        Assert.Equal(0f, emptyLine.MeanConfidence);
        Assert.Equal(0f, emptyLine.MinConfidence);
        Assert.Equal(0f, emptyLine.MaxConfidence);

        var line = new OcrLine(
        [
            new OcrWord("本", new ScreenRect(0, 0, 20, 20), 0.60f),
            new OcrWord("日", new ScreenRect(20, 0, 20, 20), 0.90f),
        ]);
        Assert.Equal(0.75f, line.MeanConfidence, 3);
        Assert.Equal(0.60f, line.MinConfidence, 3);
        Assert.Equal(0.90f, line.MaxConfidence, 3);
    }
}
