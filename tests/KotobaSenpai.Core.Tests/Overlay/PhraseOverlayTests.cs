using KotobaSenpai.Core.Workflow;
using KotobaSenpai.Core.Tests.PhraseAnalysis;
using KotobaSenpai.Core.Overlay;
using KotobaSenpai.Core.Diagnostics;
using KotobaSenpai.Core.PhraseAnalysis;
using KotobaSenpai.Core.WordGrouping;
using KotobaSenpai.Core.Dictionary;
using KotobaSenpai.Core.Tokenization;
using KotobaSenpai.Core.Ocr;
using KotobaSenpai.Core.TargetWindow;
using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.Settings;

namespace KotobaSenpai.Core.Tests.Overlay;

public sealed class PhraseHoverResolverTests
{
    [Fact]
    public void Returns_minus_one_when_cursor_hits_nothing()
    {
        var groups = new[] { Group(0, 2, Rects(0, 0, 10, 10)) };
        Assert.Equal(-1, PhraseHoverResolver.Resolve(groups, 100, 100));
    }

    [Fact]
    public void Prefers_group_with_fewer_distinct_tokens()
    {
        // A short group (1 token) overlaps the longer group (2 tokens) that contains it; the cursor hits both.
        var groups = new[]
        {
            Group(0, 2, Rects(0, 0, 20, 20)),
            Group(1, 1, Rects(0, 0, 20, 20)),
        };
        Assert.Equal(1, PhraseHoverResolver.Resolve(groups, 10, 10));
    }

    [Fact]
    public void Breaks_tie_by_provider_order()
    {
        var groups = new[]
        {
            Group(1, 1, Rects(0, 0, 20, 20)),
            Group(0, 1, Rects(0, 0, 20, 20)),
        };
        Assert.Equal(1, PhraseHoverResolver.Resolve(groups, 10, 10));
    }

    [Fact]
    public void Hits_part_on_any_line_of_cross_line_group()
    {
        var groups = new[]
        {
            Group(0, 2, Rects(0, 0, 10, 10), Rects(0, 100, 10, 10)),
        };
        Assert.Equal(0, PhraseHoverResolver.Resolve(groups, 5, 105));
    }

    private static PhraseGroupView Group(int providerOrder, int distinctTokens, params PhrasePartView[] parts)
        => new(Guid.NewGuid(), "label", "type", "meaning", "grammar", providerOrder, distinctTokens, parts);

    private static PhrasePartView Rects(int x, int y, int w, int h)
        => new([new ScreenRect(x, y, w, h)]);
}

public sealed class WordMeaningValidatorTests
{
    private static readonly IReadOnlyList<LocalSpanSummary> Spans =
    [
        new LocalSpanSummary("でも", "でも", "でも", [SentenceTokenId.Parse("l0:t0"), SentenceTokenId.Parse("l0:t1")]),
        new LocalSpanSummary("食べる", "たべる", "食べる", [SentenceTokenId.Parse("l0:t2")]),
    ];

    [Fact]
    public void Accepts_valid_word_and_carries_merged_surface_and_reading()
    {
        var result = WordMeaningValidator.ValidateAndBuild(
            [Word("でも", "接続助詞", "即使", "强调让步")], Spans);
        var word = Assert.Single(result.ValidWords);
        Assert.Equal("でも", word.Headword);
        Assert.Equal("でも", word.Reading);
        Assert.Equal("接続助詞", word.Pos);
        Assert.Equal(0, result.DroppedCount);
    }

    [Fact]
    public void Accepts_valid_word_and_carries_local_pitch_summaries()
    {
        var pitch = new PitchAccentSummary("食べる", "たべる", 0, 2, "[2] LH↓L");
        var spans = new[]
        {
            new LocalSpanSummary("食べる", "たべる", "食べる", [SentenceTokenId.Parse("l0:t0")], [pitch]),
        };

        var result = WordMeaningValidator.ValidateAndBuild(
            [Word("食べる", "verb", "eat", "transitive")], spans);

        var word = Assert.Single(result.ValidWords);
        Assert.Equal([pitch], word.PitchAccents);
    }

    [Fact]
    public void Drops_word_with_unmatched_headword()
    {
        var result = WordMeaningValidator.ValidateAndBuild(
            [Word("不存在", "名詞", "学校", "名詞")], Spans);
        Assert.Empty(result.ValidWords);
        Assert.Equal(1, result.DroppedCount);
    }

