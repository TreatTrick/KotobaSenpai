using KotobaSenpai.Platform.Windows.Ocr.MeikiOcr;

namespace KotobaSenpai.Platform.Windows.Tests;

public sealed class MeikiRubyTextFilterTests
{
    [Fact]
    public void Removes_only_ruby_kana_from_a_line_that_also_contains_body_text()
    {
        var line = new MeikiLine("きのう昨日は", new[]
        {
            new MeikiChar('き', 10, 15, 20, 25, 1f),
            new MeikiChar('の', 20, 15, 30, 25, 1f),
            new MeikiChar('う', 30, 15, 40, 25, 1f),
            new MeikiChar('昨', 10, 40, 30, 80, 1f),
            new MeikiChar('日', 30, 40, 50, 80, 1f),
            new MeikiChar('は', 50, 40, 70, 80, 1f),
        });

        var (lines, removedCharacterCount) = MeikiRubyTextFilter.RemoveRubyAnnotations([line]);

        Assert.Equal("昨日は", Assert.Single(lines).Text);
        Assert.Equal(3, removedCharacterCount);
    }

    [Fact]
    public void Preserves_a_plain_kana_line_even_when_another_line_contains_kanji()
    {
        var rubyLine = new MeikiLine("きのう", new[]
        {
            new MeikiChar('き', 10, 15, 20, 25, 1f),
            new MeikiChar('の', 20, 15, 30, 25, 1f),
            new MeikiChar('う', 30, 15, 40, 25, 1f),
        });
        var bodyLine = new MeikiLine("今日は晴れ", new[]
        {
            new MeikiChar('今', 10, 40, 30, 80, 1f),
            new MeikiChar('日', 30, 40, 50, 80, 1f),
            new MeikiChar('は', 50, 40, 70, 80, 1f),
            new MeikiChar('晴', 70, 40, 90, 80, 1f),
            new MeikiChar('れ', 90, 40, 110, 80, 1f),
        });

        var (lines, removedCharacterCount) = MeikiRubyTextFilter.RemoveRubyAnnotations([rubyLine, bodyLine]);

        Assert.Equal("今日は晴れ", lines[0].Text);
        Assert.Equal(3, removedCharacterCount);
    }
}
