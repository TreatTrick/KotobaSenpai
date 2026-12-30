using System.IO;
using KotobaSenpai.Core.Dictionary;
using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.Japanese;
using KotobaSenpai.Core.Logging;
using KotobaSenpai.Core.Ocr;
using KotobaSenpai.Core.PhraseAnalysis;
using KotobaSenpai.Core.Tokenization;
using KotobaSenpai.Core.WordGrouping;
using KotobaSenpai.Platform.Windows.Dictionary;
using KotobaSenpai.Platform.Windows.Japanese;

namespace KotobaSenpai.Platform.Windows.Tests;

/// <summary>
/// Full local end-to-end pitch-accent integration tests using the real bundled UniDic 3.1.0, JMdict SQLite index,
/// and Kanjium pitch-accent SQLite index. Explicitly skipped with <c>Category=RequiresAssets</c> when any required
/// offline asset is unavailable.
/// </summary>
public sealed class PitchAccentEndToEndIntegrationTests
{
    [RequiresAssetsTheory(TestAssetRequirement.DictionaryPipeline)]
    [Trait("Category", "RequiresAssets")]
    [InlineData("一週間ほど待った。", "一週間", "いっしゅうかん", 3, SpanPitchSource.Dictionary)]
    [InlineData("1週間ほど待った。", "1週間", "いっしゅうかん", 3, SpanPitchSource.Dictionary)]
    [InlineData("１週間ほど待った。", "１週間", "いっしゅうかん", 3, SpanPitchSource.Dictionary)]
    [InlineData("一時間だけ話そう。", "一時間", "いちじかん", 3, SpanPitchSource.Dictionary)]
    [InlineData("21週間も続いた。", "21週間", "にじゅういっしゅうかん", 6, SpanPitchSource.CounterRule)]
    public void Dictionary_whole_words_and_numeral_normalization_resolve_end_to_end(
        string sentence, string targetSurface, string expectedReading, int expectedPrimary, SpanPitchSource expectedSource)
    {
        using var pipeline = CreatePipeline();

        var word = FindWord(pipeline.Analyze(sentence), targetSurface);
        Assert.Equal(expectedReading, Kana.ToHiragana(word.Reading));
        Assert.NotNull(word.SpanPitch);
        Assert.Equal(expectedSource, word.SpanPitch.Source);
        Assert.Equal(expectedPrimary, word.SpanPitch.Positions[0]);
    }

    [RequiresAssetsTheory(TestAssetRequirement.DictionaryPipeline)]
    [Trait("Category", "RequiresAssets")]
    [InlineData("二週間と三週間。", "二週間", "にしゅうかん", 2)]
    [InlineData("二週間と三週間。", "三週間", "さんしゅうかん", 3)]
    [InlineData("四時間と九時間。", "四時間", "よじかん", 2)]
    [InlineData("四時間と九時間。", "九時間", "くじかん", 2)]
    [InlineData("三年生と四年生。", "三年生", "さんねんせい", 3)]
    [InlineData("三年生と四年生。", "四年生", "よねんせい", 2)]
    [InlineData("一ヶ月、三ヶ月、六ヶ月。", "一ヶ月", "いっかげつ", 3)]
    [InlineData("一ヶ月、三ヶ月、六ヶ月。", "三ヶ月", "さんかげつ", 3)]
    [InlineData("一ヶ月、三ヶ月、六ヶ月。", "六ヶ月", "ろっかげつ", 3)]
    [InlineData("3か月、1か月、3カ月。", "3か月", "さんかげつ", 3)]
    [InlineData("3か月、1か月、3カ月。", "1か月", "いっかげつ", 3)]
    [InlineData("3か月、1か月、3カ月。", "3カ月", "さんかげつ", 3)]
    [InlineData("火曜日と日曜日と何曜日。", "火曜日", "かようび", 2)]
    [InlineData("火曜日と日曜日と何曜日。", "日曜日", "にちようび", 3)]
    [InlineData("火曜日と日曜日と何曜日。", "何曜日", "なんようび", 3)]
    public void Whitelisted_counters_resolve_reading_and_pitch_end_to_end(
        string sentence, string targetSurface, string expectedReading, int expectedPrimary)
    {
        using var pipeline = CreatePipeline();

        var word = FindWord(pipeline.Analyze(sentence), targetSurface);
        Assert.Equal(expectedReading, Kana.ToHiragana(word.Reading));
        Assert.NotNull(word.SpanPitch);
        Assert.Equal(expectedPrimary, word.SpanPitch.Positions[0]);
    }

    [RequiresAssetsFact(TestAssetRequirement.DictionaryPipeline)]
    [Trait("Category", "RequiresAssets")]
    public void Numeric_boundaries_prevent_false_merges_while_preserving_exact_compounds()
    {
        using var pipeline = CreatePipeline();

        Assert.DoesNotContain(pipeline.Analyze("家を三軒見た。"), word => word.Surface == "三軒");
        Assert.DoesNotContain(pipeline.Analyze("10000週間も待てない。"), word => word.Surface == "10000週間");
        Assert.DoesNotContain(pipeline.Analyze("0週間は存在しない。"), word => word.Surface == "0週間");
        Assert.DoesNotContain(pipeline.Analyze("1.5週間ほど休む。"), word => word.Surface == "5週間");
        Assert.DoesNotContain(pipeline.Analyze("01週間は番号だ。"), word => word.Surface == "01週間");

        Assert.Contains(pipeline.Analyze("百一度やり直す。"), word => word.Surface == "一度");
        Assert.Contains(pipeline.Analyze("一十分で終わる。"), word => word.Surface == "十分");
    }

    [RequiresAssetsFact(TestAssetRequirement.DictionaryPipeline)]
    [Trait("Category", "RequiresAssets")]
    public void Homographs_context_override_and_single_token_word_pitch_boundaries_hold_end_to_end()
    {
        using var pipeline = CreatePipeline();

        // Simulated LLM contextual reading override for the first 額 -> ひたい while keeping the second 額 -> がく.
        var words = pipeline.Analyze("額に汗をかくが、支払う額は大きい。").ToArray();
        var hitaiIndex = Array.FindIndex(words, word => word.Surface == "額");
        var gakuIndex = Array.FindLastIndex(words, word => word.Surface == "額");
        Assert.True(hitaiIndex >= 0 && gakuIndex > hitaiIndex);

        var corrected = words[hitaiIndex].WithOverriddenReading("ひたい");
        pipeline.ResolvePitch(ref corrected);
        Assert.NotNull(corrected.SpanPitch);
        Assert.Equal(SpanPitchSource.Dictionary, corrected.SpanPitch.Source);
        Assert.Equal(0, corrected.SpanPitch.Positions[0]);
        Assert.Null(corrected.WordPitch);
        Assert.Equal("がく", Kana.ToHiragana(words[gakuIndex].Reading));

        // Idioms with JMdict reading override and no whole-phrase Kanjium entry keep WordPitch reference
        // and build per-clause CorrectedPitchAccents for accurate overlay coloring.
        var bow = FindWord(pipeline.Analyze("頭を垂れる。"), "頭を垂れる");
        Assert.Equal("こうべをたれる", Kana.ToHiragana(bow.Reading));
        Assert.True(bow.HasOverriddenReading);
        Assert.Null(bow.SpanPitch);
        Assert.NotNull(bow.WordPitch);
        Assert.Equal("頭", bow.WordPitch.Surface);
        Assert.Equal("こうべ", bow.WordPitch.Reading);
        Assert.Equal([0, 3], bow.WordPitch.Positions);
        Assert.Equal([("頭", (int?)0), ("を", null), ("垂れる", 2)],
            bow.CorrectedPitchAccents.Select(segment => (segment.Surface, segment.AccentPosition)));

        var bowed = FindWord(pipeline.Analyze("頭を垂れた。"), "頭を垂れた");
        Assert.Equal("こうべをたれた", Kana.ToHiragana(bowed.Reading));
        Assert.Null(bowed.SpanPitch);
        Assert.NotNull(bowed.WordPitch);
        Assert.Equal([("頭", (int?)0), ("を", null), ("垂れた", 1)],
            bowed.CorrectedPitchAccents.Select(segment => (segment.Surface, segment.AccentPosition)));

        var returnHeel = FindWord(pipeline.Analyze("踵を返す。"), "踵を返す");
        Assert.Equal("きびすをかえす", Kana.ToHiragana(returnHeel.Reading));
        Assert.Null(returnHeel.SpanPitch);
        Assert.NotNull(returnHeel.WordPitch);
        Assert.Equal([("踵", (int?)0), ("を", null), ("返す", 1)],
            returnHeel.CorrectedPitchAccents.Select(segment => (segment.Surface, segment.AccentPosition)));

        var heel = FindWord(pipeline.Analyze("踵を返して去った。"), "踵を返して");
        Assert.Equal("きびすをかえして", Kana.ToHiragana(heel.Reading));
        Assert.Null(heel.SpanPitch);
        Assert.NotNull(heel.WordPitch);
        Assert.Equal("踵", heel.WordPitch.Surface);
        Assert.Equal("きびす", heel.WordPitch.Reading);
        Assert.Equal([("踵", (int?)0), ("を", null), ("返して", 1)],
            heel.CorrectedPitchAccents.Select(segment => (segment.Surface, segment.AccentPosition)));

        var shakeHead = FindWord(pipeline.Analyze("彼は否定して頭を振る。"), "頭を振る");
        Assert.Equal("かぶりをふる", Kana.ToHiragana(shakeHead.Reading));
        Assert.True(shakeHead.HasOverriddenReading);
        Assert.Null(shakeHead.SpanPitch);
        Assert.NotNull(shakeHead.WordPitch);
        Assert.Equal("頭", shakeHead.WordPitch.Surface);
        Assert.Equal("かぶり", shakeHead.WordPitch.Reading);
        Assert.Equal([3, 1, 0], shakeHead.WordPitch.Positions);
        Assert.Equal([("頭", (int?)3), ("を", null), ("振る", 0)],
            shakeHead.CorrectedPitchAccents.Select(segment => (segment.Surface, segment.AccentPosition)));

        var shookHead = FindWord(pipeline.Analyze("頭を振った。"), "頭を振った");
        Assert.Equal("かぶりをふった", Kana.ToHiragana(shookHead.Reading));
        Assert.Null(shookHead.SpanPitch);
        Assert.NotNull(shookHead.WordPitch);
        Assert.Equal([("頭", (int?)3), ("を", null), ("振った", 0)],
            shookHead.CorrectedPitchAccents.Select(segment => (segment.Surface, segment.AccentPosition)));

        // Homophones with distinct kanji keep isolated dictionary pitch.
        var homophones = pipeline.Analyze("雨と飴、橋と箸と端。");
        Assert.Equal(1, FindWord(homophones, "雨").SpanPitch!.Positions[0]);
        Assert.Equal(0, FindWord(homophones, "飴").SpanPitch!.Positions[0]);
        Assert.Equal(2, FindWord(homophones, "橋").SpanPitch!.Positions[0]);
        Assert.Equal(1, FindWord(homophones, "箸").SpanPitch!.Positions[0]);
        Assert.Equal(0, FindWord(homophones, "端").SpanPitch!.Positions[0]);
    }