    [Fact]
    public void Drops_word_that_repeats_a_headword()
    {
        var result = WordMeaningValidator.ValidateAndBuild(
            [Word("でも", "助詞", "即使", "让步"), Word("でも", "助詞", "即使", "让步")], Spans);
        Assert.Single(result.ValidWords);
        Assert.Equal(1, result.DroppedCount);
    }

    [Fact]
    public void Retains_valid_word_alongside_unmatched_one()
    {
        var result = WordMeaningValidator.ValidateAndBuild(
            [Word("不存在", "名詞", "学校", "名詞"), Word("食べる", "動詞", "吃", "他動・五段")], Spans);
        var word = Assert.Single(result.ValidWords);
        Assert.Equal("食べる", word.Headword);
        Assert.Equal(1, result.DroppedCount);
    }

    [Fact]
    public void Caps_at_max_words_per_segment()
    {
        var spans = Enumerable.Range(0, ParsedWordMeaning.MaxWordsPerSegment + 2)
            .Select(i => new LocalSpanSummary($"w{i}", $"w{i}", $"w{i}", [SentenceTokenId.Parse($"l0:t{i}")]))
            .ToArray();
        var words = Enumerable.Range(0, ParsedWordMeaning.MaxWordsPerSegment + 2)
            .Select(i => Word($"w{i}", "動詞", "吃", "他動・五段"))
            .ToArray();
        var result = WordMeaningValidator.ValidateAndBuild(words, spans);
        Assert.Equal(ParsedWordMeaning.MaxWordsPerSegment, result.ValidWords.Count);
        Assert.Equal(2, result.DroppedCount);
    }

    [Fact]
    public void Drops_oversized_pos()
    {
        var result = WordMeaningValidator.ValidateAndBuild(
            [Word("でも", new string('x', ParsedWordMeaning.MaxPosLength + 1), "即使", "让步")], Spans);
        Assert.Empty(result.ValidWords);
    }

    [Fact]
    public void Handles_a_word_that_appears_twice_without_throwing()
    {
        var spans = new[]
        {
            new LocalSpanSummary("は", "ハ", "は", [SentenceTokenId.Parse("l0:t0")]),
            new LocalSpanSummary("は", "ハ", "は", [SentenceTokenId.Parse("l0:t3")]),
        };
        var result = WordMeaningValidator.ValidateAndBuild(
            [Word("は", "助詞", "（主题）", "提示主题")], spans);
        var word = Assert.Single(result.ValidWords);
        Assert.Equal("は", word.Headword);
    }

    [Theory]
    [InlineData("額")]
    [InlineData("hitai")]
    [InlineData("ひ たい")]
    [InlineData(" ")]
    [InlineData("ひたい。")]
    [InlineData("ひたいひたいひたいひたいひたいひたいひたいひたいひたいひたいひたいひたいひたいひたいひたいひたいひたいひたいひたいひたいひたいひたい")]
    public void Invalid_readings_warn_without_dropping_meaning_or_local_pitch(string reading)
    {
        var pitch = new PitchAccentSummary("額", "ガク", 0, 0, "[0] LH");
        var result = WordMeaningValidator.ValidateAndBuild(
            [new("額", "noun", "amount", "noun", reading)],
            [new("額", "ガク", "額", [SentenceTokenId.Parse("l0:t0")], [pitch])]);

        var word = Assert.Single(result.ValidWords);
        Assert.Equal("ガク", word.Reading);
        Assert.Equal("amount", word.Meaning);
        Assert.Equal("noun", word.Pos);
        Assert.Equal("noun", word.Grammar);
        Assert.Equal([pitch], word.PitchAccents);
        Assert.False(word.HasOverriddenReading);
        Assert.Equal(0, result.DroppedCount);
        Assert.Contains("Ignoring invalid reading", Assert.Single(result.Warnings));
    }

    [Theory]
    [InlineData("は", "ハ", "わ")]
    [InlineData("額", "ガク", "がく")]
    [InlineData("額", "ガク", "")]
    [InlineData("額", "ガク", null)]
    public void Keeps_local_reading_and_pitch_when_correction_is_unneeded(string surface, string reading, string? suggested)
    {
        var pitch = new PitchAccentSummary(surface, reading, 0, 0, "[0] LH");
        var result = WordMeaningValidator.ValidateAndBuild(
            [new(surface, "noun", "meaning", "grammar", suggested)],
            [new(surface, reading, surface, [SentenceTokenId.Parse("l0:t0")], [pitch])]);

        var word = Assert.Single(result.ValidWords);
        Assert.Empty(result.Warnings);
        Assert.Equal(reading, word.Reading);
        Assert.Equal([pitch], word.PitchAccents);
        Assert.False(word.HasOverriddenReading);
    }

