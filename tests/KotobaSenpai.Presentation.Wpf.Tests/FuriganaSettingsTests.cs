using KotobaSenpai.Core.Japanese;
using KotobaSenpai.Core.Settings;
using KotobaSenpai.Presentation.Wpf.Overlay;

namespace KotobaSenpai.Presentation.Wpf.Tests;

/// <summary>Pure logic of the furigana overlay: kanji detection and font-scale parsing.</summary>
public class FuriganaSettingsTests
{
    [Theory]
    [InlineData("日本語", true)]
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

    [Fact]
    public void Pitch_mora_ranges_preserve_small_kana_and_okurigana_offsets()
    {
        var smallKana = Assert.Single(FuriganaSettings.GetPitchMoraRanges("きょ", 1));
        Assert.Equal((0, 2, 0, 1), smallKana);

        var okurigana = Assert.Single(FuriganaSettings.GetPitchMoraRanges("食べる", 3));
        Assert.Equal((1, 2, 1, 2), okurigana);
    }

    [Fact]
    public void Pitch_mora_ranges_ignore_surfaces_without_kana()
        => Assert.Empty(FuriganaSettings.GetPitchMoraRanges("東京", 4));

    [Fact]
    public void Pitch_colors_match_dokidokidict_defaults()
    {
        Assert.Equal("#FF4444", typeof(FuriganaSettings)
            .GetField("PitchHighColor")?.GetValue(null));
        Assert.Equal("#4488FF", typeof(FuriganaSettings)
            .GetField("PitchLowColor")?.GetValue(null));
        Assert.Equal("#88FF88", typeof(FuriganaSettings)
            .GetField("PitchHeibanColor")?.GetValue(null));
    }

    [Theory]
    [InlineData("同じ", "おなじ", 1, "おな")]       // Omit trailing okurigana from the annotation.
    [InlineData("食べる", "たべる", 1, "た")]       // Omit trailing okurigana from the annotation.
    [InlineData("日本語", "にほんご", 3, "にほんご")] // Keep the full reading when there is no okurigana.
    [InlineData("今日", "きょう", 2, "きょう")]     // Keep the full reading when there is no okurigana.
    [InlineData("買い物", "かいもの", 1, "かいもの")] // Internal kana does not trim the reading, matching DokiDokiDict.
    public void OkuriganaTrim_annotates_only_leading_kanji(string surface, string reading, int kanjiChars, string kanjiReading)
    {
        var (count, trimmed) = FuriganaSettings.OkuriganaTrim(surface, reading);
        Assert.Equal(kanjiChars, count);
        Assert.Equal(kanjiReading, trimmed);
    }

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
    public void Maps_pitch_mora_ranges_to_only_okurigana_surface_ranges()
    {
        var ranges = FuriganaSettings.GetPitchMoraRanges("受け入れ", "うけいれ", 4);

        Assert.Equal(
            [
                (1, 1, 1, 1),
                (3, 1, 3, 1),
            ],
            ranges);
    }

    [Fact]
    public void Maps_trailing_okurigana_after_multimora_kanji_reading()
    {
        var ranges = FuriganaSettings.GetPitchMoraRanges("養う", "やしなう", 4);

        Assert.Equal([(1, 1, 3, 1)], ranges);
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
    public void Preserves_internal_okurigana_offsets_when_a_later_kanji_has_reading()
    {
        Assert.Equal(
            [(1, 1, 1, 1)],
            FuriganaSettings.GetPitchMoraRanges("買い物", "かいもの", 4));
    }
}
