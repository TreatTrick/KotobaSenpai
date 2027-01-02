using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.PhraseAnalysis;
using KotobaSenpai.Core.Settings;
using KotobaSenpai.Core.TargetWindow;
using KotobaSenpai.Platform.Windows.Overlay;
using KotobaSenpai.Presentation.Wpf.Overlay;

namespace KotobaSenpai.Presentation.Wpf.Tests;

public sealed class JapaneseTypographyTests
{
    private const string JapaneseChain = "Yu Gothic UI, Meiryo UI, Yu Gothic, Meiryo";
    private const string FluentChain = "Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI, Yu Gothic UI";
    private static readonly ScreenRect Anchor = new(100, 100, 100, 30);

    [Fact]
    public Task Tokens_define_the_Japanese_chain_without_reordering_the_UI_chain() => RunSta(() =>
    {
        var popup = CreatePopup();
        try
        {
            Assert.Equal(JapaneseChain, Assert.IsType<FontFamily>(popup.FindResource("JapaneseFontFamily")).Source);
            Assert.Equal(FluentChain, Assert.IsType<FontFamily>(popup.FindResource("FluentFontFamily")).Source);
            Assert.Equal(JapaneseChain, OverlayAnnotation.JapaneseFontFamilyName);
        }
        finally { popup.Close(); }
    });

    [Fact]
    public Task Word_popup_uses_Japanese_typography_only_for_Japanese_content() => RunSta(() =>
    {
        var popup = CreatePopup();
        try
        {
            var word = new WordMeaningView("頭を垂れる", "アタマヲタレル", "Verb", "Hang one's head", "Idiom grammar",
                [new("頭を垂れる", "アタマヲタレル", 0, 2, "[2] LH↓L")]);
            var sentence = new SentenceTranslation("s1", "彼は頭を垂れた。", "English", Requested: true, Translation: "He hung his head.");
            popup.ShowWordMeaning(word, Anchor, sentence);
            popup.UpdateLayout();

            var heading = Assert.IsType<TextBlock>(popup.FindName("Heading"));
            AssertJapanese(heading, "Heading");
            Assert.True(heading.FontWeight.ToOpenTypeWeight() >= FontWeights.SemiBold.ToOpenTypeWeight(),
                $"Heading must stay at least SemiBold, got {heading.FontWeight}.");
            AssertJapanese(Assert.Single(TextBlocks(Section(popup, "Reading"))), "Reading");
            var original = Assert.IsType<TextBlock>(popup.FindName("OriginalText"));
            Assert.Equal("彼は頭を垂れた。", original.Text);
            AssertJapanese(original, "OriginalText");

            foreach (var name in new[] { "MeaningSection", "GrammarSection", "PosSection", "PitchSection" })
            {
                var blocks = TextBlocks(Section(popup, name)).ToArray();
                Assert.True(blocks.Length > 0, $"Expected {name} to render UI-language text.");
                Assert.All(blocks, block => AssertUiLanguage(block, name));
            }
        }
        finally { popup.Close(); }
    });

    [Fact]
    public Task Member_word_headwords_and_readings_use_Japanese_typography() => RunSta(() =>
    {
        var popup = CreatePopup();
        try
        {
            var members = new[]
            {
                new WordMeaningView("頭", "アタマ", "Noun", "Head", ""),
                new WordMeaningView("垂れる", "タレル", "Verb", "Hang down", ""),
            };
            popup.ShowResult("頭を垂れる", "Hang one's head", "", Anchor, members, "あたまをたれる");
            popup.UpdateLayout();

            var words = TextBlocks(Section(popup, "WordsSection")).ToArray();
            foreach (var member in members)
            {
                var headword = Assert.Single(words, block => Content(block).StartsWith(member.Headword, StringComparison.Ordinal)
                    && block.FontSize > 14);
                AssertJapanese(headword, $"Member headword {member.Headword}");
                Assert.Equal(FontWeights.SemiBold, headword.FontWeight);
            }
            var readings = words.Where(block => Content(block).Contains("  |  ", StringComparison.Ordinal)).ToArray();
            Assert.Equal(members.Length, readings.Length);
            Assert.All(readings, block => AssertJapanese(block, "Member reading"));
            Assert.All(words.Where(block => Content(block) is "Head" or "Hang down"), block => AssertUiLanguage(block, "Member meaning"));
        }
        finally { popup.Close(); }
    });

    [Fact]
    public Task Overlay_text_builds_glyphs_with_the_Japanese_chain_and_ja_JP_culture() => RunSta(() =>
    {
        Assert.Equal(JapaneseChain, OverlayAnnotation.JapaneseTypeface.FontFamily.Source);
        Assert.Equal("ja-JP", OverlayAnnotation.JapaneseCulture.Name);

        var style = new OverlayAnnotationStyle(new OverlayAppearance());
        foreach (var vertical in new[] { false, true })
        {
            var annotation = OverlayAnnotation.CreateText("垂", 14, OverlayColorRole.Furigana, style, 1, vertical);
            var expected = new FormattedText("垂", CultureInfo.GetCultureInfo("ja-JP"), FlowDirection.LeftToRight,
                new Typeface(new FontFamily(JapaneseChain), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
                14, Brushes.Black, 1);
            Assert.Equal(expected.BuildGeometry(new Point()).ToString(CultureInfo.InvariantCulture),
                annotation.Glyph!.ToString(CultureInfo.InvariantCulture));
            Assert.Equal(expected.WidthIncludingTrailingWhitespace, annotation.Width, 3);
        }

        // Vertical punctuation still rotates into a tight box with the Japanese typeface.
        var dash = OverlayAnnotation.CreateText("ー", 14, OverlayColorRole.Furigana, style, 1, vertical: true);
        Assert.True(dash.Height > dash.Width, $"Expected rotated long vowel mark to be taller than wide, got {dash.Width}x{dash.Height}.");
    });

    private static PhrasePopup CreatePopup()
        => new(windowRegistry: new OverlayWindowRegistry(), nativeHost: Win32OverlayNativeHost.Instance);

    // The element name is part of each compared tuple so a failure identifies the offending element.
    private static void AssertJapanese(TextBlock block, string name)
        => Assert.Equal((name, JapaneseChain, "ja-JP"), (name, block.FontFamily.Source, block.Language.GetEquivalentCulture().Name));

    private static void AssertUiLanguage(TextBlock block, string name)
    {
        Assert.Equal((name, FluentChain), (name, block.FontFamily.Source));
        Assert.NotEqual((name, "ja-JP"), (name, block.Language.GetEquivalentCulture().Name));
    }

    private static ContentControl Section(PhrasePopup popup, string name)
        => Assert.IsType<ContentControl>(popup.FindName(name));

    private static IEnumerable<TextBlock> TextBlocks(DependencyObject root)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is TextBlock { Visibility: Visibility.Visible } block && Content(block).Length > 0)
                yield return block;
            foreach (var descendant in TextBlocks(child))
                yield return descendant;
        }
    }

    // TextBlock.Text is empty when content is composed of bound Run inlines, such as member headwords.
    private static string Content(TextBlock block)
        => block.Inlines.Count == 0 ? block.Text : string.Concat(block.Inlines.OfType<Run>().Select(run => run.Text));

    private static Task RunSta(Action action)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { action(); completion.SetResult(); }
            catch (Exception ex) { completion.SetException(ex); }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task.WaitAsync(TimeSpan.FromSeconds(30));
    }
}