    [Fact]
    public void Matches_repeated_headwords_in_order_and_drops_only_excess_occurrences()
    {
        var id = SentenceTokenId.Parse("l0:t0");
        var result = WordMeaningValidator.ValidateAndBuild(
            [new("額", "noun", "forehead", "noun", "ヒタイ"), new("額", "noun", "amount", "noun", ""),
             new("額", "noun", "extra", "noun", "ひたい")],
            [new LocalSpanSummary("額", "ガク", "額", [id]) { SpanIndex = 0 },
             new LocalSpanSummary("額", "ガク", "額", [SentenceTokenId.Parse("l0:t5")]) { SpanIndex = 5 }]);

        Assert.Equal(1, result.DroppedCount);
        Assert.Collection(result.ValidWords,
            first =>
            {
                Assert.Equal(0, first.SpanIndex);
                Assert.Equal("ひたい", first.Reading);
                Assert.Equal("forehead", first.Meaning);
                Assert.True(first.HasOverriddenReading);
                Assert.Empty(first.PitchAccents!);
            },
            second =>
            {
                Assert.Equal(5, second.SpanIndex);
                Assert.Equal("ガク", second.Reading);
                Assert.Equal("amount", second.Meaning);
                Assert.False(second.HasOverriddenReading);
            });
    }

    private static ParsedWordMeaning Word(string headword, string pos, string meaning, string grammar)
        => new(headword, pos, meaning, grammar);
}