    [RequiresAssetsTheory(TestAssetRequirement.DictionaryPipeline)]
    [Trait("Category", "RequiresAssets")]
    [InlineData("時間が過ぎる。", "過ぎる", "すぎる", 2, SpanPitchSource.Dictionary, "[2] LH↓L")]
    [InlineData("過ぎて。", "過ぎて", "すぎて", 1, SpanPitchSource.MorphologicalRule, "[1] H↓LL")]
    [InlineData("時間が過ぎてしまった。", "過ぎて", "すぎて", 1, SpanPitchSource.MorphologicalRule, "[1] H↓LL")]
    [InlineData("多すぎる。", "多すぎる", "おおすぎる", 4, SpanPitchSource.MorphologicalRule, "[4] LHHH↓L")]
    [InlineData("多すぎて。", "多すぎて", "おおすぎて", 3, SpanPitchSource.MorphologicalRule, "[3] LHH↓LL")]
    [InlineData("宿題が多すぎて大変だ。", "多すぎて", "おおすぎて", 3, SpanPitchSource.MorphologicalRule, "[3] LHH↓LL")]
    [InlineData("なにが起きたの？", "なに", "なに", 1, SpanPitchSource.Dictionary, "[1] H↓L")]
    [InlineData("何が起きたの？", "何", "なん", 1, SpanPitchSource.Dictionary, "[1] H↓L")]
    [InlineData("かわいい。", "かわいい", "かわいい", 3, SpanPitchSource.Dictionary, "[3] LHH↓L")]
    [InlineData("きれいだ。", "きれい", "きれい", 1, SpanPitchSource.Dictionary, "[1] H↓LL")]
    [InlineData("ほんとうだ。", "ほんとう", "ほんとう", 0, SpanPitchSource.Dictionary, "[0] LHHH")]
    public void Sugiru_compounds_and_unique_kana_headwords_resolve_expected_pitch_end_to_end(
        string sentence,
        string targetSurface,
        string expectedReading,
        int expectedPrimary,
        SpanPitchSource expectedSource,
        string expectedNotation)
    {
        using var pipeline = CreatePipeline();

        var word = FindWord(pipeline.Analyze(sentence), targetSurface);
        Assert.Equal(expectedReading, Kana.ToHiragana(word.Reading));
        Assert.NotNull(word.SpanPitch);
        Assert.Equal(expectedSource, word.SpanPitch.Source);
        Assert.Equal(expectedPrimary, word.SpanPitch.Positions[0]);

        var pattern = PitchAccent.CreatePattern(expectedReading, word.SpanPitch.Positions[0]);
        Assert.NotNull(pattern);
        Assert.Equal(expectedNotation, pattern.Notation);
    }

    [RequiresAssetsFact(TestAssetRequirement.DictionaryPipeline)]
    [Trait("Category", "RequiresAssets")]
    public void Particles_with_multiple_kanji_homophones_do_not_resolve_kanji_pitch_end_to_end()
    {
        using var pipeline = CreatePipeline();

        var words = pipeline.Analyze("なにが起きたの？");
        Assert.Null(FindWord(words, "が").SpanPitch);
        Assert.Null(FindWord(words, "の").SpanPitch);

        var particleWords = pipeline.Analyze("彼は学校に行った。ここで遊ぶ。私も行く。");
        foreach (var particle in new[] { "は", "に", "で", "も" })
            Assert.Null(FindWord(particleWords, particle).SpanPitch);
    }

    [RequiresAssetsFact(TestAssetRequirement.DictionaryPipeline)]
    [Trait("Category", "RequiresAssets")]
    public void Accentual_phrases_resolve_connected_particle_pitch_end_to_end()
    {
        using var pipeline = CreatePipeline();

        var kareWords = pipeline.Analyze("彼は静かに頭を垂れた。");
        var wa = FindWord(kareWords, "は");
        Assert.Null(wa.SpanPitch);
        Assert.NotNull(wa.PhrasePitch);
        Assert.Equal([false], wa.PhrasePitch.HighMorae);
        Assert.False(wa.PhrasePitch.EndsHeibanPhrase);

        var hanaOdaka = pipeline.Analyze("花が美しい。");
        var hanaOdakaWord = FindWord(hanaOdaka, "花");
        var gaOdaka = FindWord(hanaOdaka, "が");
        Assert.Equal([false, true], hanaOdakaWord.PhrasePitch!.HighMorae);
        Assert.Equal([false], gaOdaka.PhrasePitch!.HighMorae);
        Assert.False(gaOdaka.PhrasePitch.EndsHeibanPhrase);

        var hanaHeiban = pipeline.Analyze("鼻が赤い。");
        var hanaHeibanWord = FindWord(hanaHeiban, "鼻");
        var gaHeiban = FindWord(hanaHeiban, "が");
        Assert.Equal([false, true], hanaHeibanWord.PhrasePitch!.HighMorae);
        Assert.False(hanaHeibanWord.PhrasePitch.EndsHeibanPhrase);
        Assert.Equal([true], gaHeiban.PhrasePitch!.HighMorae);
        Assert.True(gaHeiban.PhrasePitch.EndsHeibanPhrase);

        // Diagnostic summary assertions for particle sandhi cases against real UniDic 3.1.0.
        foreach (var (sentence, host, particle) in new[]
        {
            ("東京まで行く。", "東京", "まで"),
            ("京都まで行く。", "京都", "まで"),
            ("私だけ行く。", "私", "だけ"),
            ("五分くらいだ。", "五分", "くらい"),
            ("学生です。", "学生", "です"),
        })
        {
            var words = pipeline.Analyze(sentence);
            var h = FindWord(words, host);
            var p = FindWord(words, particle);
            Assert.True(p.PhrasePitch is not null,
                $"sentence='{sentence}', host={h.Surface}({Kana.ToHiragana(h.Reading)}, span={h.SpanPitch}, tok={h.Token.AType}, pos={h.SourceTokens[^1].PartsOfSpeech.Pos1}), "
                + $"particle={p.Surface}({Kana.ToHiragana(p.Reading)}, pos={p.SourceTokens[0].PartsOfSpeech.Pos1}, aCon={p.SourceTokens[0].AConType}, aMod={p.SourceTokens[0].AModType})");
        }
    }

    [RequiresAssetsFact(TestAssetRequirement.DictionaryPipeline)]
    [Trait("Category", "RequiresAssets")]
    public void Intra_span_particle_pitch_and_na_adjective_attachments_resolve_end_to_end()
    {
        using var pipeline = CreatePipeline();

        var bowedSentence = pipeline.Analyze("彼は静かに頭を垂れた。");
        var shizukani = FindWord(bowedSentence, "静かに");
        Assert.NotNull(shizukani.SpanPitch);
        Assert.Equal(SpanPitchSource.MorphologicalRule, shizukani.SpanPitch.Source);
        Assert.Equal("しずかに", shizukani.SpanPitch.Reading);
        Assert.Equal([1], shizukani.SpanPitch.Positions);

        var bowed = FindWord(bowedSentence, "頭を垂れた");
        Assert.Equal([("頭", (int?)0), ("を", null), ("垂れた", 1)],
            bowed.CorrectedPitchAccents.Select(segment => (segment.Surface, segment.AccentPosition)));
        Assert.Collection(bowed.PhraseSegments,
            head =>
            {
                Assert.Equal("頭", head.Surface);
                Assert.Equal([false, true, true], head.Pitch!.HighMorae);
                Assert.False(head.Pitch.EndsHeibanPhrase);
            },
            wo =>
            {
                Assert.Equal("を", wo.Surface);
                Assert.Equal([true], wo.Pitch!.HighMorae);
                Assert.True(wo.Pitch.EndsHeibanPhrase);
            },
            verb =>
            {
                Assert.Equal("垂れた", verb.Surface);
                Assert.Equal([true, false, false], verb.Pitch!.HighMorae);
                Assert.False(verb.Pitch.EndsHeibanPhrase);
            });

        var heelSentence = pipeline.Analyze("彼女は踵を返して去った。");
        var heel = FindWord(heelSentence, "踵を返して");
        Assert.Collection(heel.PhraseSegments,
            noun =>
            {
                Assert.Equal("踵", noun.Surface);
                Assert.Equal([false, true, true], noun.Pitch!.HighMorae);
                Assert.False(noun.Pitch.EndsHeibanPhrase);
            },
            wo =>
            {
                Assert.Equal("を", wo.Surface);
                Assert.Equal([true], wo.Pitch!.HighMorae);
                Assert.True(wo.Pitch.EndsHeibanPhrase);
            },
            verb =>
            {
                Assert.Equal("返して", verb.Surface);
                Assert.Equal([true, false, false, false], verb.Pitch!.HighMorae);
                Assert.False(verb.Pitch.EndsHeibanPhrase);
            });

        var shookSentence = pipeline.Analyze("彼は否定して頭を振った。");
        var shookOverridden = FindWord(shookSentence, "頭を振った");
        Assert.Collection(shookOverridden.PhraseSegments,
            head =>
            {
                Assert.Equal("頭", head.Surface);
                Assert.Equal([false, true, true], head.Pitch!.HighMorae);
                Assert.False(head.Pitch.EndsHeibanPhrase);
            },
            wo =>
            {
                Assert.Equal("を", wo.Surface);
                Assert.Equal([false], wo.Pitch!.HighMorae);
                Assert.False(wo.Pitch.EndsHeibanPhrase);
            },
            verb =>
            {
                Assert.Equal("振った", verb.Surface);
                Assert.Equal([false, true, true], verb.Pitch!.HighMorae);
                Assert.True(verb.Pitch.EndsHeibanPhrase);
            });

        var shookReverted = new GroupedWord(
            new LookupSpan(shookOverridden.SourceTokens, shookOverridden.LookupKey, shookOverridden.Entries),
            shookOverridden.Rects,
            shookOverridden.SourceTokenLines);
        Assert.False(shookReverted.HasOverriddenReading);
        pipeline.ResolvePitch(ref shookReverted);
        Assert.Collection(shookReverted.PhraseSegments,
            head => Assert.Equal([false, true, false], head.Pitch!.HighMorae),
            wo => Assert.Equal([false], wo.Pitch!.HighMorae),
            stem =>
            {
                Assert.Equal("振っ", stem.Surface);
                Assert.Equal([false, true], stem.Pitch!.HighMorae);
                Assert.False(stem.Pitch.EndsHeibanPhrase);
            },
            ta =>
            {
                Assert.Equal("た", ta.Surface);
                Assert.Equal([true], ta.Pitch!.HighMorae);
                Assert.True(ta.Pitch.EndsHeibanPhrase);
            });

        var naSentence = pipeline.Analyze("綺麗に咲いた。静かだ。静かです。");
        Assert.NotNull(FindWord(naSentence, "綺麗").PhrasePitch);
        Assert.NotNull(FindWord(naSentence, "に").PhrasePitch);
        Assert.NotNull(FindWord(naSentence, "だ").PhrasePitch);
        Assert.NotNull(FindWord(naSentence, "です").PhrasePitch);

        var manoatari = FindWord(pipeline.Analyze("目の当たりにする。"), "目の当たりにする");
        Assert.Collection(manoatari.PhraseSegments,
            noun => Assert.NotNull(noun.Pitch),
            ni => Assert.NotNull(ni.Pitch),
            suru => Assert.Equal("する", suru.Surface));

        var attoiuma = FindWord(pipeline.Analyze("あっという間に終わった。"), "あっという間に");
        Assert.Collection(attoiuma.PhraseSegments,
            aa => Assert.Equal("あっ", aa.Surface),
            to => Assert.Null(to.Pitch),
            iu => Assert.Equal("いう", iu.Surface),
            ma => Assert.NotNull(ma.Pitch),
            ni => Assert.NotNull(ni.Pitch));
    }

