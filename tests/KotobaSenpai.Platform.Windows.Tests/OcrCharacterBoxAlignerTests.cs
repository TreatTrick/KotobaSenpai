using KotobaSenpai.Platform.Windows.Ocr.MeikiOcr;

namespace KotobaSenpai.Platform.Windows.Tests;

/// <summary>
/// Dynamic-programming character-box alignment for the PP-OCRv5 fallback: substitutions reuse the original box,
/// deletions drop the stale box, insertions interpolate a clamped non-zero box, and the result stays monotonic.
/// </summary>
public sealed class OcrCharacterBoxAlignerTests
{
    [Fact]
    public void Substitution_reuses_the_original_pixel_box()
    {
        MeikiChar[] original =
        [
            new('あ', 0, 0, 20, 20, 0.70f),
            new('い', 20, 0, 40, 20, 0.70f),
        ];
        PpOcrV5Char[] replacement = [new('あ', 0.90f), new('う', 0.85f)];

        var aligned = OcrCharacterBoxAligner.Align(original, replacement, new MeikiBox(0, 0, 40, 20));

        Assert.Equal(2, aligned.Count);
        Assert.Equal('あ', aligned[0].Char);
        Assert.Equal(new MeikiChar('あ', 0, 0, 20, 20, 0.90f), aligned[0]);
        Assert.Equal('う', aligned[1].Char);
        Assert.Equal(new MeikiChar('う', 20, 0, 40, 20, 0.85f), aligned[1]);
    }

    [Fact]
    public void Deletion_drops_the_stale_character_box()
    {
        MeikiChar[] original =
        [
            new('あ', 0, 0, 20, 20, 0.70f),
            new('い', 20, 0, 40, 20, 0.70f),
            new('う', 40, 0, 60, 20, 0.70f),
        ];
        PpOcrV5Char[] replacement = [new('あ', 0.90f), new('う', 0.80f)];

        var aligned = OcrCharacterBoxAligner.Align(original, replacement, new MeikiBox(0, 0, 60, 20));

        Assert.Equal(2, aligned.Count);
        Assert.Equal(new MeikiChar('あ', 0, 0, 20, 20, 0.90f), aligned[0]);
        // The unmatched 'い' box disappears while 'う' keeps its own pixel box.
        Assert.Equal(new MeikiChar('う', 40, 0, 60, 20, 0.80f), aligned[1]);
    }

    [Fact]
    public void Insertion_interpolates_a_non_zero_monotonic_box_between_neighbors()
    {
        MeikiChar[] original =
        [
            new('あ', 0, 0, 20, 20, 0.70f),
            new('い', 20, 0, 40, 20, 0.70f),
        ];
        PpOcrV5Char[] replacement = [new('あ', 0.90f), new('う', 0.80f), new('い', 0.90f)];

        var aligned = OcrCharacterBoxAligner.Align(original, replacement, new MeikiBox(0, 0, 40, 20));

        Assert.Equal(3, aligned.Count);
        Assert.Equal("あうい", new string(aligned.Select(character => character.Char).ToArray()));
        Assert.Equal('う', aligned[1].Char);
        Assert.True(aligned[1].X2 > aligned[1].X1, "inserted boxes must have non-zero width");
        Assert.True(aligned[1].Y2 > aligned[1].Y1, "inserted boxes must have non-zero height");
        AssertMonotonic(aligned);
    }

    [Fact]
    public void Leading_and_trailing_insertions_stay_inside_the_line_box()
    {
        MeikiChar[] original =
        [
            new('あ', 50, 0, 70, 20, 0.70f),
            new('い', 70, 0, 90, 20, 0.70f),
        ];
        PpOcrV5Char[] replacement = [new('う', 0.80f), new('あ', 0.90f), new('い', 0.90f), new('え', 0.80f)];
        var lineBox = new MeikiBox(50, 0, 90, 20);

        var aligned = OcrCharacterBoxAligner.Align(original, replacement, lineBox);

        Assert.Equal(4, aligned.Count);
        Assert.All(aligned, character =>
        {
            Assert.InRange(character.X1, lineBox.X1, lineBox.X2 - 1);
            Assert.InRange(character.X2, lineBox.X1 + 1, lineBox.X2);
            Assert.True(character.X2 > character.X1, "every box must have non-zero width");
        });
        AssertMonotonic(aligned);
    }

    [Fact]
    public void Multi_character_insertions_are_spread_between_their_neighbors()
    {
        MeikiChar[] original =
        [
            new('あ', 0, 0, 20, 20, 0.70f),
            new('ん', 60, 0, 80, 20, 0.70f),
        ];
        PpOcrV5Char[] replacement =
        [
            new('あ', 0.90f), new('い', 0.80f), new('う', 0.80f), new('え', 0.80f), new('ん', 0.90f),
        ];

        var aligned = OcrCharacterBoxAligner.Align(original, replacement, new MeikiBox(0, 0, 80, 20));

        Assert.Equal(5, aligned.Count);
        Assert.All(aligned, character => Assert.True(character.X2 > character.X1));
        AssertMonotonic(aligned);
        // The three inserted boxes fill the 20..60 gap evenly at their own (10px) slot width, so they neither overlap
        // each other nor spill into the 'ん' anchor.
        Assert.Equal([25, 35, 45], aligned.Skip(1).Take(3).Select(character => character.X1));
        Assert.All(aligned, character => Assert.InRange(character.X2, character.X1 + 1, 80));
    }