public sealed class PhraseSessionTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(25)]
    [InlineData(40)]
    public void Group_membership_excludes_the_empty_area_inside_a_wrapped_words_union_bounds(int y)
    {
        var target = new WindowTarget(new WindowHandle((nint)1), "Target", new ScreenRect(0, 0, 300, 100));
        var wrapped = new GroupedWord(TokenOf("気がかり", "きがかり"),
            [new ScreenRect(200, 0, 10, 20), new ScreenRect(0, 40, 30, 20)]);
        var neighbor = new GroupedWord(TokenOf("彼女", "かのじょ"), new ScreenRect(100, y, 20, 10));
        var meaning = new WordMeaningView(neighbor.Surface, neighbor.Reading, "Pronoun", "She", "");
        var session = WordOverlaySession.Start(target, [wrapped, neighbor], wordMeanings: [meaning]);
        var group = new PhraseGroupView(Guid.NewGuid(), neighbor.Surface, "word", "She", "", 0, 1,
            [new PhrasePartView(neighbor.Rects)]);

        Assert.Equal([1], session.GetCoveredWordIndices(group));
        Assert.Equal([meaning], session.GetCoveredWordMeanings(group));
    }

    [Fact]
    public void Session_carries_phrase_groups_and_warning()
    {
        var target = new WindowTarget(new WindowHandle((nint)1), "VN", new ScreenRect(0, 0, 100, 100));
        var group = new PhraseGroupView(Guid.NewGuid(), "label", "type", "m", "g", 0, 1,
            [new PhrasePartView([new ScreenRect(0, 0, 10, 10)])]);
        var session = WordOverlaySession.Start(target, [], [group], "provider timed out");

        Assert.Single(session.PhraseGroups);
        Assert.Equal("provider timed out", session.PhraseWarning);
    }

    [Fact]
    public void Session_defaults_to_empty_phrase_groups()
    {
        var target = new WindowTarget(new WindowHandle((nint)1), "VN", new ScreenRect(0, 0, 100, 100));
        var session = WordOverlaySession.Start(target, []);
        Assert.Empty(session.PhraseGroups);
        Assert.Null(session.PhraseWarning);
    }

    [Fact]
    public void Session_maps_word_meaning_by_merged_surface_and_reading()
    {
        var target = new WindowTarget(new WindowHandle((nint)1), "VN", new ScreenRect(0, 0, 100, 100));
        var word = new GroupedWord(TokenOf("でも", "でも"), new ScreenRect(0, 0, 20, 20));
        var meaning = new WordMeaningView("でも", "でも", "接続助詞", "即使", "让步");
        var session = WordOverlaySession.Start(target, [word], wordMeanings: [meaning]);

        Assert.Equal(meaning, session.TryGetMeaning(word));
        Assert.Null(session.TryGetMeaning(new GroupedWord(TokenOf("食べる", "たべる"), new ScreenRect(0, 0, 20, 20))));
    }

    [Fact]
    public void Covered_word_meanings_fall_back_to_local_reading_and_pitch()
    {
        var target = new WindowTarget(new WindowHandle((nint)1), "VN", new ScreenRect(0, 0, 100, 100));
        var word = new GroupedWord(TokenOf("東京", "とうきょう", "2"), new ScreenRect(0, 0, 20, 20));
        var group = new PhraseGroupView(Guid.NewGuid(), "label", "type", "m", "g", 0, 1,
            [new PhrasePartView([word.Bounds])]);
        var session = WordOverlaySession.Start(target, [word]);

        var meaning = Assert.Single(session.GetCoveredWordMeanings(group));
        Assert.Equal("東京", meaning.Headword);
        Assert.Equal("とうきょう", meaning.Reading);
        Assert.Equal("[2] LH↓LL", meaning.PitchAccentText);
        Assert.Empty(meaning.Meaning);
    }

    [Fact]
    public void Session_lines_emit_one_per_rect_for_a_cross_line_word()
    {
        var target = new WindowTarget(new WindowHandle((nint)1), "VN", new ScreenRect(0, 0, 100, 100));
        var word = new GroupedWord(TokenOf("世界", "せかい"),
            [new ScreenRect(0, 0, 10, 20), new ScreenRect(0, 100, 10, 20)]);
        var session = WordOverlaySession.Start(target, [word]);

        Assert.Equal(2, session.Lines.Count);
        Assert.Equal(18, session.Lines[0].Y); // rect bottom - 2
        Assert.Equal(118, session.Lines[1].Y);
    }

    [Fact]
    public void Session_lines_include_only_requested_successful_segments()
    {
        var target = new WindowTarget(new WindowHandle((nint)1), "VN", new ScreenRect(0, 0, 100, 100));
        var first = new GroupedWord(TokenOf("彼", "かれ"), new ScreenRect(0, 0, 10, 20)).WithSegmentId("s0-0");
        var second = new GroupedWord(TokenOf("は", "は"), new ScreenRect(10, 0, 10, 20)).WithSegmentId("s1-1");
        var session = WordOverlaySession.Start(target, [first, second], underlineSegmentIds: ["s0-0"]);

        Assert.Single(session.Lines);
        Assert.Equal(0, session.Lines[0].X);
    }

    [Fact]
    public void Group_member_meanings_filters_words_without_meaning()
    {
        var target = new WindowTarget(new WindowHandle((nint)1), "VN", new ScreenRect(0, 0, 100, 100));
        var w0 = new GroupedWord(TokenOf("あ", "あ"), new ScreenRect(0, 0, 10, 20));
        var w1 = new GroupedWord(TokenOf("食べる", "たべる"), new ScreenRect(10, 0, 10, 20));
        var w2 = new GroupedWord(TokenOf("う", "う"), new ScreenRect(20, 0, 10, 20));
        var meaning = new WordMeaningView("食べる", "たべる", "他動・五段", "吃", "动词");
        var session = WordOverlaySession.Start(target, [w0, w1, w2], wordMeanings: [meaning]);
        var group = new PhraseGroupView(Guid.NewGuid(), "label", "type", "m", "g", 0, 2,
            [new PhrasePartView([new ScreenRect(0, 0, 20, 20)])]); // covers w0 + w1

        var memberMeanings = session.GetCoveredWordIndices(group)
            .Select(i => session.Words[i])
            .Select(session.TryGetMeaning)
            .Where(m => m is not null)
            .Cast<WordMeaningView>()
            .ToArray();
        Assert.Equal([meaning], memberMeanings);
    }

    [Fact]
    public void Session_maps_repeated_word_to_single_meaning_without_throwing()
    {
        var target = new WindowTarget(new WindowHandle((nint)1), "VN", new ScreenRect(0, 0, 100, 100));
        var meaning = new WordMeaningView("は", "ハ", "助詞", "（主题）", "提示主题");
        var session = WordOverlaySession.Start(target,
            [
                new GroupedWord(TokenOf("は", "ハ"), new ScreenRect(0, 0, 10, 20)),
                new GroupedWord(TokenOf("は", "ハ"), new ScreenRect(20, 0, 10, 20)),
            ],
            wordMeanings: [meaning]);

        Assert.Equal(meaning, session.TryGetMeaning(session.Words[0]));
        Assert.Equal(meaning, session.TryGetMeaning(session.Words[1]));
    }

    [Fact]
    public void Session_uses_corrected_local_reading_for_hover_meaning()
    {
        var target = new WindowTarget(new WindowHandle((nint)1), "VN", new ScreenRect(0, 0, 100, 100));
        var word = new GroupedWord(TokenOf("草十郎", "くさじゅうろう"), new ScreenRect(0, 0, 30, 20))
            .WithOverriddenReading("そうじゅうろう")
            .WithSegment("s0-0", 0);
        var meaning = new WordMeaningView("草十郎", "くさじゅうろう", "名詞", "草十郎", "")
        {
            SegmentId = "s0-0",
            SpanIndex = 0,
            HasOverriddenReading = true,
        };
        var session = WordOverlaySession.Start(target, [word], wordMeanings: [meaning]);

        var hoverMeaning = Assert.IsType<WordMeaningView>(session.TryGetMeaning(word));
        Assert.Equal("そうじゅうろう", hoverMeaning.Reading);
        Assert.True(hoverMeaning.HasOverriddenReading);
    }

    [Fact]
    public void Group_hover_covers_only_member_word_underlines()
    {
        var target = new WindowTarget(new WindowHandle((nint)1), "VN", new ScreenRect(0, 0, 100, 100));
        // Words at x=0..10 (w0), x=10..20 (w1), x=20..30 (w2); a group covering only w1's rect.
        var w0 = new GroupedWord(TokenOf("あ", "あ"), new ScreenRect(0, 0, 10, 20));
        var w1 = new GroupedWord(TokenOf("でも", "でも"), new ScreenRect(10, 0, 10, 20));
        var w2 = new GroupedWord(TokenOf("う", "う"), new ScreenRect(20, 0, 10, 20));
        var session = WordOverlaySession.Start(target, [w0, w1, w2]);
        var group = new PhraseGroupView(Guid.NewGuid(), "label", "type", "m", "g", 0, 1,
            [new PhrasePartView([new ScreenRect(10, 0, 10, 20)])]);

        var covered = session.GetCoveredWordIndices(group);
        Assert.Equal([1], covered);
    }

    private static Token TokenOf(string surface, string reading, string aType = "")
        => new(surface, reading, surface, reading, surface, reading,
            new PartsOfSpeech("", "", "", ""), "", "", aType, 0);
}