    [RequiresAssetsFact(TestAssetRequirement.DictionaryPipeline)]
    [Trait("Category", "RequiresAssets")]
    public void Cross_span_prefixes_and_suffixes_resolve_accentual_phrases_end_to_end()
    {
        using var pipeline = CreatePipeline();

        var sato = pipeline.Analyze("佐藤さんは優しい。");
        Assert.Null(FindWord(sato, "さん").SpanPitch);
        Assert.Equal([false, true, true], FindWord(sato, "佐藤").PhrasePitch!.HighMorae);
        Assert.Equal([true, true], FindWord(sato, "さん").PhrasePitch!.HighMorae);
        Assert.False(FindWord(sato, "さん").PhrasePitch!.EndsHeibanPhrase);
        Assert.Equal([true], FindWord(sato, "は").PhrasePitch!.HighMorae);
        Assert.True(FindWord(sato, "は").PhrasePitch!.EndsHeibanPhrase);

        var tanaka = pipeline.Analyze("田中さんが来た。");
        Assert.Equal([false, true, true], FindWord(tanaka, "田中").PhrasePitch!.HighMorae);
        Assert.False(FindWord(tanaka, "田中").PhrasePitch!.EndsHeibanPhrase);
        Assert.Equal([true, true, true], FindWord(tanaka, "さんが").PhrasePitch!.HighMorae);
        Assert.True(FindWord(tanaka, "さんが").PhrasePitch!.EndsHeibanPhrase);

        var misaki = pipeline.Analyze("美咲ちゃんも来た。");
        Assert.Null(FindWord(misaki, "ちゃん").SpanPitch);
        Assert.Equal([false, true, true], FindWord(misaki, "美咲").PhrasePitch!.HighMorae);
        Assert.Equal([false, false], FindWord(misaki, "ちゃん").PhrasePitch!.HighMorae);
        Assert.Equal([false], FindWord(misaki, "も").PhrasePitch!.HighMorae);

        var tarou = pipeline.Analyze("太郎君だ。");
        Assert.Null(FindWord(tarou, "君").SpanPitch);
        Assert.Equal([false, true, true], FindWord(tarou, "太郎").PhrasePitch!.HighMorae);
        Assert.Equal([true, true], FindWord(tarou, "君").PhrasePitch!.HighMorae);
        Assert.False(FindWord(tarou, "君").PhrasePitch!.EndsHeibanPhrase);
        Assert.Equal([true], FindWord(tarou, "だ").PhrasePitch!.HighMorae);
        Assert.True(FindWord(tarou, "だ").PhrasePitch!.EndsHeibanPhrase);

        var kanojotachi = pipeline.Analyze("彼女達は笑った。");
        Assert.Equal([false, true, true], FindWord(kanojotachi, "彼女").PhrasePitch!.HighMorae);
        Assert.Equal([false, false], FindWord(kanojotachi, "達").PhrasePitch!.HighMorae);
        Assert.Equal([false], FindWord(kanojotachi, "は").PhrasePitch!.HighMorae);

        var senpaitachi = pipeline.Analyze("先輩たちは強い。");
        Assert.Equal([false, true, true, true], FindWord(senpaitachi, "先輩").PhrasePitch!.HighMorae);
        Assert.Equal([false, false], FindWord(senpaitachi, "たち").PhrasePitch!.HighMorae);
        Assert.Equal([false], FindWord(senpaitachi, "は").PhrasePitch!.HighMorae);

        var eigatake = pipeline.Analyze("映画的に現代化した。");
        Assert.Null(FindWord(eigatake, "的").SpanPitch);
        Assert.Equal([false, true, true], FindWord(eigatake, "映画").PhrasePitch!.HighMorae);
        Assert.Equal([true, true], FindWord(eigatake, "的").PhrasePitch!.HighMorae);
        Assert.False(FindWord(eigatake, "的").PhrasePitch!.EndsHeibanPhrase);
        Assert.Equal([true], FindWord(eigatake, "に").PhrasePitch!.HighMorae);
        Assert.True(FindWord(eigatake, "に").PhrasePitch!.EndsHeibanPhrase);

        var nekofuu = pipeline.Analyze("猫風だ。");
        Assert.Null(FindWord(nekofuu, "風").SpanPitch);
        Assert.Equal([false, true], FindWord(nekofuu, "猫").PhrasePitch!.HighMorae);
        Assert.Equal([true, true], FindWord(nekofuu, "風").PhrasePitch!.HighMorae);
        Assert.False(FindWord(nekofuu, "風").PhrasePitch!.EndsHeibanPhrase);
        Assert.Equal([true], FindWord(nekofuu, "だ").PhrasePitch!.HighMorae);
        Assert.True(FindWord(nekofuu, "だ").PhrasePitch!.EndsHeibanPhrase);

        var gokazoku = pipeline.Analyze("ご家族とご一緒だ。");
        Assert.Equal([false], FindWord(gokazoku, "ご").PhrasePitch!.HighMorae);
        Assert.Equal([true, false, false], FindWord(gokazoku, "家族").PhrasePitch!.HighMorae);
        Assert.Equal([false], FindWord(gokazoku, "と").PhrasePitch!.HighMorae);

        var osushi = pipeline.Analyze("お寿司を食べる。");
        Assert.Null(FindWord(osushi, "お").SpanPitch);
        Assert.NotNull(FindWord(osushi, "お").PhrasePitch);
        Assert.NotNull(FindWord(osushi, "寿司").PhrasePitch);
        Assert.NotNull(FindWord(osushi, "を").PhrasePitch);

        var oneesama = pipeline.Analyze("お姉様だ。");
        Assert.Null(FindWord(oneesama, "お姉").PhrasePitch);
        Assert.Null(FindWord(oneesama, "様だ").PhrasePitch);
    }

    [RequiresAssetsTheory(TestAssetRequirement.DictionaryPipeline)]
    [Trait("Category", "RequiresAssets")]
    [InlineData("五人と12人。", "五人", "ごにん", 2)]
    [InlineData("五人と12人。", "12人", "じゅうににん", 3)]
    [InlineData("四回と12回。", "四回", "よんかい", 3)]
    [InlineData("四回と12回。", "12回", "じゅうにかい", 4)]
    [InlineData("五枚と12枚。", "五枚", "ごまい", 1)]
    [InlineData("五枚と12枚。", "12枚", "じゅうにまい", 3)]
    [InlineData("三冊と12冊。", "三冊", "さんさつ", 1)]
    [InlineData("三冊と12冊。", "12冊", "じゅうにさつ", 3)]
    [InlineData("九本と12本。", "九本", "きゅうほん", 1)]
    [InlineData("九本と12本。", "12本", "じゅうにほん", 3)]
    [InlineData("三個と12個。", "三個", "さんこ", 1)]
    [InlineData("三個と12個。", "12個", "じゅうにこ", 3)]
    [InlineData("3分と15分。", "3分", "さんぷん", 1)]
    [InlineData("3分と15分。", "15分", "じゅうごふん", 3)]
    [InlineData("五円と12円。", "五円", "ごえん", 1)]
    [InlineData("五円と12円。", "12円", "じゅうにえん", 3)]
    [InlineData("二年と12年。", "二年", "にねん", 1)]
    [InlineData("二年と12年。", "12年", "じゅうにねん", 3)]
    [InlineData("12日と14日。", "12日", "じゅうににち", 3)]
    [InlineData("12日と14日。", "14日", "じゅうよっか", 3)]
    [InlineData("三歳と12歳。", "三歳", "さんさい", 1)]
    [InlineData("三歳と12歳。", "12歳", "じゅうにさい", 3)]
    [InlineData("四階と12階。", "四階", "よんかい", 0)]
    [InlineData("四階と12階。", "12階", "じゅうにかい", 4)]
    [InlineData("10円と100円と200円と1000円。", "10円", "じゅうえん", 0)]
    [InlineData("10円と100円と200円と1000円。", "100円", "ひゃくえん", 0)]
    [InlineData("10円と100円と200円と1000円。", "200円", "にひゃくえん", 3)]
    [InlineData("10円と100円と200円と1000円。", "1000円", "せんえん", 0)]
    [InlineData("14人と24人。", "14人", "じゅうよにん", 3)]
    [InlineData("14人と24人。", "24人", "にじゅうよにん", 4)]
    [InlineData("100週間待った。", "100週間", "ひゃくしゅうかん", 3)]
    [InlineData("何週間と何年生。", "何週間", "なんしゅうかん", 1)]
    [InlineData("何週間と何年生。", "何年生", "なんねんせい", 0)]
    [InlineData("10秒と3時と2台と5件と3杯と1番。", "10秒", "じゅうびょう", 1)]
    [InlineData("10秒と3時と2台と5件と3杯と1番。", "3時", "さんじ", 1)]
    [InlineData("10秒と3時と2台と5件と3杯と1番。", "2台", "にだい", 1)]
    [InlineData("10秒と3時と2台と5件と3杯と1番。", "5件", "ごけん", 1)]
    [InlineData("10秒と3時と2台と5件と3杯と1番。", "3杯", "さんばい", 1)]
    [InlineData("10秒と3時と2台と5件と3杯と1番。", "1番", "いちばん", 2)]
    [InlineData("十分だった。", "十分", "じゅうぶん", 3)]
    public void Expanded_counters_resolve_reading_and_pitch_end_to_end(
        string sentence, string targetSurface, string expectedReading, int expectedPrimary)
    {
        using var pipeline = CreatePipeline();

        var word = FindWord(pipeline.Analyze(sentence), targetSurface);
        Assert.Equal(expectedReading, Kana.ToHiragana(word.Reading));
        Assert.NotNull(word.SpanPitch);
        Assert.Equal(expectedPrimary, word.SpanPitch.Positions[0]);
    }

    [RequiresAssetsFact(TestAssetRequirement.DictionaryPipeline)]
    [Trait("Category", "RequiresAssets")]
    public void Phrase_continuation_rules_cover_te_de_odaka_no_trailing_clauses_and_final_particles_end_to_end()
    {
        using var pipeline = CreatePipeline();

        var teDe = pipeline.Analyze("食べてから行く。見てもいい。飲んではいけない。高くても買う。");
        Assert.NotNull(FindWord(teDe, "から").PhrasePitch);
        Assert.Equal(2, teDe.Count(word => word.Surface == "も" && word.PhrasePitch is not null));
        Assert.NotNull(FindWord(teDe, "は").PhrasePitch);

        var hanaNo = pipeline.Analyze("花の香り。");
        Assert.Equal([true], FindWord(hanaNo, "の").PhrasePitch!.HighMorae);
        Assert.True(FindWord(hanaNo, "の").PhrasePitch!.EndsHeibanPhrase);

        var yamaNo = pipeline.Analyze("山の上。");
        Assert.Equal([true], FindWord(yamaNo, "の").PhrasePitch!.HighMorae);
        Assert.True(FindWord(yamaNo, "の").PhrasePitch!.EndsHeibanPhrase);

        var otokoNo = pipeline.Analyze("男の声。");
        Assert.Equal([true], FindWord(otokoNo, "の").PhrasePitch!.HighMorae);
        Assert.True(FindWord(otokoNo, "の").PhrasePitch!.EndsHeibanPhrase);

        var imoutoNo = pipeline.Analyze("妹の本。");
        Assert.Equal([true], FindWord(imoutoNo, "の").PhrasePitch!.HighMorae);
        Assert.True(FindWord(imoutoNo, "の").PhrasePitch!.EndsHeibanPhrase);

        var ameNo = pipeline.Analyze("雨の日。");
        Assert.Equal([false], FindWord(ameNo, "の").PhrasePitch!.HighMorae);
        Assert.Equal(1, FindWord(ameNo, "の").PhrasePitch!.PhraseAccentPosition);

        var meNo = pipeline.Analyze("目の形。");
        Assert.Equal([false], FindWord(meNo, "の").PhrasePitch!.HighMorae);
        Assert.Equal(1, FindWord(meNo, "の").PhrasePitch!.PhraseAccentPosition);

        var nipponNo = pipeline.Analyze("日本の文化。");
        Assert.Equal([false], FindWord(nipponNo, "の").PhrasePitch!.HighMorae);
        Assert.Equal(3, FindWord(nipponNo, "の").PhrasePitch!.PhraseAccentPosition);

        var anoKoro = pipeline.Analyze("あの頃の練習は本当に辛かった。");
        Assert.NotEmpty(FindWord(anoKoro, "あの頃").PhraseSegments);
        Assert.Equal([false], FindWord(anoKoro, "の").PhrasePitch!.HighMorae);

        var finals = pipeline.Analyze(
            "高いですよ。学生ですよ。学生ですね。学生ですか。学生だったよ。静かだったよ。静かだよ。食べますよ。食べますか。");
        Assert.All(
            finals.Where(word => word.Surface is "よ" or "ね" or "か" or "ですか"),
            word => Assert.NotNull(word.PhrasePitch));
    }

