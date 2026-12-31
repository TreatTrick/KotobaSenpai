using KotobaSenpai.Platform.Windows.Ocr.MeikiOcr;

namespace KotobaSenpai.Platform.Windows.Tests;

public sealed class MeikiTextPresenceGateTests
{
    [Fact]
    public void Blank_uniform_box_is_rejected()
    {
        var buffer = CreateFrame(120, 40, (x, y) => 220);

        var present = MeikiTextPresenceGate.HasTextPresence(buffer, 120, 40, new MeikiBox(0, 0, 120, 40));

        Assert.False(present);
    }

    [Fact]
    public void Smooth_linear_gradient_box_is_rejected()
    {
        var buffer = CreateFrame(200, 40, (x, _) => (byte)(40 + (x * 160 / 199)));

        var present = MeikiTextPresenceGate.HasTextPresence(buffer, 200, 40, new MeikiBox(0, 0, 200, 40));

        Assert.False(present);
    }

    [Fact]
    public void Low_contrast_blurred_noise_box_is_rejected()
    {
        var buffer = CreateFrame(160, 40, (x, y) => (byte)(120 + ((x * 3 + y * 5) % 12)));

        var present = MeikiTextPresenceGate.HasTextPresence(buffer, 160, 40, new MeikiBox(0, 0, 160, 40));

        Assert.False(present);
    }

    [Fact]
    public void Wide_horizontal_ui_divider_line_is_rejected()
    {
        var buffer = CreateFrame(200, 30, (_, y) => y is >= 14 and <= 15 ? (byte)245 : (byte)20);

        var present = MeikiTextPresenceGate.HasTextPresence(buffer, 200, 30, new MeikiBox(0, 0, 200, 30));

        Assert.False(present);
    }

    [Fact]
    public void Multi_character_text_strokes_pass()
    {
        // High-contrast vertical strokes simulating multiple characters across a wide horizontal line box.
        var buffer = CreateFrame(160, 32, (x, y) =>
        {
            if (y < 6 || y >= 26)
                return 25;
            var inGlyph = (x % 20) is >= 3 and <= 7 or >= 11 and <= 14;
            return inGlyph ? (byte)240 : (byte)25;
        });

        var present = MeikiTextPresenceGate.HasTextPresence(buffer, 160, 32, new MeikiBox(0, 0, 160, 32));

        Assert.True(present);
    }

    [Fact]
    public void Narrow_single_character_horizontal_stroke_passes_via_vertical_transition_safeguard()
    {
        // Simulates a single horizontal stroke glyph like '一' inside a narrow box (width <= 2 * height).
        var buffer = CreateFrame(32, 32, (x, y) =>
        {
            var onStroke = x is >= 4 and <= 27 && y is >= 13 and <= 18;
            return onStroke ? (byte)245 : (byte)20;
        });

        var present = MeikiTextPresenceGate.HasTextPresence(buffer, 32, 32, new MeikiBox(0, 0, 32, 32));

        Assert.True(present);
    }

    [Fact]
    public void Narrow_single_square_character_passes()
    {
        // Simulates a single boxed kanji like '日' inside a narrow box (width <= 2 * height).
        var buffer = CreateFrame(30, 30, (x, y) =>
        {
            var outer = (x is 6 or 7 or 22 or 23) && y is >= 5 and <= 24;
            var bars = (y is 5 or 6 or 14 or 15 or 23 or 24) && x is >= 6 and <= 23;
            return (outer || bars) ? (byte)245 : (byte)20;
        });

        var present = MeikiTextPresenceGate.HasTextPresence(buffer, 30, 30, new MeikiBox(0, 0, 30, 30));

        Assert.True(present);
    }

    [Fact]
    public void FilterBoxes_returns_only_surviving_indices_and_reports_rejected_count()
    {
        var buffer = CreateFrame(200, 80, (x, y) =>
        {
            if (y < 40)
                return 200; // Blank top half.
            var inStroke = y is >= 48 and <= 72 && ((x % 16) is >= 2 and <= 6);
            return inStroke ? (byte)245 : (byte)20;
        });
        MeikiBox[] boxes =
        [
            new MeikiBox(0, 0, 180, 35),
            new MeikiBox(0, 42, 180, 78),
        ];

        var surviving = MeikiTextPresenceGate.FilterBoxes(buffer, 200, 80, boxes, [0, 1], out var rejected);

        Assert.Equal(1, rejected);
        Assert.Equal([1], surviving);
    }

    [Fact]
    public void Degenerate_and_inverted_boxes_are_rejected_without_throwing()
    {
        var buffer = CreateFrame(120, 80, (_, _) => 200);
        MeikiBox[] boxes =
        [
            new MeikiBox(10, 10, 10, 40),  // zero width
            new MeikiBox(10, 10, 40, 10),  // zero height
            new MeikiBox(10, 10, 11, 40),  // width < 2
            new MeikiBox(10, 10, 40, 11),  // height < 2
            new MeikiBox(40, 10, 10, 40),  // inverted X
            new MeikiBox(10, 40, 40, 10),  // inverted Y
            new MeikiBox(40, 40, 10, 10),  // inverted X and Y
        ];

        foreach (var box in boxes)
            Assert.False(MeikiTextPresenceGate.HasTextPresence(buffer, 120, 80, box));

        var indices = Enumerable.Range(0, boxes.Length).ToArray();
        var surviving = MeikiTextPresenceGate.FilterBoxes(buffer, 120, 80, boxes, indices, out var rejected);

        Assert.Empty(surviving);
        Assert.Equal(boxes.Length, rejected);
    }

    private static byte[] CreateFrame(int width, int height, Func<int, int, byte> lumaAt)
    {
        var pixels = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var lum = lumaAt(x, y);
                var p = (y * width + x) * 4;
                pixels[p] = lum;
                pixels[p + 1] = lum;
                pixels[p + 2] = lum;
                pixels[p + 3] = 255;
            }
        }
        return pixels;
    }
}