public sealed class PhraseFallbackTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("false")]
    [InlineData("true")]
    public async Task App_service_always_runs_cloud_analysis_regardless_of_legacy_setting(string? legacyValue)
    {
        var analyzer = new FakeAnalyzer(PhraseAnalysisOutcome.Success);
        var (service, overlay, _) = BuildService(analyzer, new FakeSettings(legacyValue));
        await service.RecognizeAndShowAsync(Target());

        Assert.Single(analyzer.RecognitionIds);
        Assert.Equal(2, overlay.Sessions.Count);
        Assert.Single(overlay.Session!.Words);
        Assert.Empty(overlay.Session.PhraseGroups);
        Assert.Null(overlay.Session.PhraseWarning);
    }

    [Fact]
    public async Task App_service_keeps_local_words_when_provider_unavailable()
    {
        var (service, overlay, _) = BuildService(
            analyzer: new FakeAnalyzer(PhraseAnalysisOutcome.NoKey),
            settings: new FakeSettings("true"));
        await service.RecognizeAndShowAsync(Target());

        Assert.Single(overlay.Session!.Words);
        Assert.Empty(overlay.Session.PhraseGroups);
        Assert.NotNull(overlay.Session.PhraseWarning);
        Assert.Empty(overlay.Session.Lines);
    }

    [Fact]
    public async Task App_service_publishes_furigana_before_provider_and_lines_after_success()
    {
        var release = new TaskCompletionSource<PhraseAnalysisResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var analyzer = new BlockingAnalyzer(release);
        var (service, overlay, _) = BuildService(analyzer, new FakeSettings("true"));

        var recognition = service.RecognizeAndShowAsync(Target());
        await overlay.FirstShown.Task.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.Single(overlay.Sessions);
        Assert.Empty(overlay.Sessions[0].Lines);
        release.SetResult(new PhraseAnalysisResult(PhraseAnalysisOutcome.Success, []));

        await recognition;

        Assert.Equal(2, overlay.Sessions.Count);
        Assert.Single(overlay.Sessions[1].Lines);
    }

    [Fact]
    public async Task App_service_does_not_publish_after_hide_supersedes_pending_analysis()
    {
        var release = new TaskCompletionSource<PhraseAnalysisResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var (service, overlay, _) = BuildService(new BlockingAnalyzer(release), new FakeSettings("true"));

        var recognition = service.RecognizeAndShowAsync(Target());
        await overlay.FirstShown.Task.WaitAsync(TimeSpan.FromSeconds(2));
        service.Hide();
        release.SetResult(new PhraseAnalysisResult(PhraseAnalysisOutcome.Success, []));

        await recognition;

        Assert.Single(overlay.Sessions);
        Assert.Null(overlay.Session);
    }

    [Fact]
    public async Task Newer_recognition_replaces_older_pending_analysis()
    {
        var firstRelease = new TaskCompletionSource<PhraseAnalysisResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondRelease = new TaskCompletionSource<PhraseAnalysisResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var analyzer = new SequencedBlockingAnalyzer(firstRelease, secondRelease);
        var (service, overlay, _) = BuildService(analyzer, new FakeSettings("true"));

        var first = service.RecognizeAndShowAsync(Target());
        await overlay.FirstShown.Task.WaitAsync(TimeSpan.FromSeconds(2));
        var second = service.RecognizeAndShowAsync(Target());
        await overlay.SecondShown.Task.WaitAsync(TimeSpan.FromSeconds(2));

        firstRelease.SetResult(new PhraseAnalysisResult(PhraseAnalysisOutcome.Success, []));
        await first;
        Assert.Equal(2, overlay.Sessions.Count);

        secondRelease.SetResult(new PhraseAnalysisResult(PhraseAnalysisOutcome.Success, []));
        await second;
        Assert.Equal(3, overlay.Sessions.Count);
    }

    [Fact]
    public async Task App_service_maps_valid_cloud_phrase_group_to_screen()
    {
        var analyzer = new FakeAnalyzer(PhraseAnalysisOutcome.Success,
            new ParsedPhraseGroup("g1", "grammar", [[SentenceTokenId.Parse("l0:t0")]], "彼は", "他是", "主语助词"));
        var (service, overlay, _) = BuildService(analyzer, new FakeSettings("true"));
        await service.RecognizeAndShowAsync(Target());

        var group = Assert.Single(overlay.Session!.PhraseGroups);
        Assert.Equal("他是", group.Meaning);
        Assert.NotEqual(Guid.Empty, group.SessionGroupId);
        // Frame 100x50 → window 200x100 (2x scale), part box (0,0,10,20) → screen (0,0,20,40).
        var rect = Assert.Single(group.Parts[0].Rects);
        Assert.Equal(new ScreenRect(0, 0, 20, 40), rect);
    }

    [Fact]
    public async Task App_service_propagates_one_id_to_local_and_phrase_diagnostics()
    {
        var analyzer = new FakeAnalyzer(PhraseAnalysisOutcome.Success);
        var diagnostics = new FakeDiagnosticReporter();
        var (service, _, recognizer) = BuildService(analyzer, new FakeSettings("true"), diagnostics);

        await service.RecognizeAndShowAsync(Target());

        var recognitionId = Assert.Single(recognizer.RecognitionIds);
        Assert.Equal(recognitionId, Assert.Single(analyzer.RecognitionIds));
        Assert.Equal(recognitionId, Assert.Single(diagnostics.TokenRecognitionIds));
        Assert.Equal(recognitionId, Assert.Single(diagnostics.PhraseRecognitionIds));
    }

    [Fact]
    public async Task Each_recognition_gets_a_distinct_id()
    {
        var diagnostics = new FakeDiagnosticReporter();
        var (service, _, recognizer) = BuildService(new FakeAnalyzer(PhraseAnalysisOutcome.Success), new FakeSettings("false"), diagnostics);

        await service.RecognizeAndShowAsync(Target());
        await service.RecognizeAndShowAsync(Target());

        Assert.Equal(2, recognizer.RecognitionIds.Count);
        Assert.NotEqual(recognizer.RecognitionIds[0], recognizer.RecognitionIds[1]);
        Assert.Equal(recognizer.RecognitionIds, diagnostics.TokenRecognitionIds);
    }

    private static WindowTarget Target() => new(new WindowHandle((nint)42), "VN", new ScreenRect(0, 0, 200, 100));