    [RequiresAssetsTheory(TestAssetRequirement.DictionaryPipeline)]
    [Trait("Category", "RequiresAssets")]
    [InlineData("そろそろ食べよう。", "食べよう", 3)]
    [InlineData("一緒に行こう。", "行こう", 2)]
    [InlineData("食べて、食べた。", "食べて", 1)]
    [InlineData("食べて、食べた。", "食べた", 1)]
    [InlineData("見て、見た。", "見て", 1)]
    [InlineData("見て、見た。", "見た", 1)]
    [InlineData("集めて、書いた、歩いて。", "集めて", 2)]
    [InlineData("集めて、書いた、歩いて。", "書いた", 1)]
    [InlineData("集めて、書いた、歩いて。", "歩いて", 2)]
    [InlineData("飲んで、飲んだ。", "飲んで", 1)]
    [InlineData("飲んで、飲んだ。", "飲んだ", 1)]
    [InlineData("呼んで、呼んだ。", "呼んで", 0)]
    [InlineData("呼んで、呼んだ。", "呼んだ", 0)]
    [InlineData("行って、行った。", "行って", 0)]
    [InlineData("行って、行った。", "行った", 0)]
    [InlineData("買って、買った。", "買って", 0)]
    [InlineData("買って、買った。", "買った", 0)]
    [InlineData("電気をつけて。", "つけて", 2)]
    [InlineData("誰か助けて。", "助けて", 3)]
    [InlineData("私を信じて。", "信じて", 1)]
    public void Verb_te_ta_volitional_and_devoiced_exceptions_resolve_end_to_end(
        string sentence, string targetSurface, int expectedPrimary)
    {
        using var pipeline = CreatePipeline();

        var word = FindWord(pipeline.Analyze(sentence), targetSurface);
        Assert.NotNull(word.SpanPitch);
        Assert.Equal(expectedPrimary, word.SpanPitch.Positions[0]);
    }

    [RequiresAssetsTheory(TestAssetRequirement.DictionaryPipeline)]
    [Trait("Category", "RequiresAssets")]
    [InlineData("食べます。行きます。", "食べます", 3)]
    [InlineData("食べます。行きます。", "行きます", 3)]
    [InlineData("食べません。買いません。", "食べません", 4)]
    [InlineData("食べません。買いません。", "買いません", 4)]
    [InlineData("食べませんでした。", "食べませんでした", 4)]
    [InlineData("食べない。行かない。買わない。", "食べない", 2)]
    [InlineData("食べない。行かない。買わない。", "行かない", 0)]
    [InlineData("食べない。行かない。買わない。", "買わない", 0)]
    [InlineData("食べなかった。行かなかった。買わなかった。", "食べなかった", 2)]
    [InlineData("食べなかった。行かなかった。買わなかった。", "行かなかった", 3)]
    [InlineData("食べなかった。行かなかった。買わなかった。", "買わなかった", 3)]
    [InlineData("食べたい。行きたい。", "食べたい", 3)]
    [InlineData("食べたい。行きたい。", "行きたい", 3)]
    [InlineData("食べたかった。行きたかった。", "食べたかった", 3)]
    [InlineData("食べたかった。行きたかった。", "行きたかった", 3)]
    [InlineData("食べられる。食べさせられる。食べさせられた。", "食べられる", 4)]
    [InlineData("食べられる。食べさせられる。食べさせられた。", "食べさせられる", 6)]
    [InlineData("食べられる。食べさせられる。食べさせられた。", "食べさせられた", 5)]
    [InlineData("食べたら。行ったら。", "食べたら", 1)]
    [InlineData("食べたら。行ったら。", "行ったら", 3)]
    public void Multi_layer_verb_auxiliary_chains_resolve_end_to_end(
        string sentence, string targetSurface, int expectedPrimary)
    {
        using var pipeline = CreatePipeline();

        var word = FindWord(pipeline.Analyze(sentence), targetSurface);
        Assert.NotNull(word.SpanPitch);
        Assert.Equal(expectedPrimary, word.SpanPitch.Positions[0]);
    }

    [RequiresAssetsTheory(TestAssetRequirement.DictionaryPipeline)]
    [Trait("Category", "RequiresAssets")]
    [InlineData("高かった。赤かった。白かった。面白かった。", "高かった", 2)]
    [InlineData("高かった。赤かった。白かった。面白かった。", "赤かった", 2)]
    [InlineData("高かった。赤かった。白かった。面白かった。", "白かった", 2)]
    [InlineData("高かった。赤かった。白かった。面白かった。", "面白かった", 4)]
    [InlineData("高くて。赤くて。", "高くて", 2)]
    [InlineData("高くて。赤くて。", "赤くて", 2)]
    [InlineData("高いです。赤いです。", "高いです", 2)]
    [InlineData("高いです。赤いです。", "赤いです", 2)]
    [InlineData("論理的だ。物理学を学ぶ。", "論理的", 0)]
    [InlineData("論理的だ。物理学を学ぶ。", "物理学", 3)]
    [InlineData("食べやすい。食べすぎる。食べすぎた。食べやすかった。", "食べやすい", 4)]
    [InlineData("食べやすい。食べすぎる。食べすぎた。食べやすかった。", "食べすぎる", 4)]
    [InlineData("食べやすい。食べすぎる。食べすぎた。食べやすかった。", "食べすぎた", 3)]
    [InlineData("食べやすい。食べすぎる。食べすぎた。食べやすかった。", "食べやすかった", 4)]
    [InlineData("食べやすくて食べやすいです。", "食べやすくて", 4)]
    [InlineData("食べやすくて食べやすいです。", "食べやすいです", 4)]
    [InlineData("お寿司とお米とお茶碗。", "お米", 0)]
    [InlineData("スイカかお茶かご飯。", "お茶", 0)]
    [InlineData("スイカかお茶かご飯。", "ご飯", 1)]
    [InlineData("お米、お水、お弁当、お菓子。", "お水", 0)]
    [InlineData("お米、お水、お弁当、お菓子。", "お弁当", 0)]
    [InlineData("お米、お水、お弁当、お菓子。", "お菓子", 2)]
    [InlineData("今テレビを見ている。", "テレビ", 1)]
    [InlineData("今テレビを見ている。", "見て", 1)]
    public void Adjectives_affixes_and_lexical_compounds_resolve_end_to_end(
        string sentence, string targetSurface, int expectedPrimary)
    {
        using var pipeline = CreatePipeline();

        var word = FindWord(pipeline.Analyze(sentence), targetSurface);
        Assert.NotNull(word.SpanPitch);
        Assert.Equal(expectedPrimary, word.SpanPitch.Positions[0]);
    }

    [RequiresAssetsFact(TestAssetRequirement.DictionaryPipeline)]
    [Trait("Category", "RequiresAssets")]
    public void Particle_before_honorific_prefix_and_dictionary_adjectival_suffix_compounds_preserve_exact_boundaries()
    {
        using var pipeline = CreatePipeline();

        var prefixWords = pipeline.Analyze("お寿司とお米とお茶碗。");
        Assert.DoesNotContain(prefixWords, word => word.Surface == "とお");
        Assert.Contains(prefixWords, word => word.Surface == "お米");

        var kanaCollisionWords = pipeline.Analyze("スイカかお茶かご飯。");
        Assert.DoesNotContain(kanaCollisionWords, word => word.Surface is "かお" or "かご");
        Assert.Contains(kanaCollisionWords, word => word.Surface == "お茶");
        Assert.Contains(kanaCollisionWords, word => word.Surface == "ご飯");

        var dictCompound = FindWord(pipeline.Analyze("分かりやすかった。"), "分かりやすかった");
        Assert.Equal("分かりやすい", dictCompound.LookupKey);
        Assert.NotNull(dictCompound.SpanPitch);
        Assert.Equal(5, dictCompound.SpanPitch.Positions[0]);
    }

    [RequiresAssetsTheory(TestAssetRequirement.DictionaryPipeline)]
    [Trait("Category", "RequiresAssets")]
    [InlineData("お寿司", 2, SpanPitchSource.MorphologicalRule)]
    [InlineData("お茶碗", 0, SpanPitchSource.MorphologicalRule)]
    public void Real_unidic_tokens_for_unmerged_affixes_resolve_accurately_when_grouped(
        string phrase, int expectedPrimary, SpanPitchSource expectedSource)
    {
        using var pipeline = CreatePipeline();

        var pitch = pipeline.ResolveAsSingleGroupedSpan(phrase);
        Assert.NotNull(pitch);
        Assert.Equal(expectedSource, pitch.Source);
        Assert.Equal(expectedPrimary, pitch.Positions[0]);
    }

    [RequiresAssetsFact(TestAssetRequirement.DictionaryPipeline)]
    [Trait("Category", "RequiresAssets")]
    public void Particle_closing_compound_boundaries_prevent_false_merges_and_preserve_consistent_entries()
    {
        using var pipeline = CreatePipeline();

        var timeWords = pipeline.Analyze("もうすぐ一時になる。");
        Assert.DoesNotContain(timeWords, word => word.Surface == "一時に");
        var ichiji = FindWord(timeWords, "一時");
        Assert.Equal("いちじ", Kana.ToHiragana(ichiji.Reading));
        Assert.Equal(2, ichiji.SpanPitch!.Positions[0]);

        var todayWords = pipeline.Analyze("今日はいい天気だ。");
        Assert.DoesNotContain(todayWords, word => word.Surface is "今日は" or "はいい");
        var kyou = FindWord(todayWords, "今日");
        Assert.Equal("きょう", Kana.ToHiragana(kyou.Reading));
        Assert.Equal(1, kyou.SpanPitch!.Positions[0]);
        Assert.Contains(todayWords, word => word.Surface == "は");
        var goodWeather = FindWord(todayWords, "いい天気");
        Assert.Equal("いいてんき", Kana.ToHiragana(goodWeather.Reading));
        Assert.False(goodWeather.HasOverriddenReading);
        Assert.Equal([("いい", (int?)1), ("天気", 1)],
            goodWeather.PitchAccents.Select(pitch => (pitch.Surface, pitch.AccentPosition)));

        var whoWords = pipeline.Analyze("誰が来たの？");
        Assert.DoesNotContain(whoWords, word => word.Surface == "誰が");
        var dare = FindWord(whoWords, "誰");
        Assert.Equal("だれ", Kana.ToHiragana(dare.Reading));
        Assert.Equal(1, dare.SpanPitch!.Positions[0]);

        var tameWords = pipeline.Analyze("彼の為に頑張る。");
        Assert.DoesNotContain(tameWords, word => word.Surface == "彼の");
        var kare = FindWord(tameWords, "彼");
        Assert.Equal("かれ", Kana.ToHiragana(kare.Reading));
        Assert.Contains(tameWords, word => word.Surface == "の");
        var tame = FindWord(tameWords, "為に");
        Assert.Equal("ために", Kana.ToHiragana(tame.Reading));

        var yue = FindWord(pipeline.Analyze("故に正しい。"), "故に");
        Assert.Equal("ゆえに", Kana.ToHiragana(yue.Reading));

        var imada = FindWord(pipeline.Analyze("未だに信じられない。"), "未だに");
        Assert.Equal("いまだに", Kana.ToHiragana(imada.Reading));

        var mushou = FindWord(pipeline.Analyze("無性に腹が立つ。"), "無性に");
        Assert.Equal("むしょうに", Kana.ToHiragana(mushou.Reading));

        var attoiuma = FindWord(pipeline.Analyze("あっという間に終わった。"), "あっという間に");
        Assert.Equal("あっというまに", Kana.ToHiragana(attoiuma.Reading));
    }

