using System.Globalization;
using KotobaSenpai.Core.Japanese;
using System.Windows.Controls;
using KotobaSenpai.Core.Dictionary;
using KotobaSenpai.Core.Settings;
using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.Overlay;
using KotobaSenpai.Core.TargetWindow;
using KotobaSenpai.Core.Tokenization;
using KotobaSenpai.Core.WordGrouping;
using KotobaSenpai.Presentation.Wpf.Overlay;

namespace KotobaSenpai.Presentation.Wpf.Tests;

public sealed class OverlayAnnotationLayerTests
{
    [Fact]
    public async Task Appending_a_sentence_retains_existing_furigana_and_underlines_without_a_native_window()
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var target = new WindowTarget(new WindowHandle((nint)42), "Target", new ScreenRect(100, 100, 700, 400));
                var layer = new OverlayAnnotationLayer();
                GroupedWord Word(string surface, string reading, int row) => new GroupedWord(new Token(
                    surface, surface, surface, reading, reading, reading, new("noun", "", "", ""), "", "", "1", 0),
                    new ScreenRect(180, 160 + row * 90, 90, 40)).WithSegmentId($"s{row}-{row}");
                layer.Render(WordOverlaySession.Start(target, [Word("僕", "ボク", 0)], underlineSegmentIds: ["s0-0"]), 1, 1d / 3);
                var canvas = layer.Canvas;
                var original = canvas.Children.OfType<OverlayAnnotation>().ToArray();
                Assert.Contains(original, annotation => annotation.Glyph is not null);
                Assert.Contains(original, annotation => annotation.Role == OverlayColorRole.Underline);

                layer.Render(WordOverlaySession.Start(target,
                    [Word("僕", "ボク", 0), Word("職員", "ショクイン", 1)], underlineSegmentIds: ["s0-0"]), 1, 1d / 3);

                Assert.All(original, annotation => Assert.Contains(annotation, canvas.Children.OfType<OverlayAnnotation>()));
                Assert.True(canvas.Children.Count > original.Length);
                var secondLine = canvas.Children.OfType<OverlayAnnotation>().Except(original).ToArray();
                layer.Render(WordOverlaySession.Start(target,
                    [Word("僕", "ボク", 0), Word("職員", "ショクイン", 1)], underlineSegmentIds: ["s0-0", "s1-1"]), 1, 1d / 3);
                Assert.All(original, annotation => Assert.Contains(annotation, canvas.Children.OfType<OverlayAnnotation>()));
                Assert.DoesNotContain(secondLine, annotation => canvas.Children.Contains(annotation));
                Assert.Equal([80d, 80d], canvas.Children.OfType<OverlayAnnotation>()
                    .Where(annotation => annotation.Role == OverlayColorRole.Underline).Select(Canvas.GetLeft));