public sealed class PhraseOrchestratorConcurrencyTests
{
    private static OcrLine Line(string text)
        => new(text.Select((c, i) => new OcrWord(c.ToString(), new ScreenRect(i * 10, 0, 10, 20))).ToArray());

    private static readonly IReadOnlyList<OcrLine> FourSegments =
        [Line("ご。"), Line("き。"), Line("ち。"), Line("は。")];

    [Fact]
    public async Task Runs_segments_concurrently_and_preserves_order()
    {
        var analyzer = new TrackingAnalyzer(request => Success(request));
        var orchestrator = new PhraseAnalysisOrchestrator(
            analyzer, new SentenceSegmenter(), new SentenceTokenBuilder(new CharTokenizer()));

        var run = await orchestrator.AnalyzeAsync(Guid.NewGuid(), FourSegments);

        Assert.Equal(4, run.Groups.Count);
        // Order matches segment order (Task.WhenAll preserves order).
        Assert.Equal(["s0-0", "s1-1", "s2-2", "s3-3"], run.Groups.Select(g => g.Label).ToArray());
        // At least once several requests were in flight, proving concurrency rather than serialization.
        Assert.True(analyzer.MaxInFlight > 1, $"expected concurrent calls, max in-flight was {analyzer.MaxInFlight}");
    }