    [RequiresAssetsTheory(TestAssetRequirement.DictionaryPipeline)]
    [Trait("Category", "RequiresAssets")]
    [InlineData("もうすぐ一時になる。", "一時", "いちじ", 2)]
    [InlineData("一時の気の迷いだ。", "一時", "いっとき", 4)]
    [InlineData("支払う額は大きい。", "額", "がく", 0)]
    [InlineData("額に汗をかく。", "額", "ひたい", 0)]
    [InlineData("本を開く。", "開く", "ひらく", 2)]
    [InlineData("ドアが開く。", "開く", "あく", 0)]
    [InlineData("別れは辛い。", "辛い", "つらい", 0)]
    [InlineData("このカレーは辛い。", "辛い", "からい", 2)]
    [InlineData("今日はいい天気だ。", "今日", "きょう", 1)]
    [InlineData("今日の社会問題。", "今日", "こんにち", 1)]
    [InlineData("明日に向かって歩く。", "明日", "あす", 2)]
    [InlineData("明日また会おう。", "明日", "あした", 3)]
    [InlineData("人気が高い店だ。", "人気", "にんき", 0)]
    [InlineData("人気のない廊下。", "人気", "ひとけ", 0)]
    [InlineData("海の生物を調べる。", "生物", "せいぶつ", 1)]
    [InlineData("夏は生物に気をつける。", "生物", "なまもの", 2)]
    [InlineData("絵が下手だ。", "下手", "へた", 2)]
    [InlineData("下手から声をかける。", "下手", "したて", 0)]
    [InlineData("次の角を曲がる。", "角", "かど", 1)]
    [InlineData("牛の角を触る。", "角", "つの", 2)]
    [InlineData("大家に家賃を払う。", "大家", "おおや", 1)]
    [InlineData("音楽の大家に学ぶ。", "大家", "たいか", 1)]
    [InlineData("少し工夫が必要だ。", "工夫", "くふう", 0)]
    [InlineData("工事現場の工夫が働く。", "工夫", "こうふ", 1)]
    [InlineData("心中を図る。", "心中", "しんじゅう", 0)]
    [InlineData("心中を察する。", "心中", "しんちゅう", 1)]
    [InlineData("表に出ろ。", "表", "おもて", 3)]
    [InlineData("結果をまとめた表。", "表", "ひょう", 0)]
    public void Fourteen_homograph_pairs_resolve_contextual_readings_and_kanjium_pitch_end_to_end(
        string sentence, string targetSurface, string expectedReading, int expectedPrimaryPitch)
    {
        using var pipeline = CreatePipeline();

        var word = FindWord(pipeline.Analyze(sentence), targetSurface);
        if (Kana.ToHiragana(word.Reading) != expectedReading)
        {
            word = word.WithOverriddenReading(expectedReading);
            pipeline.ResolvePitch(ref word);
        }

        Assert.Equal(expectedReading, Kana.ToHiragana(word.Reading));
        Assert.NotNull(word.SpanPitch);
        Assert.Equal(expectedPrimaryPitch, word.SpanPitch.Positions[0]);
    }

    [RequiresAssetsTheory(TestAssetRequirement.DictionaryPipeline)]
    [Trait("Category", "RequiresAssets")]
    [InlineData("会議を行った。", "行った", "いった", 0)]
    [InlineData("学校へ行った。", "行った", "おこなった", 0)]
    [InlineData("学校に通った。", "通った", "とおった", 1)]
    [InlineData("席が空いた。", "空いた", "すいた", 0)]
    [InlineData("ドアが開いた。", "開いた", "あいた", 0)]
    [InlineData("水を避けて歩いた。", "避けて", "よけて", 1)]
    [InlineData("とても辛かった。", "辛かった", "からかった", 2)]
    public void Overridden_inflected_homographs_recalculate_whole_span_morphological_pitch_end_to_end(
        string sentence, string targetSurface, string targetReading, int expectedPrimaryPitch)
    {
        using var pipeline = CreatePipeline();

        var original = FindWord(pipeline.Analyze(sentence), targetSurface);
        Assert.NotEqual(targetReading, Kana.ToHiragana(original.Reading));

        var corrected = original.WithOverriddenReading(targetReading);
        pipeline.ResolvePitch(ref corrected);

        var summary = $"sentence='{sentence}', surface='{targetSurface}', orig='{Kana.ToHiragana(original.Reading)}', "
            + $"origTokens=[{string.Join(", ", original.SourceTokens.Select(t => $"{t.Surface}:{Kana.ToHiragana(t.Reading)}/{t.PartsOfSpeech.Pos1}/{t.ConjugationType}/{t.ConjugationForm}/a={t.AType}/c={t.AConType}/m={t.AModType}"))}], "
            + $"spanPitch={corrected.SpanPitch}, wordPitch={corrected.WordPitch}, "
            + $"segments=[{string.Join(", ", corrected.CorrectedPitchAccents.Select(s => $"{s.Surface}:{s.Reading}@{s.AccentPosition}"))}]";
        Assert.True(corrected.SpanPitch is not null, summary);
        Assert.Equal(SpanPitchSource.MorphologicalRule, corrected.SpanPitch.Source);
        Assert.Equal(expectedPrimaryPitch, corrected.SpanPitch.Positions[0]);
        Assert.Null(corrected.WordPitch);
        Assert.Empty(corrected.CorrectedPitchAccents);
    }

    [RequiresAssetsFact(TestAssetRequirement.DictionaryPipeline)]
    [Trait("Category", "RequiresAssets")]
    public void Suru_iru_continuations_connect_accentual_phrases_end_to_end()
    {
        using var pipeline = CreatePipeline();

        // Local 0 ms preview: 根負け + して + いる -> single 8-mora [0] AP; 頃 + だ stays [1].
        var konmakeWords = pipeline.Analyze("なら自分の良心も道徳も、いいかげん根負けしている頃だ。");
        var konmake = FindWord(konmakeWords, "根負け");
        var shite = FindWord(konmakeWords, "して");
        var konmakeIru = FindWord(konmakeWords, "いる");
        Assert.Equal(0, konmake.PhrasePitch!.PhraseAccentPosition);
        Assert.Equal(8, konmake.PhrasePitch.PhraseMoraCount);
        Assert.Equal([false, true, true, true], konmake.PhrasePitch.HighMorae);
        Assert.False(konmake.PhrasePitch.EndsHeibanPhrase);
        Assert.Equal(0, shite.PhrasePitch!.PhraseAccentPosition);
        Assert.Equal(8, shite.PhrasePitch.PhraseMoraCount);
        Assert.Equal([true, true], shite.PhrasePitch.HighMorae);
        Assert.False(shite.PhrasePitch.EndsHeibanPhrase);
        Assert.Equal(0, konmakeIru.PhrasePitch!.PhraseAccentPosition);
        Assert.Equal(8, konmakeIru.PhrasePitch.PhraseMoraCount);
        Assert.Equal([true, true], konmakeIru.PhrasePitch.HighMorae);
        Assert.True(konmakeIru.PhrasePitch.EndsHeibanPhrase);
        var koro = FindWord(konmakeWords, "頃");
        var da = FindWord(konmakeWords, "だ");
        Assert.Equal(1, koro.PhrasePitch!.PhraseAccentPosition);
        Assert.Equal([true, false], koro.PhrasePitch.HighMorae);
        Assert.Equal([false], da.PhrasePitch!.HighMorae);

        // Local 0 ms preview: 分かって + いる -> single 6-mora [2] AP.
        var wakatteWords = pipeline.Analyze("彼女の言いたい事は分かっている。");
        var wakatte = FindWord(wakatteWords, "分かって");
        var wakatteIru = FindWord(wakatteWords, "いる");
        Assert.Equal(2, wakatte.PhrasePitch!.PhraseAccentPosition);
        Assert.Equal(6, wakatte.PhrasePitch.PhraseMoraCount);
        Assert.Equal([false, true, false, false], wakatte.PhrasePitch.HighMorae);
        Assert.Equal(2, wakatteIru.PhrasePitch!.PhraseAccentPosition);
        Assert.Equal(6, wakatteIru.PhrasePitch.PhraseMoraCount);
        Assert.Equal([false, false], wakatteIru.PhrasePitch.HighMorae);

        // Local 0 ms preview: 準備 + して + いる -> single 7-mora [1] AP.
        var junbiWords = pipeline.Analyze("準備している。");
        Assert.Equal(1, FindWord(junbiWords, "準備").PhrasePitch!.PhraseAccentPosition);
        Assert.Equal(7, FindWord(junbiWords, "準備").PhrasePitch!.PhraseMoraCount);
        Assert.Equal(1, FindWord(junbiWords, "して").PhrasePitch!.PhraseAccentPosition);
        Assert.Equal(1, FindWord(junbiWords, "いる").PhrasePitch!.PhraseAccentPosition);

        // Local 0 ms preview: 見て + いる -> single 4-mora [1] AP.
        var miteWords = pipeline.Analyze("今テレビを見ている。");
        var mite = FindWord(miteWords, "見て");
        var miteIru = FindWord(miteWords, "いる");
        Assert.Equal(1, mite.PhrasePitch!.PhraseAccentPosition);
        Assert.Equal(4, mite.PhrasePitch.PhraseMoraCount);
        Assert.Equal([true, false], mite.PhrasePitch.HighMorae);
        Assert.Equal(1, miteIru.PhrasePitch!.PhraseAccentPosition);
        Assert.Equal(4, miteIru.PhrasePitch.PhraseMoraCount);
        Assert.Equal([false, false], miteIru.PhrasePitch.HighMorae);

        // Local 0 ms preview does NOT hardcode OOV -子 names (青 stays separate from 子 + は).
        var aokoLocal = pipeline.Analyze("よし、と青子は勢いよく体を起こす。");
        Assert.Null(FindWord(aokoLocal, "青").PhrasePitch);
        Assert.Equal(0, FindWord(aokoLocal, "子").PhrasePitch!.PhraseAccentPosition);
    }

