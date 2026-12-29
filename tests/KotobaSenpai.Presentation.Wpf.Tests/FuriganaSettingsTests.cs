using KotobaSenpai.Core.Japanese;
using KotobaSenpai.Core.Settings;
using KotobaSenpai.Presentation.Wpf.Overlay;

namespace KotobaSenpai.Presentation.Wpf.Tests;

/// <summary>Pure logic of the furigana overlay: kanji detection and font-scale parsing.</summary>
public class FuriganaSettingsTests
{
    [Theory]
    [InlineData("日本語", true)]
    [InlineData("𠮷野", true)]
    [InlineData("𠮟", true)]
    [InlineData("あります", false)]
    [InlineData("カタカナ", false)]
    [InlineData("hello", false)]
    public void ContainsKanji_detects_only_kanji(string text, bool expected)
        => Assert.Equal(expected, FuriganaSettings.ContainsKanji(text));

    [Theory]
    [InlineData(null, FuriganaFontSettings.DefaultFontScale)]
    [InlineData("", FuriganaFontSettings.DefaultFontScale)]
    [InlineData("abc", FuriganaFontSettings.DefaultFontScale)]
    [InlineData("0", FuriganaFontSettings.DefaultFontScale)]
    [InlineData("-0.5", FuriganaFontSettings.DefaultFontScale)]
    [InlineData("0.25", 0.25)]
    [InlineData("0.5", 0.5)]
    public void ResolveFontScale_falls_back_on_missing_invalid_and_uses_valid(string? raw, double expected)
        => Assert.Equal(expected, FuriganaFontSettings.ResolveFontScale(raw));

    [Fact]
    public void Default_font_scale_matches_the_overlay_specification()
        => Assert.Equal(1.0 / 3.0, FuriganaFontSettings.DefaultFontScale);

    [Fact]
    public void Known_pitch_pattern_has_one_color_state_per_mora()
    {
        var pattern = PitchAccent.CreatePattern("きょう", 0);

        Assert.NotNull(pattern);
        Assert.Equal(["きょ", "う"], pattern!.Morae);
        Assert.Equal([false, true], pattern.HighMorae);
    }

    [Fact]
    public void Unknown_pitch_pattern_does_not_produce_renderable_morae()
        => Assert.Null(PitchAccent.CreatePattern("たべる", null));

    [Theory]
    [InlineData("頭を垂れる", "こうべをたれる", "こうべ", "た", 2)]
    [InlineData("頭を垂れた", "こうべをたれた", "こうべ", "た", 2)]
    [InlineData("踵を返して", "きびすをかえして", "きびす", "かえ", 2)]
    public void Aligns_whole_span_readings_to_kanji_and_omits_okurigana(
        string surface, string reading, string firstReading, string secondReading, int trailingKanaLength)
    {
        Assert.Equal(
            [new FuriganaSegment(0, 1, firstReading, false), new FuriganaSegment(1, 1, "", true),
             new FuriganaSegment(2, 1, secondReading, false), new FuriganaSegment(3, trailingKanaLength, "", true)],
            FuriganaSettings.GetFuriganaSegments(surface, reading));
    }

    [Fact]
    public void Keeps_adjacent_kanji_in_one_furigana_segment()
        => Assert.Equal([new FuriganaSegment(0, 3, "いっしゅうかん", false)],
            FuriganaSettings.GetFuriganaSegments("一週間", "いっしゅうかん"));

    [Theory]
    [InlineData("いちじ")]
    [InlineData("いっとき")]
    [InlineData("ひととき")]
    public void Aligns_all_contextual_readings_of_ichiji_across_both_kanji(string reading)
        => Assert.Equal([new FuriganaSegment(0, 2, reading, false)],
            FuriganaSettings.GetFuriganaSegments("一時", reading));

    [Fact]
    public void Distributes_interleaved_kanji_and_kana_reading_without_merging_segments()
    {
        var segments = FuriganaSettings.GetFuriganaSegments("受け入れ", "うけいれ");

        Assert.Equal(
            [
                new FuriganaSegment(0, 1, "う", false),
                new FuriganaSegment(1, 1, "", true),
                new FuriganaSegment(2, 1, "い", false),
                new FuriganaSegment(3, 1, "", true),
            ],
            segments);
    }

    [Fact]
    public void Keeps_kana_only_segments_out_of_furigana_text_for_trailing_okurigana()
    {
        Assert.Equal(
            [
                new FuriganaSegment(0, 1, "やしな", false),
                new FuriganaSegment(1, 1, "", true),
            ],
            FuriganaSettings.GetFuriganaSegments("養う", "やしなう"));
    }

    [Fact]
    public void Aligns_non_bmp_kanji_using_utf16_surface_ranges()
    {
        Assert.Equal(
            [
                new FuriganaSegment(0, 2, "しか", false),
                new FuriganaSegment(2, 1, "", true),
            ],
            FuriganaSettings.GetFuriganaSegments("𠮟る", "しかる"));
        Assert.Equal(
            [new FuriganaSegment(0, 3, "よしの", false)],
            FuriganaSettings.GetFuriganaSegments("𠮷野", "よしの"));
    }
}