    [Fact]
    public async Task Continues_with_other_segments_when_one_fails()
    {
        var analyzer = new TrackingAnalyzer(request =>
            request.SegmentId == "s0-0"
                ? new PhraseAnalysisResult(PhraseAnalysisOutcome.NoKey, [], null)
                : Success(request));
        var orchestrator = new PhraseAnalysisOrchestrator(
            analyzer, new SentenceSegmenter(), new SentenceTokenBuilder(new CharTokenizer()));

        var run = await orchestrator.AnalyzeAsync(Guid.NewGuid(), FourSegments);

        Assert.Equal(PhraseAnalysisOutcome.Success, run.Outcome);
        Assert.Equal(3, run.Groups.Count);
        Assert.NotNull(run.Warning);
        Assert.Contains("requires provider configuration", run.Warning);
        Assert.Equal(["s1-1", "s2-2", "s3-3"], run.SuccessfulSegmentIds.OrderBy(id => id).ToArray());
    }

    [Fact]
    public async Task Tracks_successful_segment_when_provider_returns_no_groups()
    {
        var analyzer = new TrackingAnalyzer(_ => new PhraseAnalysisResult(PhraseAnalysisOutcome.Success, []));
        var orchestrator = new PhraseAnalysisOrchestrator(
            analyzer, new SentenceSegmenter(), new SentenceTokenBuilder(new CharTokenizer()));

        var run = await orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line("ご。")]);

        Assert.Equal(["s0-0"], run.SuccessfulSegmentIds);
    }

    [Fact]
    public async Task Returns_cancelled_when_cancelled_before_requests_run()
    {
        var analyzer = new TrackingAnalyzer(request => Success(request));
        var orchestrator = new PhraseAnalysisOrchestrator(
            analyzer, new SentenceSegmenter(), new SentenceTokenBuilder(new CharTokenizer()));

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var run = await orchestrator.AnalyzeAsync(Guid.NewGuid(), FourSegments, cts.Token);

        Assert.Equal(PhraseAnalysisOutcome.Cancelled, run.Outcome);
        Assert.Empty(run.Groups);
    }

    private static PhraseAnalysisResult Success(PhraseAnalysisRequest request)
        => new(PhraseAnalysisOutcome.Success,
            [new ParsedPhraseGroup(request.SegmentId, "grammar", [[request.Tokens[0].Id]], request.SegmentId, "意思", "语法")]);

    private sealed class TrackingAnalyzer : ILlmPhraseAnalyzer
    {
        private readonly Func<PhraseAnalysisRequest, PhraseAnalysisResult> _respond;
        private int _inFlight;
        private int _maxInFlight;

        public TrackingAnalyzer(Func<PhraseAnalysisRequest, PhraseAnalysisResult> respond) => _respond = respond;

        public int MaxInFlight => Volatile.Read(ref _maxInFlight);

        public async Task<PhraseAnalysisResult> AnalyzeAsync(
            PhraseAnalysisRequest request, CancellationToken cancellationToken = default)
        {
            var now = Interlocked.Increment(ref _inFlight);
            int observed;
            while (now > (observed = Volatile.Read(ref _maxInFlight)))
                Interlocked.CompareExchange(ref _maxInFlight, now, observed);

            try
            {
                await Task.Delay(10, cancellationToken).ConfigureAwait(false);
                return _respond(request);
            }
            finally
            {
                Interlocked.Decrement(ref _inFlight);
            }
        }
    }
}

    private static (WordOverlayApplicationService Service, FakeOverlay Overlay, FakeRecognizer Recognizer) BuildService(
        ILlmPhraseAnalyzer analyzer,
        ISettingsService settings,
        FakeDiagnosticReporter? diagnostics = null)
    {
        var phraseOrchestrator = new PhraseAnalysisOrchestrator(analyzer, new SentenceSegmenter(), new SentenceTokenBuilder(new CharTokenizer(), new IdentitySpanResolver()));
        var overlay = new FakeOverlay();
        var recognizer = new FakeRecognizer();
        var service = new WordOverlayApplicationService(
            recognizer,
            new WordGroupingService(new CharTokenizer(), new SentenceSegmenter(), new IdentitySpanResolver()),
            overlay,
            phraseOrchestrator,
            new WordOverlayWorkflowOptions(Diagnostics: diagnostics, Settings: settings));

        return (service, overlay, recognizer);
    }

    private sealed class FakeSettings : KotobaSenpai.TestSupport.SettingsStub
    {
        private readonly string? _enabled;
        public FakeSettings(string? enabled) => _enabled = enabled;
        public override string? GetValue(string key) => key == "PhraseGroupsEnabled" ? _enabled : null;
        public override void SetValue(string key, string? value) { }
    }

    private sealed class FakeAnalyzer : ILlmPhraseAnalyzer
    {
        private readonly PhraseAnalysisOutcome _outcome;
        private readonly ParsedPhraseGroup[] _groups;
        public List<Guid> RecognitionIds { get; } = [];
        public FakeAnalyzer(PhraseAnalysisOutcome outcome, params ParsedPhraseGroup[] groups)
            => (_outcome, _groups) = (outcome, groups);

        public Task<PhraseAnalysisResult> AnalyzeAsync(PhraseAnalysisRequest request, CancellationToken ct = default)
        {
            RecognitionIds.Add(request.RecognitionId);
            return Task.FromResult(new PhraseAnalysisResult(_outcome, _groups));
        }
    }

    private sealed class BlockingAnalyzer : ILlmPhraseAnalyzer
    {
        private readonly TaskCompletionSource<PhraseAnalysisResult> _release;

        public BlockingAnalyzer(TaskCompletionSource<PhraseAnalysisResult> release) => _release = release;

        public Task<PhraseAnalysisResult> AnalyzeAsync(PhraseAnalysisRequest request, CancellationToken ct = default)
            => _release.Task;
    }

    private sealed class SequencedBlockingAnalyzer : ILlmPhraseAnalyzer
    {
        private readonly TaskCompletionSource<PhraseAnalysisResult>[] _releases;
        private int _calls;

        public SequencedBlockingAnalyzer(params TaskCompletionSource<PhraseAnalysisResult>[] releases)
            => _releases = releases;

        public Task<PhraseAnalysisResult> AnalyzeAsync(PhraseAnalysisRequest request, CancellationToken ct = default)
            => _releases[Interlocked.Increment(ref _calls) - 1].Task;
    }

    private sealed class FakeRecognizer : IWindowWordRecognizer
    {
        public List<Guid> RecognitionIds { get; } = [];

        public Task<WordRecognitionResult> RecognizeAsync(Guid recognitionId, WindowTarget target, CancellationToken cancellationToken = default, ScreenRect? region = null)
        {
            RecognitionIds.Add(recognitionId);
            return Task.FromResult(new WordRecognitionResult(100, 50,
                [new OcrLine([new OcrWord("彼", new ScreenRect(0, 0, 10, 20))])]));
        }
    }

    private sealed class FakeDiagnosticReporter : IDiagnosticReporter
    {
        public List<Guid> TokenRecognitionIds { get; } = [];
        public List<Guid> PhraseRecognitionIds { get; } = [];

        public void RecordTokens(Guid recognitionId, WindowTarget target, IReadOnlyList<GroupedWord> groupedWords)
            => TokenRecognitionIds.Add(recognitionId);

        public void RecordPhraseAnalysis(Guid recognitionId, PhraseAnalysisOutcome outcome, IReadOnlyList<PhraseGroupView> groups, string? warning)
            => PhraseRecognitionIds.Add(recognitionId);

        public void RecordLlmExchange(Guid recognitionId, string segmentId, string requestJson, string responseJson, string groupsJson, string wordsJson) { }
    }

    /// <summary>Keeps every candidate word as its own span so grouping preserves the recognizer's words in this integration test.</summary>
    private sealed class IdentitySpanResolver : ITokenSpanResolver
    {
        public IReadOnlyList<LookupSpan> Resolve(IReadOnlyList<Token> tokens)
            => tokens.Select(t => new LookupSpan([t], t.Surface, [])).ToArray();
    }

    private sealed class FakeOverlay : IOverlayRenderer
    {
        public void Suspend() { }
        public WordOverlaySession? Session { get; private set; }
        public List<WordOverlaySession> Sessions { get; } = new();
        public TaskCompletionSource<bool> FirstShown { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> SecondShown { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void Show(WordOverlaySession session, Func<bool>? canRender = null)
        {
            Session = session;
            Sessions.Add(session);
            FirstShown.TrySetResult(true);
            if (Sessions.Count == 2)
                SecondShown.TrySetResult(true);
        }
        public void Hide() => Session = null;
    }
}