    [RequiresAssetsFact(TestAssetRequirement.DictionaryPipeline | TestAssetRequirement.PitchAccentModel)]
    [Trait("Category", "RequiresAssets")]
    [Trait("AssetScope", "LocalTrainer")]
    public void Llm_phrase_groups_connect_oov_names_and_auxiliary_continuations_end_to_end()
    {
        using var pipeline = CreatePipeline();
        Assert.True(pipeline.HasNeuralPredictor,
            "Expected neural pitch-accent fallback model. Run scripts/Prepare-PitchAccentModel.ps1.");

        var aokoLocal = pipeline.Analyze("よし、と青子は勢いよく体を起こす。");
        Assert.Null(FindWord(aokoLocal, "青").PhrasePitch);
        Assert.Equal(0, FindWord(aokoLocal, "子").PhrasePitch!.PhraseAccentPosition);

        // With LLM phrase group [青, 子], clears stale 子+は, predicts a unified 青子 contour ({0, 1} on untagged common-noun tokens),
        // and attaches trailing は as a single 4-mora accentual phrase whose slices match PitchAccent.BuildPattern.
        var aokoGrouped = pipeline.ResolveWithLlmAnnotations(
            aokoLocal,
            new Dictionary<(string SegmentId, int SpanIndex), (string Headword, string Reading)>(),
            [FindGroupHint(aokoLocal, "青", "子")]);
        var ao = FindWord(aokoGrouped, "青");
        var ko = FindWord(aokoGrouped, "子");
        var wa = FindWord(aokoGrouped, "は");
        var aokoAccent = ao.PhrasePitch!.PhraseAccentPosition;
        Assert.InRange(aokoAccent, 0, 1);
        Assert.Equal(4, ao.PhrasePitch.PhraseMoraCount);
        Assert.Equal(aokoAccent, ko.PhrasePitch!.PhraseAccentPosition);
        Assert.Equal(4, ko.PhrasePitch.PhraseMoraCount);
        Assert.Equal(aokoAccent, wa.PhrasePitch!.PhraseAccentPosition);
        Assert.Equal(4, wa.PhrasePitch.PhraseMoraCount);
        var aokoPattern = PitchAccent.BuildPattern(aokoAccent, 4).ToArray();
        Assert.Equal(aokoPattern[..2], ao.PhrasePitch.HighMorae);
        Assert.Equal(aokoPattern[2..3], ko.PhrasePitch.HighMorae);
        Assert.Equal(aokoPattern[3..4], wa.PhrasePitch.HighMorae);
        Assert.False(ao.PhrasePitch.EndsHeibanPhrase);
        Assert.False(ko.PhrasePitch.EndsHeibanPhrase);
        Assert.Equal(aokoAccent == 0, wa.PhrasePitch.EndsHeibanPhrase);

        // With LLM override 子 -> こ and group [青, 子], UniDic recovers 名詞/子(コ), skips C4 for all-nominal compound,
        // and ONNX connects 青子 into a unified 3-mora accentual phrase ({0, 1}) while preserving 分かって+いる[2].
        var aokoJishin = pipeline.Analyze("なにより青子自身がよく分かっている。");
        var koJishin = FindWord(aokoJishin, "子");
        var overridden = pipeline.ResolveWithLlmAnnotations(
            aokoJishin,
            new Dictionary<(string SegmentId, int SpanIndex), (string Headword, string Reading)>
            {
                [(koJishin.SegmentId!, koJishin.SegmentSpanIndex!.Value)] = ("子", "こ"),
            },
            [FindGroupHint(aokoJishin, "青", "子")]);
        var aoJishin = FindWord(overridden, "青");
        var koOverridden = FindWord(overridden, "子");
        var aokoJishinAccent = aoJishin.PhrasePitch!.PhraseAccentPosition;
        Assert.InRange(aokoJishinAccent, 0, 1);
        Assert.Equal(3, aoJishin.PhrasePitch.PhraseMoraCount);
        Assert.Equal(aokoJishinAccent, koOverridden.PhrasePitch!.PhraseAccentPosition);
        Assert.Equal(3, koOverridden.PhrasePitch.PhraseMoraCount);
        var aokoJishinPattern = PitchAccent.BuildPattern(aokoJishinAccent, 3).ToArray();
        Assert.Equal(aokoJishinPattern[..2], aoJishin.PhrasePitch.HighMorae);
        Assert.Equal(aokoJishinPattern[2..3], koOverridden.PhrasePitch.HighMorae);
        Assert.Equal(2, FindWord(overridden, "分かって").PhrasePitch!.PhraseAccentPosition);
        Assert.Equal(2, FindWord(overridden, "いる").PhrasePitch!.PhraseAccentPosition);

        // Auxiliary verb continuations resolved generally via LLM phrase groups:
        var sugiteWords = pipeline.Analyze("時間が過ぎてしまった。");
        var sugiteGrouped = pipeline.ResolveWithLlmAnnotations(
            sugiteWords,
            new Dictionary<(string SegmentId, int SpanIndex), (string Headword, string Reading)>(),
            [FindGroupHint(sugiteWords, "過ぎて", "しまった")]);
        Assert.Equal(1, FindWord(sugiteGrouped, "過ぎて").PhrasePitch!.PhraseAccentPosition);
        Assert.Equal(7, FindWord(sugiteGrouped, "過ぎて").PhrasePitch!.PhraseMoraCount);
        Assert.Equal(1, FindWord(sugiteGrouped, "しまった").PhrasePitch!.PhraseAccentPosition);

        var tabeteOkuWords = pipeline.Analyze("先に食べておく。");
        var tabeteOkuGrouped = pipeline.ResolveWithLlmAnnotations(
            tabeteOkuWords,
            new Dictionary<(string SegmentId, int SpanIndex), (string Headword, string Reading)>(),
            [FindGroupHint(tabeteOkuWords, "食べて", "おく")]);
        Assert.Equal(1, FindWord(tabeteOkuGrouped, "食べて").PhrasePitch!.PhraseAccentPosition);
        Assert.Equal(5, FindWord(tabeteOkuGrouped, "食べて").PhrasePitch!.PhraseMoraCount);
        Assert.Equal(1, FindWord(tabeteOkuGrouped, "おく").PhrasePitch!.PhraseAccentPosition);

        var aruiteIkuWords = pipeline.Analyze("歩いていく。");
        var aruiteIkuGrouped = pipeline.ResolveWithLlmAnnotations(
            aruiteIkuWords,
            new Dictionary<(string SegmentId, int SpanIndex), (string Headword, string Reading)>(),
            [FindGroupHint(aruiteIkuWords, "歩いて", "いく")]);
        Assert.Equal(2, FindWord(aruiteIkuGrouped, "歩いて").PhrasePitch!.PhraseAccentPosition);
        Assert.Equal(6, FindWord(aruiteIkuGrouped, "歩いて").PhrasePitch!.PhraseMoraCount);
        Assert.Equal(2, FindWord(aruiteIkuGrouped, "いく").PhrasePitch!.PhraseAccentPosition);

        // OOV male name 草十郎 + は -> single unified 7-mora accentual phrase (そ-う-じゅ-う-ろ-う-は) whose slices match
        // PitchAccent.BuildPattern and whose EndsHeibanPhrase flag tracks accent == 0 on は.
        var soujuurouWords = pipeline.Analyze("草十郎は笑った。");
        var soujuurouGrouped = pipeline.ResolveWithLlmAnnotations(
            soujuurouWords,
            new Dictionary<(string SegmentId, int SpanIndex), (string Headword, string Reading)>(),
            [FindGroupHint(soujuurouWords, "草", "十郎")]);
        var sou = FindWord(soujuurouGrouped, "草");
        var juurou = FindWord(soujuurouGrouped, "十郎");
        var souWa = FindWord(soujuurouGrouped, "は");
        var souAccent = sou.PhrasePitch!.PhraseAccentPosition;
        Assert.InRange(souAccent, 0, 6);
        Assert.Equal(7, sou.PhrasePitch.PhraseMoraCount);
        Assert.Equal(souAccent, juurou.PhrasePitch!.PhraseAccentPosition);
        Assert.Equal(7, juurou.PhrasePitch.PhraseMoraCount);
        Assert.Equal(souAccent, souWa.PhrasePitch!.PhraseAccentPosition);
        Assert.Equal(7, souWa.PhrasePitch.PhraseMoraCount);
        var souPattern = PitchAccent.BuildPattern(souAccent, 7).ToArray();
        Assert.Equal(souPattern[..2], sou.PhrasePitch.HighMorae);
        Assert.Equal(souPattern[2..6], juurou.PhrasePitch.HighMorae);
        Assert.Equal(souPattern[6..7], souWa.PhrasePitch.HighMorae);
        Assert.False(sou.PhrasePitch.EndsHeibanPhrase);
        Assert.False(juurou.PhrasePitch.EndsHeibanPhrase);
        Assert.Equal(souAccent == 0, souWa.PhrasePitch.EndsHeibanPhrase);

        // Negative guard: case-particle phrase 本を読む must not merge across を.
        var honWoWords = pipeline.Analyze("本を読む。");
        var honWoGrouped = pipeline.ResolveWithLlmAnnotations(
            honWoWords,
            new Dictionary<(string SegmentId, int SpanIndex), (string Headword, string Reading)>(),
            [FindGroupHint(honWoWords, "本", "読む")]);
        Assert.Equal(3, FindWord(honWoGrouped, "本").PhrasePitch!.PhraseMoraCount);
        Assert.Equal(3, FindWord(honWoGrouped, "を").PhrasePitch!.PhraseMoraCount);
        Assert.Null(FindWord(honWoGrouped, "読む").PhrasePitch);
    }

    [RequiresAssetsFact(TestAssetRequirement.DictionaryPipeline)]
    [Trait("Category", "RequiresAssets")]
    public void Secondary_jmdict_readings_drive_candidates_kana_lookup_and_compound_guards_end_to_end()
    {
        using var pipeline = CreatePipeline();

        var ashitaCandidates = pipeline.GetCandidateReadings("明日。");
        Assert.Equal(["あした", "あす", "みょうにち"], ashitaCandidates["明日"]);

        var kinouCandidates = pipeline.GetCandidateReadings("昨日。");
        Assert.Equal(["きのう", "さくじつ"], kinouCandidates["昨日"]);

        var nihonCandidates = pipeline.GetCandidateReadings("日本。");
        Assert.Equal(["にほん", "にっぽん"], nihonCandidates["日本"]);

        var ichijiCandidates = pipeline.GetCandidateReadings("一時。");
        Assert.Contains("ひととき", ichijiCandidates["一時"]);
        Assert.Contains("いっとき", ichijiCandidates["一時"]);
        Assert.Contains("いちじ", ichijiCandidates["一時"]);

        var asuEntries = pipeline.FindByKana("あす");
        var asuEntry = Assert.Single(asuEntries, entry => entry.Headword == "明日");
        Assert.Equal("あす", asuEntry.Reading);
        Assert.Contains("あした", asuEntry.Readings);
        Assert.Contains("みょうにち", asuEntry.Readings);

        foreach (var (text, surface, expectedPitch) in new[]
        {
            ("あす。", "あす", 2),
            ("みょうにち。", "みょうにち", 1),
            ("にっぽん。", "にっぽん", 3),
        })
        {
            var word = FindWord(pipeline.Analyze(text), surface);
            Assert.NotNull(word.SpanPitch);
            Assert.Equal(SpanPitchSource.Dictionary, word.SpanPitch.Source);
            Assert.Equal(expectedPitch, word.SpanPitch.Positions[0]);
        }

        var kenWords = pipeline.Analyze("剣を抜く。");
        var kenWord = kenWords.FirstOrDefault(w => w.Surface == "剣を抜く");
        if (kenWord is not null)
            Assert.False(kenWord.HasOverriddenReading);

        var sonogoWords = pipeline.Analyze("その後。");
        var sonogoWord = sonogoWords.FirstOrDefault(w => w.Surface == "その後");
        if (sonogoWord is not null)
            Assert.False(sonogoWord.HasOverriddenReading);

        var sonotaWords = pipeline.Analyze("その他。");
        var sonotaWord = sonotaWords.FirstOrDefault(w => w.Surface == "その他");
        if (sonotaWord is not null)
            Assert.False(sonotaWord.HasOverriddenReading);
    }

