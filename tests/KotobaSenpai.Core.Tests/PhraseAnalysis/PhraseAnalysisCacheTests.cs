using KotobaSenpai.Core.Ocr;
using KotobaSenpai.Core.PhraseAnalysis;
using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.Tokenization;
using KotobaSenpai.Core.Logging;
using System.Globalization;
using KotobaSenpai.Core.Settings;
using KotobaSenpai.Core.Overlay;
using KotobaSenpai.Core.TargetWindow;
using KotobaSenpai.Core.WordGrouping;

namespace KotobaSenpai.Core.Tests.PhraseAnalysis;

public sealed class PhraseAnalysisCacheTests
{
    [Fact]
    public async Task Completed_block_boundaries_survive_translation_mode_changes_without_reusing_the_wrong_results()
    {
        var preferences = new SentenceTranslationPreferences(new TranslationSettings());
        var analyzer = new PendingAnalyzer();
        analyzer.Release.SetResult(new PhraseAnalysisResult(PhraseAnalysisOutcome.Success, []));
        var orchestrator = new PhraseAnalysisOrchestrator(analyzer, tokenBuilder: new SentenceTokenBuilder(new CharTokenizer()),
            sentenceTranslation: preferences);
        await orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line("「引用」")]);
        preferences.Enabled = false;
        await orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line("「引用」という説明。")]);
        preferences.Enabled = true;
        await orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line("「引用」という説明。")]);

        Assert.Equal([("「引用」", true), ("「引用」", false), ("という説明。", false), ("という説明。", true)],
            analyzer.Requests.Select(request => (request.SegmentText, request.IncludeSentenceTranslation)));
    }

    [Fact]
    public async Task Completed_block_boundaries_are_forgotten_when_the_cache_is_cleared()
    {
        var analyzer = new PendingAnalyzer();
        analyzer.Release.SetResult(new PhraseAnalysisResult(PhraseAnalysisOutcome.Success, []));
        var orchestrator = Create(analyzer);
        await orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line("「引用」")]);
        orchestrator.ClearCache();

        await orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line("「引用」"), Line("という説明。", 30)]);

        Assert.Equal(["「引用」", "「引用」という説明。"], analyzer.Requests.Select(request => request.SegmentText));
    }

    [Theory]
    [InlineData("続き", PhraseAnalysisOutcome.Success)]
    [InlineData("「引用」", PhraseAnalysisOutcome.TransportError)]
    public async Task Incomplete_or_failed_blocks_do_not_freeze_a_boundary(string previous, PhraseAnalysisOutcome outcome)
    {
        var analyzer = new PendingAnalyzer();
        analyzer.Release.SetResult(new PhraseAnalysisResult(outcome, []));
        var orchestrator = Create(analyzer);
        await orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line(previous)]);

        await orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line(previous), Line("という説明。", 30)]);

        Assert.Equal([previous, previous + "という説明。"], analyzer.Requests.Select(request => request.SegmentText));
    }

    [Fact]
    public async Task A_completed_block_in_flight_is_not_resent_with_appended_narration()
    {
        var analyzer = new PendingAnalyzer();
        var orchestrator = Create(analyzer);
        var first = orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line("「引用」")]);
        var second = orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line("「引用」という説明。")]);
        try
        {
            Assert.Equal(["「引用」", "という説明。"], analyzer.Requests.Select(request => request.SegmentText));
        }
        finally
        {
            analyzer.Release.TrySetResult(new PhraseAnalysisResult(PhraseAnalysisOutcome.Success, []));
            await Task.WhenAll(first, second);
        }
    }

    [Fact]
    public async Task A_single_leading_ocr_character_change_reuses_the_completed_sentence()
    {
        var analyzer = new RecordingAnalysisAnalyzer();
        var orchestrator = Create(analyzer);
        var oldSentence = "いだから、何がいいんだろうか。";
        var correctedSentence = "だから、何がいいんだろうか。";
        await orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line(oldSentence)]);

        await orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line(correctedSentence + "次の文。")]);

        Assert.Equal([oldSentence, "次の文。"], analyzer.Requests.Select(request => request.SegmentText));
    }

    [Theory]
    [InlineData("「うちもあんがい、時代錯誤な家だった」", "いうちもあんがい、時代錯誤な家だった」")]
    [InlineData("「うちもあんがい、時代錯誤な家だった。", "いうちもあんがい、時代錯誤な家だった」")]
    [InlineData("「うちもあんがい、時代錯誤な家だった。", "「うちもあんがい、時代錯誤な家だった」")]
    [InlineData("「うちもあんがい、時代錯誤な家だった。", "いうちもあんがい、時代錯誤な家だった。")]
    [InlineData("「うちもあんがい、時代錯誤な家だった？", "いうちもあんがい、時代錯誤な家だった」")]
    [InlineData("「うちもあんがい、時代錯誤な家だった」", "「うちもあんがい、時代錯誤な家だった。」")]
    [InlineData("今日は晴れ。", "明日は晴れ。")]
    [InlineData("今日は晴れ。", "今日は晴れ雨")]
    [InlineData("今日は晴れ。", "事今日は晴れ。")]
    [InlineData("今日は晴れ。", "今日は晴れ。事")]
    [InlineData("今日は晴れ。", "今日は晴れ")]
    [InlineData("今日は晴れ。", "日は晴れ。")]
    [InlineData("今日は晴れ。", "今日はは晴れ。")]
    [InlineData("今日は晴れ。", "事今日は晴れ。事")]
    [InlineData("同じ。", "同じ？")]
    [InlineData("同じ。", "同じ、")]
    public async Task Small_ocr_variants_only_send_the_new_sentence(string previous, string current)
    {
        const string first = "「……なんだ、人のことは言えないか。";
        const string third = "「なんとなく愉快な気持ちになって、";
        var analyzer = new RecordingAnalysisAnalyzer();
        var orchestrator = Create(analyzer);
        await orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line(first), Line(previous, 30)]);

        var plan = orchestrator.PrepareAnalysis(Guid.NewGuid(), [Line("「" + first), Line(current, 30), Line(third, 60)]);
        var preview = orchestrator.GetCachedAnalysis(plan);
        var run = await orchestrator.AnalyzeAsync(plan);

        Assert.Equal([first, previous, third], analyzer.Requests.Select(request => request.SegmentText));
        Assert.Equal(["「" + first, current, third], preview.Sentences.Select(sentence => sentence.SourceText));
        Assert.Equal([SentenceTranslationState.Ready, SentenceTranslationState.Ready, SentenceTranslationState.Pending],
            preview.Sentences.Select(sentence => sentence.State));
        Assert.Equal(["s0-0", "s1-1", "s2-2"], run.Sentences.Select(sentence => sentence.SegmentId));
    }

    [Fact]
    public async Task Extra_leading_character_stays_with_its_sentence_when_new_text_shares_the_line()
    {
        var analyzer = new RecordingAnalysisAnalyzer();
        var orchestrator = Create(analyzer);
        await orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line("今日は晴れ。")]);
        var run = await orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line("事今日は晴れ。次の文。")]);
        Assert.Equal(["今日は晴れ。", "次の文。"], analyzer.Requests.Select(request => request.SegmentText));
        Assert.Equal(["事今日は晴れ。", "次の文。"], run.Sentences.Select(sentence => sentence.SourceText));
    }

    [Fact]
    public async Task Repeated_edge_noise_keeps_the_completed_boundary_after_the_period_disappears()
    {
        var analyzer = new RecordingAnalysisAnalyzer();
        var orchestrator = Create(analyzer);
        await orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line("今日は晴れ。")]);
        await orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line("今日は晴れ")]);
        await orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line("今日は晴れ"), Line("次の文。", 30)]);
        Assert.Equal(["今日は晴れ。", "次の文。"], analyzer.Requests.Select(request => request.SegmentText));
    }

    [Fact]
    public async Task Similar_sentences_in_the_same_frame_still_get_separate_analyses()
    {
        var analyzer = new RecordingAnalysisAnalyzer();
        var orchestrator = Create(analyzer);
        await orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line("今日は晴れ。"), Line("明日は晴れ。", 30)]);
        Assert.Equal(["今日は晴れ。", "明日は晴れ。"], analyzer.Requests.Select(request => request.SegmentText));
    }

    [Fact]
    public async Task Dialogue_edge_noise_shares_pending_analysis_and_rebinds_unchanged_content()
    {
        var analyzer = new PendingAnalyzer();
        var orchestrator = Create(analyzer);
        var first = orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line("「うちもあんがい、時代錯誤な家だった。")]);
        var next = orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line("いうちもあんがい、時代錯誤な家だった」", 30)]);
        var token = analyzer.Requests[0].Tokens[1];
        analyzer.Release.SetResult(new PhraseAnalysisResult(PhraseAnalysisOutcome.Success,
            [new ParsedPhraseGroup("content", "grammar", [[token.Id]], "label", "meaning", "grammar")])
            { Translation = "Translation" });
        var runs = await Task.WhenAll(first, next);

        Assert.Single(analyzer.Requests);
        Assert.Equal("Translation", Assert.Single(runs[1].Sentences).Translation);
        var group = Assert.Single(runs[1].Groups);
        Assert.Equal(Assert.Single(runs[0].Groups).SessionGroupId, group.SessionGroupId);
        Assert.Equal(new ScreenRect(10, 30, 10, 20), Assert.Single(Assert.Single(group.Parts).Rects));
    }

    [Fact]
    public async Task Completed_multi_line_block_is_reused_when_ocr_changes_punctuation_and_splits_it()
    {
        var analyzer = new RecordingAnalysisAnalyzer();
        var orchestrator = Create(analyzer);
        var previousLines = new[]
        {
            "「遠い、坂道がきつい、",
            "「それ以前に通学路が獣道と化している、",
            "「等々の理由で二十年前まで閉校していた三咲高校だったが、",
            "三咲市に本拠地を持つ某デパートグループからの寄付金をも",
            "とに新校舎を設立。",
        };
        await orchestrator.AnalyzeAsync(Guid.NewGuid(), previousLines
            .Select((text, index) => Line(text, index * 30)).ToArray());

        var currentLines = new[]
        {
            "事遠い、坂道がきつい、",
            "、それ以前に通学路が獣道と化している。",
            "、等々の理由で二十年前まで閉校していた三咲高校だったが",
            "三咲市に本拠地を持つ某デパートグループからの寄付金をも",
            "とに新校舎を設立。",
            "、かくて、森の校舎は旧校舎として忘れ去られる事になり、",
            "三咲高校は再び学舎として開かれた。",
        };
        await orchestrator.AnalyzeAsync(Guid.NewGuid(), currentLines
            .Select((text, index) => Line(text, index * 30)).ToArray());

        Assert.True(analyzer.Requests.Count == 2,
            string.Join(" || ", analyzer.Requests.Select(request => request.SegmentText)));
        Assert.Equal(string.Concat(previousLines), analyzer.Requests[0].SegmentText);
        Assert.Equal("かくて、森の校舎は旧校舎として忘れ去られる事になり、三咲高校は再び学舎として開かれた。",
            analyzer.Requests[1].SegmentText);
    }

    [Fact]
    public async Task Completed_long_block_is_reused_when_ruby_ocr_artifacts_change_inside_it()
    {
        const string firstSentence = "編寮にするほど広くはないけれど、家にするには広すぎる。";
        const string previousBlock = "普通の住宅が三つほど入りそうな本館と、ぐるりと囲む庭こ「庭の四方には鉄柵が高くそびえ、ご丁寧に茨めいた植物の蔓まで絡み付いている。";
        const string newSentence = "「おまけに本館から離れた高台には別館まで完備している念の入れよう。";
        var analyzer = new RecordingAnalysisAnalyzer();
        var orchestrator = Create(analyzer);

        await orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line(firstSentence), Line(previousBlock, 30)]);
        OcrLine[] currentLines = [
            Line(firstSentence),
            Line("普通の住宅が三つほど入りそうな本館と、ぐるりと囲む庭と", 30),
            LineWithCharacterHeight("れいばら", 20, 8),
            Line("口庭の四方には鉄柵が高くそびえ、ご丁寧にめいた植物の蔓まで絡み付いている。", 30),
            Line("「おまけに本館から離れた高台には別館まで完備している念", 60),
            Line("の入れよう。", 90),
        ];
        await orchestrator.AnalyzeAsync(Guid.NewGuid(), currentLines);

        Assert.Equal([firstSentence, previousBlock, newSentence], analyzer.Requests.Select(request => request.SegmentText));
    }

    [Theory]
    [InlineData("はい。")]
    [InlineData("も。")]
    public async Task New_short_sentence_before_a_cached_block_is_still_analyzed(string newSentence)
    {
        var analyzer = new RecordingAnalysisAnalyzer();
        var orchestrator = Create(analyzer);
        const string oldSentence = "「遠い、坂道がきつい、それ以前に通学路が獣道と化している理由で二十年前まで閉校していた三咲高校だったが、三咲市の支援で新校舎を設立。」";
        await orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line(oldSentence)]);

        await orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line(newSentence), Line(oldSentence, 30)]);

        Assert.Equal([oldSentence, newSentence], analyzer.Requests.Select(request => request.SegmentText));
    }

    [Fact]
    public async Task Changed_final_question_mark_on_a_long_sentence_reuses_analysis()
    {
        var analyzer = new RecordingAnalysisAnalyzer();
        var orchestrator = Create(analyzer);
        const string sentence = "遠い坂道がきつい、それ以前に通学路が獣道と化している理由で二十年前まで閉校していた三咲高校だったが、三咲市の支援で新校舎を設立";
        await orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line(sentence + "。")]);

        await orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line(sentence + "？")]);

        Assert.Equal([sentence + "。"], analyzer.Requests.Select(request => request.SegmentText));
    }

    [Fact]
    public async Task Completed_unquoted_sentence_is_reused_when_the_next_line_starts_with_a_leading_comma()
    {
        var analyzer = new RecordingAnalysisAnalyzer();
        var orchestrator = Create(analyzer);
        const string oldSentence = "今日は晴れ。";
        await orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line(oldSentence)]);

        await orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line(oldSentence), Line("、次の文。", 30)]);

        Assert.Equal([oldSentence, "次の文。"], analyzer.Requests.Select(request => request.SegmentText));
    }

    [Fact]
    public async Task A_plan_prepared_before_cache_reset_does_not_repopulate_the_cache()
    {
        var analyzer = new PendingAnalyzer();
        analyzer.Release.SetResult(new PhraseAnalysisResult(PhraseAnalysisOutcome.Success, []));
        var orchestrator = Create(analyzer);
        var plan = orchestrator.PrepareAnalysis(Guid.NewGuid(), [Line("旧句。")]);
        orchestrator.ClearCache();

        await orchestrator.AnalyzeAsync(plan);

        Assert.Empty(analyzer.Requests);
        Assert.Empty(orchestrator.GetCachedAnalysis(Guid.NewGuid(), [Line("旧句。")]).SuccessfulSegmentIds);
    }

    [Fact]
    public async Task Groups_covering_boundary_quotes_keep_only_current_content_references_after_rebinding()
    {
        var analyzer = new ContentAnalyzer(includeQuotes: true);
        var orchestrator = Create(analyzer);
        var previous = await orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line("「同じ。」")]);
        var current = await orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line("同じ。")]);

        Assert.Equal(1, analyzer.CallCount);
        var group = Assert.Single(current.Groups);
        Assert.Equal(Assert.Single(previous.Groups).SessionGroupId, group.SessionGroupId);
        Assert.Equal("同じ。", Assert.Single(group.Parts).Surface);
        Assert.Equal(new ScreenRect(0, 0, 30, 20), Assert.Single(Assert.Single(group.Parts).Rects));
        Assert.Null(current.Warning);
    }

    [Fact]
    public async Task An_invalid_group_cannot_become_valid_by_removing_repeated_boundary_quote_references()
    {
        var analyzer = new ContentAnalyzer(includeQuotes: true, repeatFirstToken: true);
        var orchestrator = Create(analyzer);
        var previous = await orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line("「同じ。」")]);
        Assert.Empty(previous.Groups);

        var current = await orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line("同じ。")]);

        Assert.Equal(1, analyzer.CallCount);
        Assert.Empty(current.Groups);
    }

    [Theory]
    [InlineData("同じ。", "「同じ。", 10)]
    [InlineData("「同じ。", "同じ。", 0)]
    [InlineData("『同じ。』", "同じ。", 0)]
    [InlineData("同じ」", "同じ」、", 0)]
    [InlineData("同じ」、", "同じ」", 0)]
    [InlineData("「同じ。」", "同じ。」。", 0)]
    public async Task Boundary_quote_OCR_changes_reuse_analysis_and_rebind_current_token_offsets(string firstText, string nextText, int x)
    {
        var analyzer = new ContentAnalyzer();
        var orchestrator = Create(analyzer);
        var first = await orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line(firstText)]);
        var preview = orchestrator.GetCachedAnalysis(Guid.NewGuid(), [Line(nextText)]);

        Assert.Contains("s0-0", preview.SuccessfulSegmentIds);
        var next = await orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line(nextText)]);

        Assert.Equal(1, analyzer.CallCount);
        var group = Assert.Single(next.Groups);
        Assert.Equal(Assert.Single(first.Groups).SessionGroupId, group.SessionGroupId);
        var part = Assert.Single(group.Parts);
        Assert.Equal("同じ", part.Surface);
        Assert.Equal(new ScreenRect(x, 0, 20, 20), Assert.Single(part.Rects));
        Assert.Equal(nextText, Assert.Single(next.Sentences).SourceText);
        Assert.Null(next.Warning);
    }

    [Theory]
    [InlineData("来る。", "来ない。")]
    [InlineData("彼は「行く」と言う。", "彼は行くと言う。")]
    [InlineData("「同じ、」", "「同じ。」")]
    [InlineData("「うちもあんがい、時代錯誤な家だった。", "いうちもあんがい、時代錯誤な町だった」")]
    [InlineData("犬。", "猫。")]
    [InlineData("句50。", "句0。")]
    public async Task Changed_words_internal_quotes_and_sentence_punctuation_still_require_new_analysis(string first, string next)
    {
        var analyzer = new ContentAnalyzer();
        var orchestrator = Create(analyzer);
        await orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line(first)]);
        await orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line(next)]);
        Assert.Equal(2, analyzer.CallCount);
    }

    [Fact]
    public async Task An_in_flight_sentence_is_shared_when_only_its_boundary_quote_is_added()
    {
        var analyzer = new PendingAnalyzer();
        var orchestrator = Create(analyzer);
        var first = orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line("同じ。")]);
        var next = orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line("「同じ。")]);
        try { Assert.Single(analyzer.Requests); }
        finally
        {
            analyzer.Release.TrySetResult(new PhraseAnalysisResult(PhraseAnalysisOutcome.Success,
                [new ParsedPhraseGroup("first", "grammar", [[analyzer.Requests[0].Tokens[0].Id]], "label", "meaning", "grammar")]));
        }
        var runs = await Task.WhenAll(first, next);
        Assert.Equal(Assert.Single(runs[0].Groups).SessionGroupId, Assert.Single(runs[1].Groups).SessionGroupId);
        Assert.Equal(10, Assert.Single(Assert.Single(Assert.Single(runs[1].Groups).Parts).Rects).X);
    }

    private sealed class ContentAnalyzer(bool includeQuotes = false, bool repeatFirstToken = false) : ILlmPhraseAnalyzer
    {
        public int CallCount { get; private set; }
        public Task<PhraseAnalysisResult> AnalyzeAsync(PhraseAnalysisRequest request, CancellationToken cancellationToken = default)
        {
            CallCount++;
            var ids = includeQuotes ? request.Tokens.Select(token => token.Id).ToArray()
                : request.Tokens.Where(token => !token.Token.Surface.All(c => "「」『』".Contains(c)))
                    .Take(2).Select(token => token.Id).ToArray();
            if (repeatFirstToken) ids = [ids[0], .. ids];
            return Task.FromResult(new PhraseAnalysisResult(PhraseAnalysisOutcome.Success,
                [new ParsedPhraseGroup("content", "grammar", [ids], "label", "meaning", "grammar")]));
        }
    }

    [Fact]
    public async Task A_cancelled_request_is_not_shared_when_reading_resumes_before_its_transport_finishes()
    {
        var analyzer = new PendingAnalyzer();
        var orchestrator = Create(analyzer);
        using var cancellation = new CancellationTokenSource();
        var first = orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line("同じ。")], cancellation.Token);
        cancellation.Cancel();
        var resumed = orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line("同じ。")]);
        try { Assert.Equal(2, analyzer.Requests.Count); }
        finally { analyzer.Release.TrySetResult(new PhraseAnalysisResult(PhraseAnalysisOutcome.Success, [])); }

        Assert.Equal(PhraseAnalysisOutcome.Cancelled, (await first).Outcome);
        Assert.Equal(PhraseAnalysisOutcome.Success, (await resumed).Outcome);
    }

    [Fact]
    public async Task Concurrent_analyses_share_a_matching_request_and_rebind_its_current_line_ids()
    {
        var analyzer = new PendingAnalyzer();
        var orchestrator = Create(analyzer);
        var first = orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line("同じ句。")]);
        var second = orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line("同じ"), Line("句。", 30)]);
        try { Assert.Single(analyzer.Requests); }
        finally
        {
            analyzer.Release.TrySetResult(new PhraseAnalysisResult(PhraseAnalysisOutcome.Success,
                [new ParsedPhraseGroup("last", "grammar", [[analyzer.Requests[0].Tokens[^1].Id]], "label", "meaning", "grammar")]));
        }
        await first;
        var run = await second;
        Assert.Equal(new ScreenRect(10, 30, 10, 20), Assert.Single(Assert.Single(Assert.Single(run.Groups).Parts).Rects));
    }

    [Fact]
    public async Task Provider_concurrency_is_bounded_across_overlapping_batches()
    {
        var analyzer = new PendingAnalyzer();
        var orchestrator = Create(analyzer);
        var first = orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line("一。"), Line("二。"), Line("三。")]);
        var second = orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line("四。"), Line("五。"), Line("六。")]);
        try { Assert.Equal(4, analyzer.Requests.Count); }
        finally { analyzer.Release.TrySetResult(new PhraseAnalysisResult(PhraseAnalysisOutcome.Success, [])); }
        await Task.WhenAll(first, second);
        Assert.Equal(6, analyzer.Requests.Count);
    }

    [Fact]
    public async Task Dispose_cancels_queued_and_in_flight_requests_without_hanging()
    {
        var analyzer = new PendingAnalyzer();
        using var orchestrator = Create(analyzer);
        var analyzeTask = orchestrator.AnalyzeAsync(Guid.NewGuid(),
            [Line("一。"), Line("二。"), Line("三。"), Line("四。"), Line("五。")]);

        Assert.Equal(4, analyzer.Requests.Count);
        orchestrator.Dispose();
        orchestrator.Dispose();

        var run = await analyzeTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(PhraseAnalysisOutcome.Cancelled, run.Outcome);
        analyzer.Release.TrySetResult(new PhraseAnalysisResult(PhraseAnalysisOutcome.Success, []));
    }

    [Fact]
    public async Task Cancelling_a_shared_waiter_does_not_cancel_the_provider_owner()
    {
        var analyzer = new PendingAnalyzer();
        var orchestrator = Create(analyzer);
        var owner = orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line("同じ句。")]);
        using var cancellation = new CancellationTokenSource();
        var waiter = orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line("同じ句。")], cancellation.Token);
        cancellation.Cancel();
        try
        {
            Assert.Equal(PhraseAnalysisOutcome.Cancelled, (await waiter).Outcome);
            Assert.False(owner.IsCompleted);
            Assert.Single(analyzer.Requests);
        }
        finally
        {
            analyzer.Release.TrySetResult(new PhraseAnalysisResult(PhraseAnalysisOutcome.Success, []));
            await owner;
        }

        Assert.Equal(PhraseAnalysisOutcome.Success, (await owner).Outcome);
        await orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line("同じ句。")]);
        Assert.Single(analyzer.Requests);
    }

    [Fact]
    public async Task Clearing_the_cache_prevents_a_late_request_from_repopulating_it()
    {
        var analyzer = new PendingAnalyzer();
        var orchestrator = Create(analyzer);
        var first = orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line("旧句。")]);
        orchestrator.ClearCache();
        analyzer.Release.SetResult(new PhraseAnalysisResult(PhraseAnalysisOutcome.Success, []));
        await first;

        Assert.Empty(orchestrator.GetCachedAnalysis(Guid.NewGuid(), [Line("旧句。")]).SuccessfulSegmentIds);
        await orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line("旧句。")]);
        Assert.Equal(2, analyzer.Requests.Count);
    }

    [Fact]
    public async Task A_late_result_from_a_cleared_generation_cannot_seed_current_group_identities()
    {
        var analyzer = new PendingAnalyzer();
        var orchestrator = Create(analyzer);
        var pending = orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line("旧句。")]);
        orchestrator.ClearCache();
        analyzer.Release.SetResult(new PhraseAnalysisResult(PhraseAnalysisOutcome.Success,
            [new ParsedPhraseGroup("group", "grammar", [[analyzer.Requests[0].Tokens[0].Id]], "label", "meaning", "grammar")]));
        var late = await pending;

        var current = await orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line("旧句。")]);
        var reused = await orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line("旧句。")]);

        Assert.NotEqual(Assert.Single(late.Groups).SessionGroupId, Assert.Single(current.Groups).SessionGroupId);
        Assert.Equal(Assert.Single(current.Groups).SessionGroupId, Assert.Single(reused.Groups).SessionGroupId);
        Assert.Equal(2, analyzer.Requests.Count);
    }

    private sealed class PendingAnalyzer : ILlmPhraseAnalyzer
    {
        public List<PhraseAnalysisRequest> Requests { get; } = [];
        public TaskCompletionSource<PhraseAnalysisResult> Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<PhraseAnalysisResult> AnalyzeAsync(PhraseAnalysisRequest request, CancellationToken cancellationToken = default)
        {
            lock (Requests) Requests.Add(request);
            return Release.Task;
        }
    }

    [Fact]
    public async Task An_in_flight_result_is_cached_under_its_request_mode_after_the_setting_changes()
    {
        var preferences = new SentenceTranslationPreferences(new TranslationSettings());
        var analyzer = new PendingTranslationAnalyzer();
        var orchestrator = new PhraseAnalysisOrchestrator(analyzer, tokenBuilder: new SentenceTokenBuilder(new CharTokenizer()),
            sentenceTranslation: preferences);
        var pending = orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line("同じ。")]);
        preferences.Enabled = false;
        analyzer.Release.SetResult(new PhraseAnalysisResult(PhraseAnalysisOutcome.Success, []) { Translation = "Translation" });
        Assert.True(Assert.Single((await pending).Sentences).Requested);
        var disabled = await orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line("同じ。")]);
        Assert.Null(Assert.Single(disabled.Sentences).Translation);
        preferences.Enabled = true;
        var enabled = await orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line("同じ。")]);
        Assert.Equal("Translation", Assert.Single(enabled.Sentences).Translation);
        Assert.Equal(2, analyzer.Calls);
    }

    private sealed class PendingTranslationAnalyzer : ILlmPhraseAnalyzer
    {
        public TaskCompletionSource<PhraseAnalysisResult> Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Calls { get; private set; }
        public Task<PhraseAnalysisResult> AnalyzeAsync(PhraseAnalysisRequest request, CancellationToken cancellationToken = default)
        {
            Calls++;
            return Release.Task;
        }
    }

    [Fact]
    public void Repeated_words_use_their_own_sentences_and_reprojection_preserves_translation()
    {
        var token = new Token("彼", "彼", "彼", "かれ", "かれ", "かれ", new PartsOfSpeech("pronoun", "", "", ""), "", "", "", 0);
        var first = new GroupedWord(token, new ScreenRect(10, 10, 20, 20)).WithSegmentId("first");
        var second = new GroupedWord(token, new ScreenRect(10, 60, 20, 20)).WithSegmentId("second");
        var sentences = new[] {
            new SentenceTranslation("first", "彼は来ない。", "English", true, "He will not come."),
            new SentenceTranslation("second", "彼は来た。", "English", true, "He came.")
        };
        var target = new WindowTarget(new WindowHandle((nint)42), "Target", new ScreenRect(0, 0, 500, 300));
        var session = WordOverlaySession.Start(target, [first, second], sentences: sentences);
        Assert.Equal("He will not come.", session.GetSentenceTranslation(first.SegmentId)?.Translation);
        Assert.Equal("He came.", session.GetSentenceTranslation(second.SegmentId)?.Translation);
        Assert.Null(session.GetSentenceTranslation(null));
        Assert.Null(session.GetSentenceTranslation("unknown"));
        var moved = session.Reproject(new WindowTarget(new WindowHandle((nint)42), "Target", new ScreenRect(100, 100, 1000, 600)));
        Assert.Same(sentences[1], moved.GetSentenceTranslation(second.SegmentId));
    }

    [Fact]
    public async Task Translation_mode_has_separate_cached_results_and_never_leaks_disabled_output()
    {
        var preferences = new SentenceTranslationPreferences(new TranslationSettings());
        var analyzer = new TranslationAnalyzer();
        var orchestrator = new PhraseAnalysisOrchestrator(analyzer, tokenBuilder: new SentenceTokenBuilder(new CharTokenizer()),
            sentenceTranslation: preferences);
        preferences.Enabled = false;
        var disabled = await orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line("同じ。")]);
        Assert.False(Assert.Single(disabled.Sentences).Requested);
        Assert.Null(Assert.Single(disabled.Sentences).Translation);
        preferences.Enabled = true;
        var enabled = await orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line("同じ。")]);
        Assert.Equal("Translation", Assert.Single(enabled.Sentences).Translation);
        preferences.Enabled = false;
        await orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line("同じ。")]);
        Assert.Equal(2, analyzer.CallCount);
    }

    [Fact]
    public async Task Rewrapped_sentence_rebinds_translation_and_group_to_the_current_segment()
    {
        var analyzer = new TranslationAnalyzer();
        var orchestrator = Create(analyzer);
        await orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line("同じ句。")]);
        var second = await orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line("同じ"), Line("句。", 30)]);
        var sentence = Assert.Single(second.Sentences);
        Assert.Equal("s0-1", sentence.SegmentId);
        Assert.Equal("同じ句。", sentence.SourceText);
        Assert.Equal("Translation", sentence.Translation);
        Assert.Equal(sentence.SegmentId, Assert.Single(second.Groups).SegmentId);
        Assert.Equal(1, analyzer.CallCount);
    }

    [Fact]
    public async Task Missing_translation_does_not_repeat_a_successful_request()
    {
        var analyzer = new CountingAnalyzer();
        var orchestrator = Create(analyzer);
        await orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line("同じ。")]);
        var cached = await orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line("同じ。")]);
        Assert.True(cached.Succeeded);
        Assert.Null(Assert.Single(cached.Sentences).Translation);
        Assert.Equal(1, analyzer.CallCount);
    }

    private sealed class TranslationSettings : KotobaSenpai.TestSupport.SettingsStub
    {
        private readonly Dictionary<string, string?> _values = [];
        public override string? GetValue(string key) => _values.GetValueOrDefault(key);
        public override void SetValue(string key, string? value) => _values[key] = value;
    }

    private sealed class TranslationAnalyzer : ILlmPhraseAnalyzer
    {
        public int CallCount { get; private set; }
        public Task<PhraseAnalysisResult> AnalyzeAsync(PhraseAnalysisRequest request, CancellationToken cancellationToken = default)
        {
            CallCount++;
            return Task.FromResult(new PhraseAnalysisResult(PhraseAnalysisOutcome.Success,
                [new ParsedPhraseGroup("group", "grammar", [[request.Tokens[0].Id]], "label", "meaning", "grammar")])
                { Translation = "Translation" });
        }
    }

    [Fact]
    public async Task Logs_cache_hits_and_new_provider_requests_with_the_recognition_id()
    {
        var logger = new RecordingLogger();
        var orchestrator = new PhraseAnalysisOrchestrator(new CountingAnalyzer(), new SentenceSegmenter(),
            new SentenceTokenBuilder(new CharTokenizer()), logger: logger);
        await orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line("旧句。")]);
        var recognitionId = Guid.NewGuid();

        await orchestrator.AnalyzeAsync(recognitionId, [Line("旧句。"), Line("新句。", 60)]);

        Assert.Contains($"[PHRASE] Recognition {recognitionId:N}: segments=2, cacheHits=1, providerRequests=1.", logger.Messages);
    }

    [Fact]
    public async Task Same_text_uses_separate_results_for_each_language()
    {
        var analyzer = new CountingAnalyzer();
        var language = new LanguagePreferences();
        var orchestrator = new PhraseAnalysisOrchestrator(analyzer, new SentenceSegmenter(),
            new SentenceTokenBuilder(new CharTokenizer()), language);

        await orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line("同じ。")]);
        language.TrySave("French");
        await orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line("同じ。")]);
        await orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line("同じ。")]);

        Assert.Equal(2, analyzer.CallCount);
        Assert.Equal("French", analyzer.LastLanguage);
    }

    [Fact]
    public async Task Reuses_a_successful_result_for_the_same_segment_text()
    {
        var analyzer = new CountingAnalyzer();
        var orchestrator = Create(analyzer);

        await orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line("同じ。")]);
        await orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line("同じ。")]);

        Assert.Equal(1, analyzer.CallCount);
    }

    [Fact]
    public async Task Does_not_cache_failed_results()
    {
        var analyzer = new SequencedAnalyzer(
            new PhraseAnalysisResult(PhraseAnalysisOutcome.NoKey, []),
            new PhraseAnalysisResult(PhraseAnalysisOutcome.Success, []));
        var orchestrator = Create(analyzer);

        await orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line("失敗。")]);
        await orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line("失敗。")]);

        Assert.Equal(2, analyzer.CallCount);
    }

    [Fact]
    public async Task Evicts_the_oldest_result_when_the_cache_is_full()
    {
        var analyzer = new CountingAnalyzer();
        var orchestrator = Create(analyzer);

        for (var i = 0; i < 51; i++)
            await orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line($"句{i}。")] );
        await orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line("句0。")] );

        Assert.Equal(52, analyzer.CallCount);
    }

    [Fact]
    public async Task Keeps_cached_results_when_a_fresh_result_evicts_one_during_merge()
    {
        var analyzer = new CountingAnalyzer();
        var orchestrator = Create(analyzer);

        for (var i = 0; i < 50; i++)
            await orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line($"句{i}。")]);

        var run = await orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line("句0。"), Line("新句。")] );

        Assert.Equal(PhraseAnalysisOutcome.Success, run.Outcome);
        Assert.Equal(51, analyzer.CallCount);
    }

    [Fact]
    public async Task ClearCache_forces_the_next_analysis_to_call_the_provider()
    {
        var analyzer = new CountingAnalyzer();
        var orchestrator = Create(analyzer);

        await orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line("消去。")]);
        orchestrator.ClearCache();
        await orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line("消去。")]);

        Assert.Equal(2, analyzer.CallCount);
    }

    [Fact]
    public async Task Cache_evicts_least_recently_used_entry_after_hit_promotes_oldest_entry()
    {
        var analyzer = new CountingAnalyzer();
        var orchestrator = Create(analyzer);

        for (var i = 0; i < 50; i++)
            await orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line($"句{i}。")]);
        Assert.Equal(50, analyzer.CallCount);

        // Promote entry 0 to most-recently-used so entry 1 becomes the eviction victim.
        await orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line("句0。")]);
        Assert.Equal(50, analyzer.CallCount);

        // Insert entry 50 (evicts entry 1).
        await orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line("句50。")]);
        Assert.Equal(51, analyzer.CallCount);

        // Entry 0 must still be cached.
        await orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line("句0。")]);
        Assert.Equal(51, analyzer.CallCount);

        // Entry 1 was evicted and must re-query the provider.
        await orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line("句1。")]);
        Assert.Equal(52, analyzer.CallCount);
    }

    [Theory]
    [InlineData(KotobaSenpai.Core.Llm.LlmSettingsKeys.Model, "model-b")]
    [InlineData(KotobaSenpai.Core.Llm.LlmSettingsKeys.Endpoint, "https://other.example/v1/responses")]
    [InlineData(KotobaSenpai.Core.Llm.LlmSettingsKeys.Protocol, KotobaSenpai.Core.Llm.LlmProtocolIds.Anthropic)]
    public async Task Changing_provider_configuration_invalidates_cached_results(string key, string updatedValue)
    {
        var settings = new TranslationSettings();
        settings.SetValue(KotobaSenpai.Core.Llm.LlmSettingsKeys.Protocol, KotobaSenpai.Core.Llm.LlmProtocolIds.OpenAiResponses);
        settings.SetValue(KotobaSenpai.Core.Llm.LlmSettingsKeys.Endpoint, "https://provider.example/v1/responses");
        settings.SetValue(KotobaSenpai.Core.Llm.LlmSettingsKeys.Model, "model-a");

        var analyzer = new CountingAnalyzer();
        var orchestrator = new PhraseAnalysisOrchestrator(
            analyzer,
            tokenBuilder: new SentenceTokenBuilder(new CharTokenizer()),
            settings: settings);

        await orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line("設定変更。")]);
        Assert.Equal(1, analyzer.CallCount);

        await orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line("設定変更。")]);
        Assert.Equal(1, analyzer.CallCount);

        settings.SetValue(key, updatedValue);
        await orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line("設定変更。")]);
        Assert.Equal(2, analyzer.CallCount);
    }

    [Fact]
    public async Task Reused_groups_keep_their_session_identity()
    {
        var analyzer = new GroupAnalyzer();
        var orchestrator = Create(analyzer);

        var first = await orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line("安定。")]);
        var second = await orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line("安定。")]);

        Assert.Equal(Assert.Single(first.Groups).SessionGroupId, Assert.Single(second.Groups).SessionGroupId);
    }

    [Fact]
    public async Task Clearing_the_cache_also_resets_materialized_group_identity()
    {
        var orchestrator = Create(new GroupAnalyzer());
        var first = await orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line("安定。")]);

        orchestrator.ClearCache();
        var next = await orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line("安定。")]);

        Assert.NotEqual(Assert.Single(first.Groups).SessionGroupId, Assert.Single(next.Groups).SessionGroupId);
    }

    [Fact]
    public async Task Evicting_a_sentence_also_forgets_its_materialized_group_identity()
    {
        var orchestrator = Create(new GroupAnalyzer());
        var first = await orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line("句0。")]);
        for (var index = 1; index <= 50; index++)
            await orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line($"句{index}。")]);

        var next = await orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line("句0。")]);

        Assert.NotEqual(Assert.Single(first.Groups).SessionGroupId, Assert.Single(next.Groups).SessionGroupId);
    }

    [Fact]
    public async Task Rewrapped_text_reuses_analysis_and_maps_cached_group_ids_to_current_tokens()
    {
        var analyzer = new LastTokenAnalyzer();
        var orchestrator = Create(analyzer);
        var first = await orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line("同じ句。")]);

        var second = await orchestrator.AnalyzeAsync(Guid.NewGuid(), [Line("同じ"), Line("句。", 30)]);

        Assert.Equal(1, analyzer.CallCount);
        var firstGroup = Assert.Single(first.Groups);
        var secondGroup = Assert.Single(second.Groups);
        Assert.Equal(firstGroup.SessionGroupId, secondGroup.SessionGroupId);
        var part = Assert.Single(secondGroup.Parts);
        Assert.Equal("。", part.Surface);
        Assert.Equal(new ScreenRect(10, 30, 10, 20), Assert.Single(part.Rects));
        Assert.Null(second.Warning);
    }

    private static PhraseAnalysisOrchestrator Create(ILlmPhraseAnalyzer analyzer)
        => new(analyzer, new SentenceSegmenter(), new SentenceTokenBuilder(new CharTokenizer()));

    private static OcrLine Line(string text, int y = 0)
        => new(text.Select((character, index) => new OcrWord(character.ToString(), new ScreenRect(index * 10, y, 10, 20))).ToArray());

    private static OcrLine LineWithCharacterHeight(string text, int y, int height)
        => new(text.Select((character, index) => new OcrWord(character.ToString(), new ScreenRect(index * 10, y, 10, height))).ToArray());

    private sealed class RecordingAnalysisAnalyzer : ILlmPhraseAnalyzer
    {
        public List<PhraseAnalysisRequest> Requests { get; } = [];

        public Task<PhraseAnalysisResult> AnalyzeAsync(PhraseAnalysisRequest request, CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            return Task.FromResult(new PhraseAnalysisResult(PhraseAnalysisOutcome.Success, []));
        }
    }

    private sealed class LastTokenAnalyzer : ILlmPhraseAnalyzer
    {
        public int CallCount { get; private set; }

        public Task<PhraseAnalysisResult> AnalyzeAsync(PhraseAnalysisRequest request, CancellationToken cancellationToken = default)
        {
            CallCount++;
            return Task.FromResult(new PhraseAnalysisResult(PhraseAnalysisOutcome.Success,
                [new ParsedPhraseGroup("last", "grammar", [[request.Tokens[^1].Id]], "label", "meaning", "grammar")]));
        }
    }

    private sealed class RecordingLogger : ILogger
    {
        public List<string> Messages { get; } = [];

        public void Log(LogLevel level, Exception? exception, string message, params object[] args)
            => Messages.Add(string.Format(CultureInfo.InvariantCulture, message, args));
    }

    private sealed class CountingAnalyzer : ILlmPhraseAnalyzer
    {
        public int CallCount { get; private set; }
        public string? LastLanguage { get; private set; }

        public Task<PhraseAnalysisResult> AnalyzeAsync(PhraseAnalysisRequest request, CancellationToken cancellationToken = default)
        {
            CallCount++;
            LastLanguage = request.ExplanationLanguage;
            return Task.FromResult(new PhraseAnalysisResult(PhraseAnalysisOutcome.Success, []));
        }
    }

    private sealed class LanguagePreferences : IExplanationLanguagePreferences
    {
        public string? CustomLanguage { get; private set; }
        public string EffectiveLanguage => CustomLanguage ?? "English";
        public event EventHandler? EffectiveLanguageChanged;
        public bool TrySave(string? language)
        {
            CustomLanguage = language;
            EffectiveLanguageChanged?.Invoke(this, EventArgs.Empty);
            return true;
        }
    }

    private sealed class SequencedAnalyzer(params PhraseAnalysisResult[] results) : ILlmPhraseAnalyzer
    {
        private int _index;

        public int CallCount => _index;

        public Task<PhraseAnalysisResult> AnalyzeAsync(PhraseAnalysisRequest request, CancellationToken cancellationToken = default)
            => Task.FromResult(results[Math.Min(_index++, results.Length - 1)]);
    }

    private sealed class GroupAnalyzer : ILlmPhraseAnalyzer
    {
        public Task<PhraseAnalysisResult> AnalyzeAsync(PhraseAnalysisRequest request, CancellationToken cancellationToken = default)
            => Task.FromResult(new PhraseAnalysisResult(
                PhraseAnalysisOutcome.Success,
                [new ParsedPhraseGroup("same", "grammar", [[request.Tokens[0].Id]], "label", "meaning", "grammar")]));
    }

    private sealed class CharTokenizer : ITokenizer
    {
        public IReadOnlyList<Token> Tokenize(string? text)
            => (text ?? string.Empty)
                .Select((character, index) => new Token(
                    character.ToString(), character.ToString(), character.ToString(), character.ToString(), character.ToString(), character.ToString(),
                    new PartsOfSpeech("", "", "", ""), "", "", "", index))
                .ToArray();
    }
}