                layer.Render(WordOverlaySession.Start(target, []), 1, 1d / 3);
                Assert.Empty(canvas.Children);
                completion.SetResult();
            }
            catch (Exception exception) { completion.SetException(exception); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await completion.Task;
    }

    [Theory]
    [InlineData("頭", "アタマ", "垂れる", "タレル", "", "", "こうべをたれる", "こうべ", "た")]
    [InlineData("頭", "アタマ", "垂れ", "タレ", "た", "タ", "こうべをたれた", "こうべ", "た")]
    [InlineData("踵", "カカト", "返し", "カエシ", "て", "テ", "きびすをかえして", "きびす", "かえ")]
    public Task Overridden_phrase_draws_readings_above_kanji_without_pitch_markers(
        string first, string firstKana, string verb, string verbKana, string suffix, string suffixKana,
        string reading, string firstFurigana, string verbFurigana) => RunOnSta(() =>
    {
        var layer = new OverlayAnnotationLayer();
        var target = Target();
        List<Token> tokens = [Token(first, firstKana), Token("を", "ヲ", 1, "*"), Token(verb, verbKana, 2, "*")];
        List<IReadOnlyList<SourceTokenLineGeometry>> geometry =
        [
            [new(0, 0, 1, new ScreenRect(220, 160, 34, 36))],
            [new(0, 0, 1, new ScreenRect(260, 160, 29, 36))],
            [new(0, 0, verb.Length, new ScreenRect(300, 160, 50 * verb.Length, 36))],
        ];
        var width = 80 + 50 * verb.Length;
        if (suffix.Length > 0)
        {
            tokens.Add(Token(suffix, suffixKana, 2 + verb.Length, "*"));
            geometry.Add([new(0, 0, suffix.Length, new ScreenRect(220 + width, 160, 26, 36))]);
            width += 26;
        }
        var word = new GroupedWord(new LookupSpan(tokens, first + "を" + verb + suffix, [], reading),
            [new ScreenRect(220, 160, width, 36)], geometry);

        layer.Render(WordOverlaySession.Start(target, [word], underlineSegmentIds: []), 1, 1d / 3);

        var annotations = layer.Canvas.Children.OfType<OverlayAnnotation>().ToArray();
        Assert.Equal(2, annotations.Length);
        AssertFurigana(annotations[0], firstFurigana, new ScreenRect(220, 160, 34, 36), target);
        AssertFurigana(annotations[1], verbFurigana, new ScreenRect(300, 160, 50, 36), target);
    });

    [Fact]
    public Task Verified_corrected_phrase_colors_each_clause_without_stale_pitch_and_falls_back_when_unverified() => RunOnSta(() =>
    {
        var layer = new OverlayAnnotationLayer();
        var target = Target();
        var nounBounds = new ScreenRect(220, 160, 50, 36);
        var verbBounds = new ScreenRect(320, 160, 60, 36);
        var word = new GroupedWord(new LookupSpan(
            [Token("頭", "アタマ", 0, "2"), Token("を", "ヲ", 1, "*"), Token("垂れる", "タレル", 2, "2")],
            "頭を垂れる", []), [new ScreenRect(220, 160, 160, 36)],
            [[new(0, 0, 1, nounBounds)], [new(0, 0, 1, new ScreenRect(270, 160, 50, 36))],
             [new(0, 0, 3, verbBounds)]]);

        // Unverified override (no dictionary pitch found) renders plain monochrome furigana with zero stale dots.
        var unverified = new WordPitchResolver(new EmptyPitchDictionary(), new StubWordPitchLookup([]))
            .Resolve([word.WithOverriddenReading("こうべをたれる")])[0];
        Assert.Null(unverified.WordPitch);
        Assert.Empty(unverified.CorrectedPitchAccents);
        layer.Render(WordOverlaySession.Start(target, [unverified], underlineSegmentIds: []), 1, 1d / 3);
        var monoAnnotations = layer.Canvas.Children.OfType<OverlayAnnotation>().ToArray();
        Assert.Equal([OverlayColorRole.Furigana, OverlayColorRole.Furigana], RenderedRoles(layer));
        AssertFurigana(monoAnnotations[0], "こうべ", nounBounds, target);
        AssertFurigana(monoAnnotations[1], "た", new ScreenRect(320, 160, 20, 36), target);

        // Verified override colors 頭(こうべ)[0] (LHH + Heiban) and unchanged 垂れる(たれる)[2] (L, H dot, L dot) separately.
        var corrected = new WordPitchResolver(new EmptyPitchDictionary(), new StubWordPitchLookup([0, 3]))
            .Resolve([word.WithOverriddenReading("こうべをたれる")])[0];
        Assert.NotNull(corrected.WordPitch);
        Assert.Equal(3, corrected.CorrectedPitchAccents.Count);
        layer.Render(WordOverlaySession.Start(target, [corrected], underlineSegmentIds: []), 1, 1d / 3);

        Assert.Equal(
            [
                OverlayColorRole.Low, OverlayColorRole.High, OverlayColorRole.High, OverlayColorRole.Heiban,
                OverlayColorRole.Low, OverlayColorRole.High, OverlayColorRole.Low,
            ],
            RenderedRoles(layer));
    });

    [Theory]
    [InlineData("一")]
    [InlineData("1")]
    public Task SpanPitchKeepsMoraOffsetsAcrossLinesAndUsesOnlyTheFirstCandidate(string number) => RunOnSta(() =>
    {
        var layer = new OverlayAnnotationLayer();
        var target = Target();
        var first = new ScreenRect(280, 160, 40, 36);
        var second = new ScreenRect(220, 220, 96, 36);
        var word = new GroupedWord(new LookupSpan([Token(number, "イチ"), Token("週間", "シュウカン", 1)],
            "一週間", [], "いっしゅうかん"), [first, second], [[new(0, 0, 1, first)], [new(1, 0, 2, second)]])
        {
            SpanPitch = new("いっしゅうかん", [3, 0], SpanPitchSource.Dictionary),
        };

        layer.Render(WordOverlaySession.Start(target, [word], underlineSegmentIds: []), 1, 1d / 3);

        var annotations = layer.Canvas.Children.OfType<OverlayAnnotation>().ToArray();
        Assert.Equal([OverlayColorRole.Low, OverlayColorRole.High, OverlayColorRole.High,
            OverlayColorRole.Low, OverlayColorRole.Low, OverlayColorRole.Low], RenderedRoles(layer));
        Assert.All(annotations, element => Assert.NotNull(element.Glyph));
        Assert.All(annotations.Take(2), element => Assert.Equal(46, Canvas.GetTop(element)));
        Assert.All(annotations.Skip(2), element => Assert.Equal(106, Canvas.GetTop(element)));
    });

    [Theory]
    [InlineData("3", "か月", "さんかげつ", "さ", "ん")]
    [InlineData("1", "か月", "いっかげつ", "い", "っ")]
    [InlineData("3", "カ月", "さんかげつ", "さ", "ん")]
    [InlineData("３", "か月", "さんかげつ", "さ", "ん")]
    public Task SpanPitchRendersNumericCounterFuriganaAndKanaDot(
        string number, string counter, string reading, string firstMora, string secondMora) => RunOnSta(() =>
    {
        var layer = new OverlayAnnotationLayer();
        var word = new GroupedWord(new LookupSpan([Token(number, ""), Token(counter, "カゲツ", 1)],
            number + counter, [], reading), new ScreenRect(220, 160, 90, 36))
        {
            SpanPitch = new(reading, [3], SpanPitchSource.CounterRule),
        };

        layer.Render(WordOverlaySession.Start(Target(), [word], underlineSegmentIds: []), 1, 1d / 3);

        var annotations = layer.Canvas.Children.OfType<OverlayAnnotation>().ToArray();
        Assert.Equal([OverlayColorRole.Low, OverlayColorRole.High, OverlayColorRole.High,
            OverlayColorRole.Low, OverlayColorRole.Low], RenderedRoles(layer));
        Assert.Null(annotations[2].Glyph);
        var style = new OverlayAnnotationStyle(OverlayAppearanceSettings.Default);
        var glyphs = new[] { firstMora, secondMora, "げ", "つ" }
            .Select(text => OverlayAnnotation.CreateText(text, 12, OverlayColorRole.Furigana, style).Glyph!.ToString(CultureInfo.InvariantCulture));
        Assert.Equal(glyphs, annotations.Where(annotation => annotation.Glyph is not null)
            .Select(annotation => annotation.Glyph!.ToString(CultureInfo.InvariantCulture)));
    });

    [Theory]
    [InlineData("3", "か月", "さんかげつ", "さん")]
    [InlineData("1", "か月", "いっかげつ", "いっ")]
    [InlineData("3", "カ月", "さんかげつ", "さん")]
    public Task MonochromeFuriganaIncludesTheNumericCounterPrefix(
        string number, string counter, string reading, string prefixReading) => RunOnSta(() =>
    {
        var target = Target();
        var layer = new OverlayAnnotationLayer();
        var word = new GroupedWord(new LookupSpan([Token(number, ""), Token(counter, "カゲツ", 1)],
            number + counter, [], reading), new ScreenRect(220, 160, 90, 36));

        layer.Render(WordOverlaySession.Start(target, [word], underlineSegmentIds: []), 1, 1d / 3);

        Assert.Collection(layer.Canvas.Children.OfType<OverlayAnnotation>(),
            prefix => AssertFurigana(prefix, prefixReading, new ScreenRect(220, 160, 30, 36), target),
            suffix => AssertFurigana(suffix, "げつ", new ScreenRect(280, 160, 30, 36), target));
    });

    [Theory]
    [InlineData("あした", "あした", 0)]
    [InlineData("受ける", "うける", 1)]
    public Task SpanPitchUsesDotsForKanaWithTheSameGlobalMoraOffsets(string surface, string reading, int textCount)
        => RunOnSta(() =>
    {
        var layer = new OverlayAnnotationLayer();
        var word = new GroupedWord(Token(surface, reading), new ScreenRect(220, 160, 90, 36))
        {
            SpanPitch = new(reading, [0, 3], SpanPitchSource.Dictionary),
        };

        layer.Render(WordOverlaySession.Start(Target(), [word], underlineSegmentIds: []), 1, 1d / 3);

        var annotations = layer.Canvas.Children.OfType<OverlayAnnotation>().ToArray();
        Assert.Equal(textCount, annotations.Count(element => element.Glyph is not null));
        Assert.Equal([OverlayColorRole.Low, OverlayColorRole.High, OverlayColorRole.High, OverlayColorRole.Heiban],
            RenderedRoles(layer));
        Assert.All(annotations.Skip(textCount), element => Assert.Null(element.Glyph));
    });

    [Fact]
    public Task Ambiguous_correction_keeps_the_whole_reading_in_one_uncolored_annotation() => RunOnSta(() =>
    {
        var layer = new OverlayAnnotationLayer();
        var target = Target();
        var bounds = new ScreenRect(220, 160, 72, 36);
        var word = new WordPitchResolver(new EmptyPitchDictionary(), new StubWordPitchLookup([0]))
            .Resolve([new GroupedWord(new LookupSpan([Token("阿", "ア"), Token("亜", "ア", 1)], "阿亜", [], "あああ"), bounds)])[0];

        layer.Render(WordOverlaySession.Start(target, [word], underlineSegmentIds: []), 1, 1d / 3);

        AssertFurigana(Assert.Single(layer.Canvas.Children.OfType<OverlayAnnotation>()), "あああ", bounds, target);
    });

    [Fact]
    public Task Accentual_phrase_pitch_draws_particle_dots_moves_heiban_marker_and_keeps_popup_lexical() => RunOnSta(() =>
    {
        var target = Target();
        var layer = new OverlayAnnotationLayer();

        var hana = new GroupedWord(
            new Token("花", "花", "花", "ハナ", "ハナ", "ハナ", new("名詞", "普通名詞", "", ""), "*", "*", "2", 0),
            new ScreenRect(200, 160, 40, 36))
        {
            SpanPitch = new("はな", [2], SpanPitchSource.Dictionary),
            PhrasePitch = new("はな", [false, true], 2, 0, 3),
        }.WithSegmentId("s0-0");
        var gaOdaka = new GroupedWord(
            new Token("が", "が", "が", "ガ", "ガ", "ガ", new("助詞", "格助詞", "", ""), "*", "*", "*", 1, "名詞%F1", "*"),
            new ScreenRect(240, 160, 40, 36))
        {
            PhrasePitch = new("が", [false], 2, 2, 3),
        }.WithSegmentId("s0-0");
        var odakaWords = new[] { hana, gaOdaka };

        layer.Render(WordOverlaySession.Start(target, odakaWords, underlineSegmentIds: []), 1, 1d / 3);
        Assert.Equal([OverlayColorRole.Low, OverlayColorRole.High, OverlayColorRole.Low], RenderedRoles(layer));

        var hanaPopup = PhrasePopupViewModel.ForWord(
            new KotobaSenpai.Core.PhraseAnalysis.WordMeaningView("花", "はな", "名詞", "flower", "noun", [])
            {
                LexicalPitch = odakaWords[0].GetLexicalPitch(),
            });
        Assert.Equal("②", hanaPopup.PitchMarker);
        Assert.Contains("LH↓", hanaPopup.Pitch);
        var gaPopup = PhrasePopupViewModel.ForWord(
            new KotobaSenpai.Core.PhraseAnalysis.WordMeaningView("が", "が", "助詞", "subject marker", "particle", []));
        Assert.Equal(string.Empty, gaPopup.PitchMarker);
        Assert.Equal("pitch unknown", gaPopup.Pitch);

        var hanaHeiban = new GroupedWord(
            new Token("鼻", "鼻", "鼻", "ハナ", "ハナ", "ハナ", new("名詞", "普通名詞", "", ""), "*", "*", "0", 0),
            new ScreenRect(200, 160, 40, 36))
        {
            SpanPitch = new("はな", [0], SpanPitchSource.Dictionary),
            PhrasePitch = new("はな", [false, true], 0, 0, 3),
        }.WithSegmentId("s0-0");
        var gaHeiban = new GroupedWord(
            new Token("が", "が", "が", "ガ", "ガ", "ガ", new("助詞", "格助詞", "", ""), "*", "*", "*", 1, "名詞%F1", "*"),
            new ScreenRect(240, 160, 40, 36))
        {
            PhrasePitch = new("が", [true], 0, 2, 3),
        }.WithSegmentId("s0-0");
        var heibanWords = new[] { hanaHeiban, gaHeiban };

        layer.Render(WordOverlaySession.Start(target, heibanWords, underlineSegmentIds: []), 1, 1d / 3);
        Assert.Equal(
            [OverlayColorRole.Low, OverlayColorRole.High, OverlayColorRole.High, OverlayColorRole.Heiban],
            RenderedRoles(layer));

        // Changing PhrasePitch.HighMorae alone must trigger an incremental repaint.
        var flippedParticle = heibanWords[1] with
        {
            PhrasePitch = heibanWords[1].PhrasePitch! with { HighMorae = [false], PhraseAccentPosition = 2 },
        };
        layer.Render(WordOverlaySession.Start(target, [heibanWords[0], flippedParticle], underlineSegmentIds: []), 1, 1d / 3);
        Assert.Equal([OverlayColorRole.Low, OverlayColorRole.High, OverlayColorRole.Low], RenderedRoles(layer));
    });

    [Fact]
    public Task Intra_span_phrase_segments_render_connected_dots_and_keep_popup_lexical_cards() => RunOnSta(() =>
    {
        var target = Target();
        var layer = new OverlayAnnotationLayer();

        var bowed = new GroupedWord(
            new LookupSpan(
                [
                    Token("頭", "アタマ", 0, "2,3"),
                    Token("を", "ヲ", 1, "*"),
                    Token("垂れ", "タレ", 2, "2"),
                    Token("た", "タ", 4, "*"),
                ],
                "頭を垂れた",
                [],
                overriddenReading: "こうべをたれた"),
            [new ScreenRect(200, 160, 160, 36)],
            [
                [new(0, 0, 1, new ScreenRect(200, 160, 40, 36))],
                [new(0, 0, 1, new ScreenRect(240, 160, 30, 36))],
                [new(0, 0, 2, new ScreenRect(270, 160, 60, 36))],
                [new(0, 0, 1, new ScreenRect(330, 160, 30, 36))],
            ])
        {
            PhraseSegments =
            [
                new("頭", 0, "こうべ", new("こうべ", [false, true, true], 0, 0, 4)),
                new("を", 1, "を", new("を", [true], 0, 3, 4)),
                new("垂れた", 2, "たれた", new("たれた", [true, false, false], 1, 0, 3)),
            ],
        };

        layer.Render(WordOverlaySession.Start(target, [bowed], underlineSegmentIds: []), 1, 1d / 3);
        Assert.Equal(
            [
                OverlayColorRole.Low, OverlayColorRole.High, OverlayColorRole.High,
                OverlayColorRole.High, OverlayColorRole.Heiban,
                OverlayColorRole.High, OverlayColorRole.Low, OverlayColorRole.Low,
            ],
            RenderedRoles(layer));

        // Changing a single segment's HighMorae must trigger an incremental repaint.
        var flippedBowed = bowed with
        {
            PhraseSegments =
            [
                bowed.PhraseSegments[0],
                bowed.PhraseSegments[1] with
                {
                    Pitch = bowed.PhraseSegments[1].Pitch! with { HighMorae = [false], PhraseAccentPosition = 3 },
                },
                bowed.PhraseSegments[2],
            ],
        };
        layer.Render(WordOverlaySession.Start(target, [flippedBowed], underlineSegmentIds: []), 1, 1d / 3);
        Assert.Equal(
            [
                OverlayColorRole.Low, OverlayColorRole.High, OverlayColorRole.High,
                OverlayColorRole.Low,
                OverlayColorRole.High, OverlayColorRole.Low, OverlayColorRole.Low,
            ],
            RenderedRoles(layer));

        var popup = PhrasePopupViewModel.ForWord(
            new KotobaSenpai.Core.PhraseAnalysis.WordMeaningView("頭を垂れた", "こうべをたれた", "Expression", "Bowed head", "")
            {
                HasOverriddenReading = true,
                LexicalPitch = new LexicalPitch(
                [
                    new("頭", "こうべ", [0, 3]),
                    new("垂れた", "たれた", [1]),
                ], ShowComponentsWhenDistinct: true),
            });
        Assert.Collection(popup.Words,
            head =>
            {
                Assert.Equal("頭", head.Headword);
                Assert.Equal("⓪", head.PitchMarker);
                Assert.Equal("Pitch LHH / LHH↓", head.Pitch);
            },
            verb =>
            {
                Assert.Equal("垂れた", verb.Headword);
                Assert.Equal("①", verb.PitchMarker);
                Assert.Equal("Pitch H↓LL", verb.Pitch);
            });

        var unoverriddenShook = new GroupedWord(
            new LookupSpan(
                [
                    Token("頭", "アタマ", 0, "2,3"),
                    Token("を", "ヲ", 1, "*"),
                    Token("振っ", "フッ", 2, "0"),
                    Token("た", "タ", 4, "*"),
                ],
                "頭を振った",
                []),
            [new ScreenRect(200, 220, 160, 36)],
            [
                [new(0, 0, 1, new ScreenRect(200, 220, 40, 36))],
                [new(0, 0, 1, new ScreenRect(240, 220, 30, 36))],
                [new(0, 0, 2, new ScreenRect(270, 220, 60, 36))],
                [new(0, 0, 1, new ScreenRect(330, 220, 30, 36))],
            ])
        {
            PhraseSegments =
            [
                new("頭", 0, "あたま", new("あたま", [false, true, false], 2, 0, 4)),
                new("を", 1, "を", new("を", [false], 2, 3, 4)),
                new("振っ", 2, "ふっ", new("ふっ", [false, true], 0, 0, 3)),
                new("た", 4, "た", new("た", [true], 0, 2, 3)),
            ],
        };

        layer.Render(WordOverlaySession.Start(target, [unoverriddenShook], underlineSegmentIds: []), 1, 1d / 3);
        Assert.Equal(
            [
                OverlayColorRole.Low, OverlayColorRole.High, OverlayColorRole.Low,
                OverlayColorRole.Low,
                OverlayColorRole.Low, OverlayColorRole.High,
                OverlayColorRole.High, OverlayColorRole.Heiban,
            ],
            RenderedRoles(layer));
    });

    [Fact]
    public Task Cross_span_prefix_and_suffix_phrases_render_connected_contours_and_keep_popups_lexical() => RunOnSta(() =>
    {
        var target = Target();
        var layer = new OverlayAnnotationLayer();

        var goKazokuTo = new[]
        {
            new GroupedWord(
                new Token("ご", "ご", "ご", "ゴ", "ゴ", "ゴ", new("接頭辞", "*", "", ""), "*", "*", "*", 0, "P1", "*"),
                new ScreenRect(200, 160, 30, 36))
            {
                PhrasePitch = new("ご", [false], 2, 0, 5),
            }.WithSegmentId("s0-0"),
            new GroupedWord(
                new Token("家族", "家族", "家族", "カゾク", "カゾク", "カゾク", new("名詞", "普通名詞", "", ""), "*", "*", "1", 1, "C1", "*"),
                new ScreenRect(230, 160, 60, 36))
            {
                SpanPitch = new("かぞく", [1], SpanPitchSource.Dictionary),
                PhrasePitch = new("かぞく", [true, false, false], 2, 1, 5),
            }.WithSegmentId("s0-0"),
            new GroupedWord(
                new Token("と", "と", "と", "ト", "ト", "ト", new("助詞", "格助詞", "", ""), "*", "*", "*", 3, "名詞%F1", "*"),
                new ScreenRect(290, 160, 30, 36))
            {
                PhrasePitch = new("と", [false], 2, 4, 5),
            }.WithSegmentId("s0-0"),
        };

        layer.Render(WordOverlaySession.Start(target, goKazokuTo, underlineSegmentIds: []), 1, 1d / 3);
        Assert.Equal(
            [OverlayColorRole.Low, OverlayColorRole.High, OverlayColorRole.Low, OverlayColorRole.Low, OverlayColorRole.Low],
            RenderedRoles(layer));

        var eigaTekiNi = new[]
        {
            new GroupedWord(
                new Token("映画", "映画", "映画", "エイガ", "エイガ", "エイガ", new("名詞", "普通名詞", "", ""), "*", "*", "1", 0, "C2", "*"),
                new ScreenRect(200, 220, 60, 36))
            {
                SpanPitch = new("えいが", [1], SpanPitchSource.Dictionary),
                PhrasePitch = new("えいが", [false, true, true], 0, 0, 6),
            }.WithSegmentId("s1-0"),
            new GroupedWord(
                new Token("的", "的", "的", "テキ", "テキ", "テキ", new("接尾辞", "形状詞的", "", ""), "*", "*", "*", 2, "C4", "*"),
                new ScreenRect(260, 220, 30, 36))
            {
                PhrasePitch = new("てき", [true, true], 0, 3, 6),
            }.WithSegmentId("s1-0"),
            new GroupedWord(
                new Token("に", "だ", "だ", "ニ", "ダ", "ニ", new("助動詞", "*", "", ""), "助動詞-ダ", "連用形-ニ", "*", 3, "名詞%F1", "*"),
                new ScreenRect(290, 220, 30, 36))
            {
                PhrasePitch = new("に", [true], 0, 5, 6),
            }.WithSegmentId("s1-0"),
        };

        layer.Render(WordOverlaySession.Start(target, eigaTekiNi, underlineSegmentIds: []), 1, 1d / 3);
        Assert.Equal(
            [
                OverlayColorRole.Low, OverlayColorRole.High, OverlayColorRole.High,
                OverlayColorRole.High, OverlayColorRole.High,
                OverlayColorRole.High, OverlayColorRole.Heiban,
            ],
            RenderedRoles(layer));

        var eigaPopup = PhrasePopupViewModel.ForWord(
            new KotobaSenpai.Core.PhraseAnalysis.WordMeaningView("映画", "えいが", "Noun", "movie", "", [])
            {
                LexicalPitch = eigaTekiNi[0].GetLexicalPitch(),
            });
        Assert.Equal("①", eigaPopup.PitchMarker);
        Assert.Contains("H↓LL", eigaPopup.Pitch);

        var tekiPopup = PhrasePopupViewModel.ForWord(
            new KotobaSenpai.Core.PhraseAnalysis.WordMeaningView("的", "てき", "Suffix", "-like", "", []));
        Assert.Equal(string.Empty, tekiPopup.PitchMarker);
        Assert.Equal("pitch unknown", tekiPopup.Pitch);

        var goPopup = PhrasePopupViewModel.ForWord(
            new KotobaSenpai.Core.PhraseAnalysis.WordMeaningView("ご", "ご", "Prefix", "honorific", "", []));
        Assert.Equal(string.Empty, goPopup.PitchMarker);
        Assert.Equal("pitch unknown", goPopup.Pitch);
    });

    [Fact]
    public Task Odaka_no_and_trailing_clause_render_connected_heiban_and_keep_popup_lexical() => RunOnSta(() =>
    {
        var target = Target();
        var layer = new OverlayAnnotationLayer();

        var hanaNo = new[]
        {
            new GroupedWord(
                new Token("花", "花", "花", "ハナ", "ハナ", "ハナ", new("名詞", "普通名詞", "", ""), "*", "*", "2", 0, "C3", "*"),
                new ScreenRect(200, 160, 40, 36))
            {
                SpanPitch = new("はな", [2], SpanPitchSource.Dictionary),
                PhrasePitch = new("はな", [false, true], 0, 0, 3),
            }.WithSegmentId("s0-0"),
            new GroupedWord(
                new Token("の", "の", "の", "ノ", "ノ", "ノ", new("助詞", "格助詞", "", ""), "*", "*", "*", 1, "名詞%F1", "*"),
                new ScreenRect(240, 160, 30, 36))
            {
                PhrasePitch = new("の", [true], 0, 2, 3),
            }.WithSegmentId("s0-0"),
        };
        layer.Render(WordOverlaySession.Start(target, hanaNo, underlineSegmentIds: []), 1, 1d / 3);
        Assert.Equal([OverlayColorRole.Low, OverlayColorRole.High, OverlayColorRole.High, OverlayColorRole.Heiban],
            RenderedRoles(layer));

        var hanaPopup = PhrasePopupViewModel.ForWord(
            new KotobaSenpai.Core.PhraseAnalysis.WordMeaningView("花", "はな", "Noun", "flower", "", [])
            {
                LexicalPitch = hanaNo[0].GetLexicalPitch(),
            });
        Assert.Equal("②", hanaPopup.PitchMarker);
        Assert.Contains("LH↓", hanaPopup.Pitch);

        var anoKoroNo = new[]
        {
            new GroupedWord(
                new LookupSpan(
                    [
                        new Token("あの", "あの", "あの", "アノ", "アノ", "アノ", new("連体詞", "*", "", ""), "*", "*", "0", 0, "*", "*"),
                        new Token("頃", "頃", "頃", "コロ", "コロ", "コロ", new("名詞", "普通名詞", "", ""), "*", "*", "1", 2, "C3", "*"),
                    ],
                    "あの頃",
                    []),
                [new ScreenRect(200, 220, 90, 36)],
                [
                    [new(0, 0, 2, new ScreenRect(200, 220, 60, 36))],
                    [new(0, 0, 1, new ScreenRect(260, 220, 30, 36))],
                ])
            {
                PhraseSegments =
                [
                    new("あの", 0, "あの", new("あの", [false, true], 0, 0, 2)),
                    new("頃", 2, "ころ", new("ころ", [true, false], 1, 0, 3)),
                ],
            }.WithSegmentId("s1-0"),
            new GroupedWord(
                new Token("の", "の", "の", "ノ", "ノ", "ノ", new("助詞", "格助詞", "", ""), "*", "*", "*", 3, "名詞%F1", "*"),
                new ScreenRect(290, 220, 30, 36))
            {
                PhrasePitch = new("の", [false], 1, 2, 3),
            }.WithSegmentId("s1-0"),
        };
        layer.Render(WordOverlaySession.Start(target, anoKoroNo, underlineSegmentIds: []), 1, 1d / 3);
        Assert.Equal(
            [
                OverlayColorRole.Low, OverlayColorRole.High, OverlayColorRole.Heiban,
                OverlayColorRole.High, OverlayColorRole.Low,
                OverlayColorRole.Low,
            ],
            RenderedRoles(layer));
    });

    private static OverlayColorRole[] RenderedRoles(OverlayAnnotationLayer layer)
        => layer.Canvas.Children.OfType<OverlayAnnotation>().Select(annotation => annotation.Role).ToArray();

    private sealed class EmptyPitchDictionary : IPitchAccentDictionary
    {
        public IReadOnlyDictionary<(string Surface, string Reading), IReadOnlyList<int>> FindByKeys(
            IReadOnlyCollection<(string Surface, string Reading)> keys)
            => new Dictionary<(string Surface, string Reading), IReadOnlyList<int>>();
    }

    private sealed class StubWordPitchLookup(int[] positions) : IWordPitchLookup
    {
        public IReadOnlyList<int> FindWordPitch(Token source, string reading) => positions;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Overridden_kanji_run_uses_the_combined_token_bounds_on_each_line(bool wrapped) => RunOnSta(() =>
    {
        var layer = new OverlayAnnotationLayer();
        var target = Target();
        var first = new ScreenRect(280, 160, 34, 36);
        var second = wrapped ? new ScreenRect(220, 220, 94, 30) : new ScreenRect(320, 160, 94, 36);
        var combined = new ScreenRect(280, 160, 134, 36);
        var word = new GroupedWord(new LookupSpan([Token("一", "イチ"), Token("週間", "シュウカン", 1, "*")],
            "一週間", [], "いっしゅうかん"), wrapped ? [first, second] : [combined],
            [[new(0, 0, 1, first)], [new(wrapped ? 1 : 0, 0, 2, second)]]);

        layer.Render(WordOverlaySession.Start(target, [word], underlineSegmentIds: []), 1, 1d / 3);

        var annotations = layer.Canvas.Children.OfType<OverlayAnnotation>().ToArray();
        if (wrapped)
        {
            Assert.Equal(2, annotations.Length);
            AssertFurigana(annotations[0], "いっ", first, target);
            AssertFurigana(annotations[1], "しゅうかん", second, target);
        }
        else
        {
            AssertFurigana(Assert.Single(annotations), "いっしゅうかん", combined, target);
        }
    });

    [Fact]
    public Task Refresh_replaces_only_annotations_for_the_word_whose_override_reading_or_underline_changed() => RunOnSta(() =>
    {
        var layer = new OverlayAnnotationLayer();
        var target = Target();
        var fixedWord = new GroupedWord(Token("僕", "ボク"), new ScreenRect(220, 160, 35, 36)).WithSegmentId("s0-0");
        var word = new GroupedWord(Token("額", "ガク"), new ScreenRect(220, 220, 39, 36)).WithSegmentId("s1-1");
        layer.Render(WordOverlaySession.Start(target, [fixedWord], underlineSegmentIds: ["s0-0"]), 1, 1d / 3);
        var fixedElements = layer.Canvas.Children.OfType<OverlayAnnotation>().ToArray();
        var original = Render(word, ["s0-0"]);
        Assert.Contains(original, element => element.Role == OverlayColorRole.Heiban);

        var overridden = word.WithOverriddenReading(word.Reading);
        var monochrome = Render(overridden, ["s0-0"], original);
        AssertFurigana(Assert.Single(monochrome), "がく", word.Bounds, target);
        Assert.Same(monochrome[0], Assert.Single(Render(overridden, ["s0-0"])));

        var corrected = overridden.WithOverriddenReading("ひたい");
        var changed = Render(corrected, ["s0-0"], monochrome);
        AssertFurigana(Assert.Single(changed), "ひたい", word.Bounds, target);

        var resolved = corrected with { SpanPitch = new("ひたい", [0], SpanPitchSource.Dictionary) };
        var pitch = Render(resolved, ["s0-0"], changed);
        Assert.Equal([OverlayColorRole.Low, OverlayColorRole.High, OverlayColorRole.High, OverlayColorRole.Heiban],
            pitch.Select(element => element.Role));
        var equivalent = resolved with { SpanPitch = new("ひたい", [0], SpanPitchSource.Dictionary) };
        Assert.Equal(pitch, Render(equivalent, ["s0-0"]));

        var underlined = Render(corrected, ["s0-0", "s1-1"], pitch);
        Assert.Contains(underlined, element => element.Role == OverlayColorRole.Underline);
        AssertFurigana(Assert.Single(underlined, element => element.Glyph is not null), "ひたい", word.Bounds, target);

        OverlayAnnotation[] Render(GroupedWord current, string[] underlinedSegments, OverlayAnnotation[]? old = null)
        {
            layer.Render(WordOverlaySession.Start(target, [fixedWord, current], underlineSegmentIds: underlinedSegments), 1, 1d / 3);
            var all = layer.Canvas.Children.OfType<OverlayAnnotation>().ToArray();
            Assert.All(fixedElements, element => Assert.Contains(element, all));
            if (old is not null)
                Assert.All(old, element => Assert.DoesNotContain(element, all));
            return all.Except(fixedElements).ToArray();
        }
    });

    [Fact]
    public Task MorphologicalSpanPitchRendersUnifiedContourAcrossConjugatedTokens() => RunOnSta(() =>
    {
        var layer = new OverlayAnnotationLayer();
        var stem = new ScreenRect(220, 160, 60, 36);
        var te = new ScreenRect(280, 160, 30, 36);
        var word = new GroupedWord(
            new LookupSpan(
                [
                    new Token("食べ", "食べる", "食べる", "タベ", "タベル", "タベ",
                        new("動詞", "一般", "", ""), "下一段-バ行", "連用形-一般", "2", 0, "C1", "M4@1"),
                    new Token("て", "て", "て", "テ", "テ", "テ",
                        new("助詞", "接続助詞", "", ""), "*", "*", "*", 2, "動詞%F1,形容詞%F2@-1", "*"),
                ],
                "食べる",
                []),
            [new ScreenRect(220, 160, 90, 36)],
            [[new(0, 0, 2, stem)], [new(0, 0, 1, te)]])
        {
            SpanPitch = new("たべて", [1], SpanPitchSource.MorphologicalRule),
        };

        layer.Render(WordOverlaySession.Start(Target(), [word], underlineSegmentIds: []), 1, 1d / 3);

        var annotations = layer.Canvas.Children.OfType<OverlayAnnotation>().ToArray();
        Assert.Equal([OverlayColorRole.High, OverlayColorRole.Low, OverlayColorRole.Low], RenderedRoles(layer));
        Assert.NotNull(annotations[0].Glyph);
        Assert.Null(annotations[1].Glyph);
        Assert.Null(annotations[2].Glyph);
    });

    [Fact]
    public Task Neural_fallback_compound_renders_colored_annotations_and_unknown_empty_reading_renders_dots() => RunOnSta(() =>
    {
        var layer = new OverlayAnnotationLayer();
        var compoundToken = new Token(
            "ビニール", "ビニール", "ビニール", "ビニール", "ビニール", "ビニール",
            new("名詞", "普通名詞", "", ""), "*", "*", "*", 0);
        var compoundWord = new GroupedWord(compoundToken, new ScreenRect(120, 160, 160, 36))
        {
            SpanPitch = new("びにーる", [2], SpanPitchSource.NeuralFallback),
        };
        var unknownEmptyReadingToken = new Token(
            "セツミ", "セツミ", "セツミ", "", "", "",
            new("名詞", "固有名詞", "", ""), "*", "*", "*", 0, isUnknown: true);
        var unknownWord = new GroupedWord(unknownEmptyReadingToken, new ScreenRect(300, 160, 120, 36));

        // Initial render: unknown word has empty Reading and no pitch yet -> no pitch dots.
        layer.Render(WordOverlaySession.Start(Target(), [compoundWord, unknownWord], underlineSegmentIds: []), 1, 1d / 3);
        var initialAnnotations = layer.Canvas.Children.OfType<OverlayAnnotation>().ToArray();
        Assert.Equal([OverlayColorRole.Low, OverlayColorRole.High, OverlayColorRole.Low, OverlayColorRole.Low],
            initialAnnotations.Select(a => a.Role));

        // Incremental render: unknown word gains neural PhrasePitch while Reading stays empty -> renders dots.
        var unknownWithNeuralPhrase = unknownWord with
        {
            PhrasePitch = new AccentualPhrasePitch("せつみ", [true, false, false], 1, 0, 3),
        };
        layer.Render(WordOverlaySession.Start(Target(), [compoundWord, unknownWithNeuralPhrase], underlineSegmentIds: []), 1, 1d / 3);
        var updatedAnnotations = layer.Canvas.Children.OfType<OverlayAnnotation>().ToArray();
        Assert.Equal(7, updatedAnnotations.Length);
        // Existing compound annotations retained identically.
        Assert.All(initialAnnotations, annotation => Assert.Contains(annotation, updatedAnnotations));
        Assert.Equal(
            [OverlayColorRole.High, OverlayColorRole.Low, OverlayColorRole.Low],
            updatedAnnotations.Except(initialAnnotations).Select(a => a.Role));
    });

    private static void AssertFurigana(OverlayAnnotation annotation, string reading, ScreenRect bounds, WindowTarget target)
    {
        var fontSize = bounds.Height / 3d;
        var expected = OverlayAnnotation.CreateText(reading, fontSize, OverlayColorRole.Furigana,
            new OverlayAnnotationStyle(OverlayAppearanceSettings.Default));
        Assert.Equal(expected.Role, annotation.Role);
        Assert.Equal(expected.Glyph!.ToString(CultureInfo.InvariantCulture), annotation.Glyph?.ToString(CultureInfo.InvariantCulture));
        Assert.Equal(bounds.X - target.Bounds.X + bounds.Width / 2d,
            Canvas.GetLeft(annotation) + annotation.DesiredSize.Width / 2d, precision: 6);
        Assert.Equal(bounds.Y - target.Bounds.Y - fontSize - 2, Canvas.GetTop(annotation), precision: 6);
    }

    private static WindowTarget Target() => new(new WindowHandle((nint)42), "Target", new ScreenRect(100, 100, 700, 400));

    private static Token Token(string surface, string reading, int start = 0, string aType = "0")
        => new(surface, surface, surface, reading, reading, reading, new("noun", "", "", ""), "", "", aType, start);

    private static Task RunOnSta(Action action)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                action();
                completion.SetResult();
            }
            catch (Exception exception) { completion.SetException(exception); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }
}