    [RequiresAssetsFact(TestAssetRequirement.DictionaryPipeline | TestAssetRequirement.PitchAccentModel)]
    [Trait("Category", "RequiresAssets")]
    [Trait("AssetScope", "LocalTrainer")]
    public void Multi_token_partially_attachable_spans_resolve_cross_span_prosody_and_protect_llm_groups_end_to_end()
    {
        using var pipeline = CreatePipeline();
        Assert.True(pipeline.HasNeuralPredictor,
            "Expected neural pitch-accent fallback model. Run scripts/Prepare-PitchAccentModel.ps1.");

        // Reported screenshot sentence (local 0 ms preview).
        var screenshotLocal = pipeline.Analyze("なんて魔のルールが可決されつつある事を、青子たちはまだ知らない。");
        var kaketsu = FindWord(screenshotLocal, "可決");
        var saretsutsuaru = FindWord(screenshotLocal, "されつつある");
        Assert.NotNull(kaketsu.PhrasePitch);
        Assert.Equal(6, kaketsu.PhrasePitch!.PhraseAccentPosition);
        Assert.Equal(7, kaketsu.PhrasePitch.PhraseMoraCount);
        Assert.Equal([false, true, true], kaketsu.PhrasePitch.HighMorae);
        Assert.False(kaketsu.PhrasePitch.EndsHeibanPhrase);
        Assert.Null(saretsutsuaru.PhrasePitch);
        Assert.Collection(saretsutsuaru.PhraseSegments,
            sa =>
            {
                Assert.Equal("さ", sa.Surface);
                Assert.Equal([true], sa.Pitch!.HighMorae);
                Assert.Equal(6, sa.Pitch.PhraseAccentPosition);
            },
            re =>
            {
                Assert.Equal("れ", re.Surface);
                Assert.Equal([true], re.Pitch!.HighMorae);
                Assert.Equal(6, re.Pitch.PhraseAccentPosition);
            },
            tsutsu =>
            {
                Assert.Equal("つつ", tsutsu.Surface);
                Assert.Equal([true, false], tsutsu.Pitch!.HighMorae);
                Assert.Equal(6, tsutsu.Pitch.PhraseAccentPosition);
            },
            aru =>
            {
                Assert.Equal("ある", aru.Surface);
                Assert.Equal([true, false], aru.Pitch!.HighMorae);
                Assert.Equal(1, aru.Pitch.PhraseAccentPosition);
            });

        // Passing LLM group hints [可決, されつつある] + [青, 子たち] must protect 可決+されつつ | ある
        // while still unifying 青子たちは into a single 6-mora accentual phrase.
        var screenshotAfterLlm = pipeline.ResolveWithLlmAnnotations(
            screenshotLocal,
            new Dictionary<(string SegmentId, int SpanIndex), (string Headword, string Reading)>(),
            [
                FindGroupHint(screenshotLocal, "可決", "されつつある"),
                FindGroupHint(screenshotLocal, "青", "子たち"),
            ]);
        var kaketsuAfter = FindWord(screenshotAfterLlm, "可決");
        var saretsutsuaruAfter = FindWord(screenshotAfterLlm, "されつつある");
        Assert.Equal(6, kaketsuAfter.PhrasePitch!.PhraseAccentPosition);
        Assert.Equal(7, kaketsuAfter.PhrasePitch.PhraseMoraCount);
        Assert.Equal([false, true, true], kaketsuAfter.PhrasePitch.HighMorae);
        Assert.Collection(saretsutsuaruAfter.PhraseSegments,
            sa => Assert.Equal([true], sa.Pitch!.HighMorae),
            re => Assert.Equal([true], re.Pitch!.HighMorae),
            tsutsu => Assert.Equal([true, false], tsutsu.Pitch!.HighMorae),
            aru =>
            {
                Assert.Equal(1, aru.Pitch!.PhraseAccentPosition);
                Assert.Equal([true, false], aru.Pitch.HighMorae);
            });
        var aoAfter = FindWord(screenshotAfterLlm, "青");
        var kotachiAfter = FindWord(screenshotAfterLlm, "子たち");
        var waAfter = FindWord(screenshotAfterLlm, "は");
        Assert.Equal(6, aoAfter.PhrasePitch!.PhraseMoraCount);
        Assert.Equal(aoAfter.PhrasePitch.PhraseAccentPosition, kotachiAfter.PhrasePitch!.PhraseAccentPosition);
        Assert.Equal(aoAfter.PhrasePitch.PhraseAccentPosition, waAfter.PhrasePitch!.PhraseAccentPosition);

        // 計画が実行されつつある。 -> 実行 + されつつ [7], ある [1].
        var jikkou = pipeline.Analyze("計画が実行されつつある。");
        Assert.Equal(7, FindWord(jikkou, "実行").PhrasePitch!.PhraseAccentPosition);
        Assert.Collection(FindWord(jikkou, "されつつある").PhraseSegments,
            sa => Assert.Equal([true], sa.Pitch!.HighMorae),
            re => Assert.Equal([true], re.Pitch!.HighMorae),
            tsutsu => Assert.Equal([true, false], tsutsu.Pitch!.HighMorae),
            aru => Assert.Equal(1, aru.Pitch!.PhraseAccentPosition));

        // 事件が減少しつつある。 -> 減少 + しつつ [6], ある [1].
        var genshou = pipeline.Analyze("事件が減少しつつある。");
        Assert.Equal(6, FindWord(genshou, "減少").PhrasePitch!.PhraseAccentPosition);
        Assert.Collection(FindWord(genshou, "しつつある").PhraseSegments,
            shi => Assert.Equal([true], shi.Pitch!.HighMorae),
            tsutsu => Assert.Equal([true, false], tsutsu.Pitch!.HighMorae),
            aru => Assert.Equal(1, aru.Pitch!.PhraseAccentPosition));

        // 状況が変化しつつある。 -> verbalHostAccent (1) wins over F4@1; ある stays [1].
        var henka = pipeline.Analyze("状況が変化しつつある。");
        Assert.Equal(1, FindWord(henka, "変化").PhrasePitch!.PhraseAccentPosition);
        Assert.Collection(FindWord(henka, "しつつある").PhraseSegments,
            shi => Assert.Equal([false], shi.Pitch!.HighMorae),
            tsutsu => Assert.Equal([false, false], tsutsu.Pitch!.HighMorae),
            aru => Assert.Equal(1, aru.Pitch!.PhraseAccentPosition));

        // 消えつつある。 / 変わりつつある。 / 忘れられつつある。
        var kie = pipeline.Analyze("消えつつある。");
        Assert.Equal(3, FindWord(kie, "消え").PhrasePitch!.PhraseAccentPosition);
        Assert.Collection(FindWord(kie, "つつある").PhraseSegments,
            tsutsu => Assert.Equal([true, false], tsutsu.Pitch!.HighMorae),
            aru => Assert.Equal(1, aru.Pitch!.PhraseAccentPosition));

        var kawari = pipeline.Analyze("変わりつつある。");
        Assert.Equal(4, FindWord(kawari, "変わり").PhrasePitch!.PhraseAccentPosition);
        Assert.Collection(FindWord(kawari, "つつある").PhraseSegments,
            tsutsu => Assert.Equal([true, false], tsutsu.Pitch!.HighMorae),
            aru => Assert.Equal(1, aru.Pitch!.PhraseAccentPosition));

        var wasurerare = pipeline.Analyze("忘れられつつある。");
        Assert.Equal(6, FindWord(wasurerare, "忘れられ").PhrasePitch!.PhraseAccentPosition);
        Assert.Collection(FindWord(wasurerare, "つつある").PhraseSegments,
            tsutsu => Assert.Equal([true, false], tsutsu.Pitch!.HighMorae),
            aru => Assert.Equal(1, aru.Pitch!.PhraseAccentPosition));

        // 行くしかない。 / 説明するしかない。
        var iku = pipeline.Analyze("行くしかない。");
        Assert.Equal(2, FindWord(iku, "行く").PhrasePitch!.PhraseAccentPosition);
        Assert.Collection(FindWord(iku, "しかない").PhraseSegments,
            shika => Assert.Equal([false, false], shika.Pitch!.HighMorae),
            nai => Assert.Equal(1, nai.Pitch!.PhraseAccentPosition));

        var setsumei = pipeline.Analyze("説明するしかない。");
        Assert.Equal(6, FindWord(setsumei, "説明").PhrasePitch!.PhraseAccentPosition);
        Assert.Equal(6, FindWord(setsumei, "する").PhrasePitch!.PhraseAccentPosition);
        Assert.Collection(FindWord(setsumei, "しかない").PhraseSegments,
            shika => Assert.Equal([false, false], shika.Pitch!.HighMorae),
            nai => Assert.Equal(1, nai.Pitch!.PhraseAccentPosition));

        // 仕事をしている。 (dual-edge cross-span attachment across をして).
        var shigoto = pipeline.Analyze("仕事をしている。");
        Assert.Equal(0, FindWord(shigoto, "仕事").PhrasePitch!.PhraseAccentPosition);
        Assert.Collection(FindWord(shigoto, "をして").PhraseSegments,
            wo =>
            {
                Assert.Equal(0, wo.Pitch!.PhraseAccentPosition);
                Assert.Equal([true], wo.Pitch.HighMorae);
                Assert.True(wo.Pitch.EndsHeibanPhrase);
            },
            shi => Assert.Equal([false], shi.Pitch!.HighMorae),
            te => Assert.Equal([true], te.Pitch!.HighMorae));
        Assert.Equal(0, FindWord(shigoto, "いる").PhrasePitch!.PhraseAccentPosition);
        Assert.True(FindWord(shigoto, "いる").PhrasePitch!.EndsHeibanPhrase);

        // Split-span 可決されつつあった。 (both local and with LLM group hint [可決, され, つつ, あった]).
        var attaLocal = pipeline.Analyze("可決されつつあった。");
        Assert.Equal(6, FindWord(attaLocal, "可決").PhrasePitch!.PhraseAccentPosition);
        Assert.Equal(7, FindWord(attaLocal, "可決").PhrasePitch!.PhraseMoraCount);
        Assert.Equal(6, FindWord(attaLocal, "され").PhrasePitch!.PhraseAccentPosition);
        Assert.Equal(6, FindWord(attaLocal, "つつ").PhrasePitch!.PhraseAccentPosition);
        Assert.Null(FindWord(attaLocal, "あった").PhrasePitch);
        Assert.Equal(1, FindWord(attaLocal, "あった").SpanPitch!.Positions[0]);

        var attaAfterLlm = pipeline.ResolveWithLlmAnnotations(
            attaLocal,
            new Dictionary<(string SegmentId, int SpanIndex), (string Headword, string Reading)>(),
            [FindGroupHint(attaLocal, "可決", "あった")]);
        Assert.Equal(6, FindWord(attaAfterLlm, "可決").PhrasePitch!.PhraseAccentPosition);
        Assert.Equal(7, FindWord(attaAfterLlm, "可決").PhrasePitch!.PhraseMoraCount);
        Assert.Equal(6, FindWord(attaAfterLlm, "され").PhrasePitch!.PhraseAccentPosition);
        Assert.Equal(6, FindWord(attaAfterLlm, "つつ").PhrasePitch!.PhraseAccentPosition);
        Assert.Null(FindWord(attaAfterLlm, "あった").PhrasePitch);
        Assert.Equal(1, FindWord(attaAfterLlm, "あった").SpanPitch!.Positions[0]);
    }