    [Fact]
    public void Insertion_between_narrow_neighbors_stays_monotonic_and_does_not_cover_them()
    {
        // Four 24px kanji set the median width while the two narrow kana that receive the insertion are only 10px wide,
        // and their boxes touch. A full median-width box would start left of 'あ' (98 < 100) and cover 'い' entirely.
        MeikiChar[] original =
        [
            new('あ', 100, 0, 110, 20, 0.70f),
            new('い', 110, 0, 120, 20, 0.70f),
            new('か', 120, 0, 144, 20, 0.70f),
            new('き', 144, 0, 168, 20, 0.70f),
            new('く', 168, 0, 192, 20, 0.70f),
            new('け', 192, 0, 216, 20, 0.70f),
        ];
        PpOcrV5Char[] replacement =
        [
            new('あ', 0.90f), new('ん', 0.80f), new('い', 0.90f), new('か', 0.90f),
            new('き', 0.90f), new('く', 0.90f), new('け', 0.90f),
        ];

        var aligned = OcrCharacterBoxAligner.Align(original, replacement, new MeikiBox(100, 0, 216, 20));

        Assert.Equal(7, aligned.Count);
        AssertMonotonic(aligned);
        var inserted = aligned[1];
        Assert.Equal('ん', inserted.Char);
        Assert.InRange(inserted.X1, 100, 109);
        Assert.True(inserted.X2 > inserted.X1, "inserted box must not collapse");
        Assert.True(inserted.X2 < 120, "inserted box must not cover the whole 'い' box");
    }

    [Fact]
    public void Two_insertions_in_a_two_pixel_gap_stay_monotonic_even_with_a_padded_line_box()
    {
        // The narrow kana touch ([100,102] / [102,104]) while four 24px kanji set the median width, and the PP-OCRv5
        // path hands in a line box padded 4px to the left. Without anchoring the clamp on the neighbors, the first
        // inserted box would start at 98, left of 'あ' (100), breaking left-to-right order.
        MeikiChar[] original =
        [
            new('あ', 100, 0, 102, 20, 0.70f),
            new('い', 102, 0, 104, 20, 0.70f),
            new('か', 104, 0, 128, 20, 0.70f),
            new('き', 128, 0, 152, 20, 0.70f),
            new('く', 152, 0, 176, 20, 0.70f),
            new('け', 176, 0, 200, 20, 0.70f),
        ];
        PpOcrV5Char[] replacement =
        [
            new('あ', 0.90f), new('ん', 0.80f), new('っ', 0.80f), new('い', 0.90f), new('か', 0.90f),
            new('き', 0.90f), new('く', 0.90f), new('け', 0.90f),
        ];

        var aligned = OcrCharacterBoxAligner.Align(original, replacement, new MeikiBox(96, 0, 200, 20));

        Assert.Equal(8, aligned.Count);
        AssertMonotonic(aligned);
        Assert.Equal(new MeikiChar('あ', 100, 0, 102, 20, 0.90f), aligned[0]);
        Assert.All(new[] { aligned[1], aligned[2] }, inserted =>
        {
            Assert.True(inserted.X1 >= 100, $"inserted X1 {inserted.X1} must not start left of 'あ'");
            Assert.True(inserted.X2 > inserted.X1, "inserted box must not collapse");
            Assert.True(inserted.X2 <= 102, "inserted box must not cover the whole 'い' box");
        });
    }

    [Fact]
    public void Empty_replacement_text_keeps_the_original_characters()
    {
        MeikiChar[] original = [new('あ', 0, 0, 20, 20, 0.70f)];

        var aligned = OcrCharacterBoxAligner.Align(original, [], new MeikiBox(0, 0, 20, 20));

        Assert.Same(original, aligned);
    }

    [Fact]
    public void Empty_original_boxes_are_synthesized_inside_the_line_box()
    {
        PpOcrV5Char[] replacement = [new('あ', 0.90f), new('い', 0.90f)];

        var aligned = OcrCharacterBoxAligner.Align([], replacement, new MeikiBox(10, 5, 50, 25));

        Assert.Equal(2, aligned.Count);
        Assert.All(aligned, character =>
        {
            Assert.InRange(character.X1, 10, 49);
            Assert.True(character.X2 > character.X1);
        });
        AssertMonotonic(aligned);
    }

    private static void AssertMonotonic(IReadOnlyList<MeikiChar> characters)
    {
        for (var index = 1; index < characters.Count; index++)
        {
            Assert.True(
                characters[index].X1 >= characters[index - 1].X1,
                $"character {index} must not start left of character {index - 1}");
        }
    }
}
