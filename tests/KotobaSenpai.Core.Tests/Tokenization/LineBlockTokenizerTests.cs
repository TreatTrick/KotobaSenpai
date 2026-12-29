using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.Ocr;
using KotobaSenpai.Core.Tokenization;

namespace KotobaSenpai.Core.Tests.Tokenization;

public sealed class LineBlockTokenizerTests
{
    [Fact]
    public void Maps_non_bmp_characters_to_exact_word_boxes_without_shifting_following_tokens()
    {
        var line = new OcrLine(
        [
            new OcrWord("𠮷", new ScreenRect(0, 0, 20, 20), 0.99f),
            new OcrWord("野", new ScreenRect(20, 0, 20, 20), 0.99f),
            new OcrWord("家", new ScreenRect(40, 0, 20, 20), 0.99f),
        ]);
        var tokenizer = new StubTokenizer(
        [
            new Token("𠮷", "𠮷", "𠮷", "よし", "よし", "ヨシ", new PartsOfSpeech("名詞", "固有名詞", "", ""), "", "", "", 0),
            new Token("野", "野", "野", "の", "の", "ノ", new PartsOfSpeech("名詞", "普通名詞", "", ""), "", "", "", 2),
            new Token("家", "家", "家", "や", "や", "ヤ", new PartsOfSpeech("名詞", "普通名詞", "", ""), "", "", "", 3),
        ]);

        var split = LineBlockTokenizer.Tokenize(tokenizer, [line]);

        Assert.Equal(3, split.Count);
        Assert.Equal([new ScreenRect(0, 0, 20, 20)], split[0].Segments[0].Boxes);
        Assert.Equal([new ScreenRect(20, 0, 20, 20)], split[1].Segments[0].Boxes);
        Assert.Equal([new ScreenRect(40, 0, 20, 20)], split[2].Segments[0].Boxes);
    }

    private sealed class StubTokenizer(IReadOnlyList<Token> tokens) : ITokenizer
    {
        public IReadOnlyList<Token> Tokenize(string? text) => tokens;
    }
}