    [RequiresAssetsFact(TestAssetRequirement.DictionaryPipeline | TestAssetRequirement.PitchAccentModel)]
    [Trait("Category", "RequiresAssets")]
    public void Neural_boundary_gated_c1_c2_nominal_merges_hold_end_to_end()
    {
        using var pipeline = CreatePipeline();
        Assert.True(pipeline.HasNeuralPredictor, "Expected bundled ONNX pitch-accent model to be available.");

        // 五時以後は出入り禁止だ。 -> 五時+以後+は [3] LHHLL (preserving lexical SpanPitch [1] on 五時 and 以後); 出入り+禁止+だ [4].
        var ban = pipeline.Analyze("五時以後は出入り禁止だ。");
        var banGoji = FindWord(ban, "五時");
        var banIgo = FindWord(ban, "以後");
        var banWa = FindWord(ban, "は");
        Assert.Equal([1], banGoji.SpanPitch!.Positions);
        Assert.Equal([1], banIgo.SpanPitch!.Positions);
        Assert.Equal(3, banGoji.PhrasePitch!.PhraseAccentPosition);
        Assert.Equal(5, banGoji.PhrasePitch!.PhraseMoraCount);
        Assert.Equal([false, true], banGoji.PhrasePitch!.HighMorae);
        Assert.Equal([true, false], banIgo.PhrasePitch!.HighMorae);
        Assert.Equal([false], banWa.PhrasePitch!.HighMorae);

        var banKinshi = FindWord(ban, "出入り禁止");
        Assert.Equal(4, banKinshi.PhrasePitch!.PhraseAccentPosition);

        // Fullwidth and ASCII digit variants: ５時以後は忙しい。 / 5時以後は忙しい。
        foreach (var variant in new[] { ("５時以後は忙しい。", "５時"), ("5時以後は忙しい。", "5時") })
        {
            var words = pipeline.Analyze(variant.Item1);
            var time = FindWord(words, variant.Item2);
            var igo = FindWord(words, "以後");
            var wa = FindWord(words, "は");
            Assert.Equal(3, time.PhrasePitch!.PhraseAccentPosition);
            Assert.Equal(5, time.PhrasePitch!.PhraseMoraCount);
            Assert.Equal([false, true], time.PhrasePitch!.HighMorae);
            Assert.Equal([true, false], igo.PhrasePitch!.HighMorae);
            Assert.Equal([false], wa.PhrasePitch!.HighMorae);
        }

        // Additional positive C1 nominal merges.
        var ikou = pipeline.Analyze("五時以降。");
        Assert.Equal(3, FindWord(ikou, "五時").PhrasePitch!.PhraseAccentPosition);
        Assert.Equal(3, FindWord(ikou, "以降").PhrasePitch!.PhraseAccentPosition);

        var igoNi = pipeline.Analyze("五時以後に会おう。");
        Assert.Equal(3, FindWord(igoNi, "五時").PhrasePitch!.PhraseAccentPosition);
        Assert.Equal(5, FindWord(igoNi, "五時").PhrasePitch!.PhraseMoraCount);

        var sanjiIzen = pipeline.Analyze("三時以前に戻ってきて。");
        Assert.Equal(4, FindWord(sanjiIzen, "三時").PhrasePitch!.PhraseAccentPosition);
        Assert.Equal(4, FindWord(sanjiIzen, "以前").PhrasePitch!.PhraseAccentPosition);

        var gojihan = pipeline.Analyze("五時半に起きる。");
        Assert.Equal(3, FindWord(gojihan, "五時").PhrasePitch!.PhraseAccentPosition);
        Assert.Equal(3, FindWord(gojihan, "半").PhrasePitch!.PhraseAccentPosition);

        var gojimae = pipeline.Analyze("五時前に着いた。");
        Assert.Equal(3, FindWord(gojimae, "五時").PhrasePitch!.PhraseAccentPosition);
        Assert.Equal(3, FindWord(gojimae, "前").PhrasePitch!.PhraseAccentPosition);

        var koreIjou = pipeline.Analyze("これ以上食べられない。");
        var koreIjouWord = FindWord(koreIjou, "これ以上");
        Assert.Equal([3], koreIjouWord.SpanPitch!.Positions);

        var tsuyumae = pipeline.Analyze("梅雨前の空。");
        Assert.Equal(3, FindWord(tsuyumae, "梅雨").PhrasePitch!.PhraseAccentPosition);
        Assert.Equal(3, FindWord(tsuyumae, "前").PhrasePitch!.PhraseAccentPosition);

        // 午後 stays separate from 五時+以後+は ([3] LHHLL).
        var gogo = pipeline.Analyze("午後五時以後は忙しい。");
        Assert.Null(FindWord(gogo, "午後").PhrasePitch);
        Assert.Equal(3, FindWord(gogo, "五時").PhrasePitch!.PhraseAccentPosition);
        Assert.Equal(5, FindWord(gogo, "五時").PhrasePitch!.PhraseMoraCount);
        Assert.Equal([false, true], FindWord(gogo, "五時").PhrasePitch!.HighMorae);
        Assert.Equal([true, false], FindWord(gogo, "以後").PhrasePitch!.HighMorae);
        Assert.Equal([false], FindWord(gogo, "は").PhrasePitch!.HighMorae);

        // Negative non-merges: punctuation gap, separate temporal/nominal words, and standalone usages.
        var punctuated = pipeline.Analyze("五時、以後は忙しい。");
        Assert.Null(FindWord(punctuated, "五時").PhrasePitch);
        Assert.Equal(1, FindWord(punctuated, "以後").PhrasePitch!.PhraseAccentPosition);
        Assert.Equal(3, FindWord(punctuated, "以後").PhrasePitch!.PhraseMoraCount);

        var kinou = pipeline.Analyze("昨日学校で会った。");
        Assert.Null(FindWord(kinou, "昨日").PhrasePitch);
        Assert.Equal(0, FindWord(kinou, "学校").PhrasePitch!.PhraseAccentPosition);

        var kyou = pipeline.Analyze("今日五時に会おう。");
        Assert.Null(FindWord(kyou, "今日").PhrasePitch);
        Assert.Equal(1, FindWord(kyou, "五時").PhrasePitch!.PhraseAccentPosition);

        var showa = pipeline.Analyze("昭和初期以前は田であった。");
        Assert.Equal(1, FindWord(showa, "以前").PhrasePitch!.PhraseAccentPosition);
        Assert.Equal(4, FindWord(showa, "以前").PhrasePitch!.PhraseMoraCount);

        var standaloneIjou = pipeline.Analyze("以上です。");
        Assert.Equal(1, FindWord(standaloneIjou, "以上").PhrasePitch!.PhraseAccentPosition);

        var standaloneIzen = pipeline.Analyze("以前はそうだった。");
        Assert.Equal(1, FindWord(standaloneIzen, "以前").PhrasePitch!.PhraseAccentPosition);
    }

    private static ProsodyPhraseGroupHint FindGroupHint(IReadOnlyList<GroupedWord> words, string startSurface, string endSurface)
    {
        var start = FindWord(words, startSurface);
        var end = words.FirstOrDefault(word =>
            string.Equals(word.SegmentId, start.SegmentId, StringComparison.Ordinal)
            && word.SegmentSpanIndex > start.SegmentSpanIndex
            && word.Surface == endSurface);
        Assert.True(end is not null,
            $"Expected grouped range '{startSurface}'..'{endSurface}', actual spans: [{string.Join(", ", words.Select(w => $"{w.Surface}({Kana.ToHiragana(w.Reading)})@{w.SegmentId}:{w.SegmentSpanIndex}"))}]");
        return new ProsodyPhraseGroupHint(start.SegmentId!, start.SegmentSpanIndex!.Value, end!.SegmentSpanIndex!.Value);
    }

    private static GroupedWord FindWord(IReadOnlyList<GroupedWord> words, string surface)
    {
        var match = words.FirstOrDefault(word => word.Surface == surface);
        Assert.True(match is not null,
            $"Expected grouped word '{surface}', actual spans: [{string.Join(", ", words.Select(w => $"{w.Surface}({Kana.ToHiragana(w.Reading)})"))}]");
        return match!;
    }

    private static LocalPitchPipeline CreatePipeline()
    {
        var unidic = TestAssetLocator.TryResolveUniDic();
        var jmdict = TestAssetLocator.TryResolveDictionaryAsset("jmdict.db");
        var pitchDb = TestAssetLocator.TryResolveDictionaryAsset("pitch-accent.db");
        Assert.True(unidic is not null && jmdict is not null && pitchDb is not null,
            $"Missing dictionary pipeline assets (UniDic={unidic ?? "<missing>"}, jmdict={jmdict ?? "<missing>"}, pitch-accent={pitchDb ?? "<missing>"}).");

        return new LocalPitchPipeline(unidic!, jmdict!, pitchDb!);
    }

    private sealed class LocalPitchPipeline : IDisposable
    {
        private readonly UniDicTokenizer _tokenizer;
        private readonly JmdictSqliteRepository _jmdictRepository;
        private readonly SentenceTokenBuilder _sentenceTokenBuilder;
        private readonly WordGroupingService _grouping;
        private readonly SpanPitchResolver _spanPitchResolver;
        private readonly WordPitchResolver _wordPitchResolver;
        private readonly OnnxPitchAccentPredictor _neuralPredictor;

        public bool HasNeuralPredictor => _neuralPredictor.IsAvailable;

        public LocalPitchPipeline(string unidicDir, string jmdictDbPath, string pitchDbPath)
        {
            var logger = new NullLogger();
            _tokenizer = new UniDicTokenizer(logger, unidicDir);
            _jmdictRepository = new JmdictSqliteRepository(jmdictDbPath, logger);
            var jmdict = new JmdictLookupService(_jmdictRepository);
            var spanResolver = new TokenBoundarySpanResolver(jmdict);
            _sentenceTokenBuilder = new SentenceTokenBuilder(_tokenizer, spanResolver);
            _grouping = new WordGroupingService(_tokenizer, new SentenceSegmenter(), spanResolver);
            var pitchDictionary = new PitchAccentSqliteRepository(pitchDbPath, logger);
            _spanPitchResolver = new SpanPitchResolver(pitchDictionary);
            _neuralPredictor = OnnxPitchAccentPredictor.CreateOrDisabled(logger, TryResolvePitchModelDir());
            _wordPitchResolver = new WordPitchResolver(pitchDictionary, _tokenizer, _neuralPredictor);
        }

        public IReadOnlyList<DictionaryEntry> FindByKana(string kana) => _jmdictRepository.FindByKana(kana);

        public IReadOnlyDictionary<string, IReadOnlyList<string>> GetCandidateReadings(string text)
        {
            var line = new OcrLine(text.Select((ch, i) =>
                new OcrWord(ch.ToString(), new ScreenRect(i * 20, 0, 20, 30))).ToArray());
            var built = _sentenceTokenBuilder.Build([line], new SentenceSegment([0]));
            return built.LocalSpans.ToDictionary(span => span.Surface, span => span.CandidateReadings, StringComparer.Ordinal);
        }

        public IReadOnlyList<GroupedWord> Analyze(string text)
        {
            var line = new OcrLine(text.Select((ch, i) =>
                new OcrWord(ch.ToString(), new ScreenRect(i * 20, 0, 20, 30))).ToArray());
            var words = _grouping.Group([line]).ToArray();
            ApplyPitch(words);
            return words;
        }

        public void ResolvePitch(ref GroupedWord word)
        {
            var array = new[] { word };
            ApplyPitch(array);
            word = array[0];
        }

        public IReadOnlyList<GroupedWord> ResolveWithLlmAnnotations(
            IReadOnlyList<GroupedWord> words,
            IReadOnlyDictionary<(string SegmentId, int SpanIndex), (string Headword, string Reading)> overrides,
            IReadOnlyList<ProsodyPhraseGroupHint> phraseGroups)
            => _wordPitchResolver.ResolveWithReadingOverrides(words, overrides, phraseGroups);

        public SpanPitch? ResolveAsSingleGroupedSpan(string phrase)
        {
            var tokens = _tokenizer.Tokenize(phrase);
            Assert.NotEmpty(tokens);
            var word = new GroupedWord(
                new LookupSpan(tokens, string.Concat(tokens.Select(t => t.Surface)), []),
                new ScreenRect(0, 0, Math.Max(1, phrase.Length) * 20, 30));
            return _spanPitchResolver.Resolve([word])[0];
        }

        private void ApplyPitch(GroupedWord[] words)
        {
            var resolved = _wordPitchResolver.Resolve(words);
            for (var i = 0; i < words.Length; i++)
                words[i] = resolved[i];
        }

        public void Dispose()
        {
            _neuralPredictor.Dispose();
            _tokenizer.Dispose();
        }
    }

    private static string? TryResolvePitchModelDir()
    {
        var besideAssembly = Path.Combine(AppContext.BaseDirectory, "Models", "pitch-accent");
        if (File.Exists(Path.Combine(besideAssembly, "pitch-accent.onnx")))
            return besideAssembly;

        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "src", "KotobaSenpai.Platform.Windows", "Models", "pitch-accent");
            if (File.Exists(Path.Combine(candidate, "pitch-accent.onnx")))
                return candidate;
        }
        return null;
    }

    private sealed class NullLogger : ILogger
    {
        public void Log(LogLevel level, Exception? exception, string message, params object[] args) { }
    }
}
