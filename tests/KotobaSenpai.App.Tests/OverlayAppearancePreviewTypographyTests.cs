using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using KotobaSenpai.App.Controls;
using KotobaSenpai.Presentation.Wpf.Overlay;

namespace KotobaSenpai.App.Tests;

public sealed class OverlayAppearancePreviewTypographyTests
{
    [Fact]
    public Task Japanese_samples_resolve_the_Japanese_font_token_and_ja_JP() => RunSta(() =>
    {
        var host = new Border();
        host.Resources.MergedDictionaries.Add(new ResourceDictionary
            { Source = new Uri("/KotobaSenpai.Presentation.Wpf;component/Resources/FluentDesignTokens.xaml", UriKind.Relative) });
        var preview = new OverlayAppearancePreview { ShowPitchNumbers = true };
        host.Child = preview;
        host.Measure(new Size(400, 100));
        host.Arrange(new Rect(0, 0, 400, 100));

        var texts = preview.Children.OfType<TextBlock>().ToArray();
        var samples = texts.Where(text => text.Text is "日本語" or "かな").ToArray();
        Assert.Equal(3, samples.Length);
        Assert.All(samples, text => Assert.Equal((text.Text, OverlayAnnotation.JapaneseFontFamilyName, "ja-JP"),
            (text.Text, text.FontFamily.Source, text.Language.GetEquivalentCulture().Name)));
        // One furigana run plus four pitch morae are drawn through OverlayAnnotation.CreateText.
        Assert.Equal(5, preview.Children.OfType<OverlayAnnotation>().Count(annotation => annotation.Glyph is not null));
    });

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
