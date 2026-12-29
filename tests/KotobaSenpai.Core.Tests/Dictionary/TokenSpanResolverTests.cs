using KotobaSenpai.Core.WordGrouping;
using KotobaSenpai.Core.Dictionary;
using KotobaSenpai.Core.Tokenization;
using KotobaSenpai.Core.Geometry;

namespace KotobaSenpai.Core.Tests.Dictionary;

public sealed class TokenSpanResolverTests
{
    [Fact]
    public void Resolves_longest_surface_without_crossing_token_boundaries()
    {
        var lookup = new FakeLookup(
            Entry("で"), Entry("も"), Entry("でも"), Entry("ちゃんと"), Entry("もち"));
        var resolver = new TokenBoundarySpanResolver(lookup);

        var spans = resolver.Resolve([
            Token("で", 0, "デ", pos1: "助詞"),
            Token("も", 1, "モ", pos1: "助詞"),
            Token("ちゃんと", 2, "チャント", pos1: "副詞"),
        ]);

        Assert.Equal(new[] { "でも", "ちゃんと" }, spans.Select(span => span.Surface));
        Assert.DoesNotContain(spans, span => span.Surface == "もち");
        Assert.DoesNotContain("もち", lookup.RequestedForms);
        Assert.Equal("でも", spans[0].LookupKey);
    }

    [Fact]
    public void Resolves_longest_surface_across_multiple_complete_tokens()
    {
        var resolver = new TokenBoundarySpanResolver(new FakeLookup(
            Entry("そ"), Entry("し"), Entry("たら"), Entry("そしたら")));

        var spans = resolver.Resolve([
            Token("そ", 0, "ソ", pos1: "副詞"),
            Token("し", 1, "シ", lemma: "為る", pos1: "動詞"),
            Token("たら", 2, "タラ", lemma: "た", pos1: "助動詞"),
        ]);

        var span = Assert.Single(spans);
        Assert.Equal("そしたら", span.Surface);
        Assert.Equal("そしたら", span.LookupKey);
    }

    [Fact]
    public void Extends_inflected_adjective_through_auxiliary_and_uses_base_lemma()
    {
        var resolver = new TokenBoundarySpanResolver(new FakeLookup(Entry("無い")));

        var spans = resolver.Resolve([
            Token("なかっ", 0, "ナカッ", lemma: "無い", pos1: "形容詞"),
            Token("た", 3, "タ", lemma: "た", pos1: "助動詞"),
        ]);

        var span = Assert.Single(spans);
        Assert.Equal("なかった", span.Surface);
        Assert.Equal("無い", span.LookupKey);
        Assert.Single(span.Entries);
    }

    [Fact]
    public void Extends_inflected_verb_through_auxiliary()
    {
        var resolver = new TokenBoundarySpanResolver(new FakeLookup(Entry("考える")));

        var spans = resolver.Resolve([
            Token("考え", 0, "カンガエ", lemma: "考える", pos1: "動詞"),
            Token("てる", 2, "テル", lemma: "てる", pos1: "助動詞"),
        ]);

        var span = Assert.Single(spans);
        Assert.Equal("考えてる", span.Surface);
        Assert.Equal("考える", span.LookupKey);
    }

    [Fact]
    public void Prefers_unidic_lemma_over_homographic_surface_for_an_inflection_chain()
    {
        var resolver = new TokenBoundarySpanResolver(new FakeLookup(
            Entry("した"), Entry("為る")));

        var spans = resolver.Resolve([
            Token("し", 0, "シ", lemma: "為る", pos1: "動詞"),
            Token("た", 1, "タ", lemma: "た", pos1: "助動詞"),
        ]);

        var span = Assert.Single(spans);
        Assert.Equal("した", span.Surface);
        Assert.Equal("為る", span.LookupKey);
        Assert.Equal("為る", Assert.Single(span.Entries).Headword);
    }

    [Fact]
    public void Punctuation_is_a_hard_boundary_and_unmatched_tokens_are_retained()
    {
        var resolver = new TokenBoundarySpanResolver(new FakeLookup(Entry("でも"), Entry("ちゃんと")));

        var spans = resolver.Resolve([
            Token("で", 0, "デ", pos1: "助詞"),
            Token("も", 1, "モ", pos1: "助詞"),
            Token("、", 2, "、", lemma: "、", pos1: "補助記号", pos2: "読点"),
            Token("未知", 3, "ミチ", lemma: "未知", pos1: "名詞"),
        ]);

        Assert.Equal(new[] { "でも", "未知" }, spans.Select(span => span.Surface));
        Assert.Empty(spans[1].Entries);
    }

    [Fact]
    public void Does_not_match_a_dictionary_form_across_punctuation()
    {
        var resolver = new TokenBoundarySpanResolver(new FakeLookup(
            Entry("で"), Entry("も"), Entry("でも")));

        var spans = resolver.Resolve([
            Token("で", 0, "デ", pos1: "助詞"),
            Token("、", 1, "、", lemma: "、", pos1: "補助記号", pos2: "読点"),
            Token("も", 2, "モ", pos1: "助詞"),
        ]);

        Assert.Equal(new[] { "で", "も" }, spans.Select(span => span.Surface));
    }

    [Fact]
    public void Does_not_match_a_dictionary_form_across_an_offset_gap()
    {
        var resolver = new TokenBoundarySpanResolver(new FakeLookup(
            Entry("も"), Entry("ちゃんと"), Entry("もちゃんと")));

        var spans = resolver.Resolve([
            Token("も", 0, "モ", pos1: "助詞"),
            Token("ちゃんと", 2, "チャント", pos1: "副詞"),
        ]);

        Assert.Equal(new[] { "も", "ちゃんと" }, spans.Select(span => span.Surface));
    }

    [Fact]
    public void Resolves_all_segments_with_one_batch_lookup()
    {
        var lookup = new FakeLookup(Entry("でも"), Entry("そしたら")) { MaxCalls = 1 };
        var resolver = new TokenBoundarySpanResolver(lookup);

        var spans = resolver.Resolve([
            Token("で", 0, "デ", pos1: "助詞"),
            Token("も", 1, "モ", pos1: "助詞"),
            Token("。", 2, "。"),
            Token("そ", 3, "ソ", pos1: "副詞"),
            Token("し", 4, "シ", lemma: "為る", pos1: "動詞"),
            Token("たら", 5, "タラ", lemma: "た", pos1: "助動詞"),
        ]);

        Assert.Equal(new[] { "でも", "そしたら" }, spans.Select(span => span.Surface));
    }

    [Fact]
    public void Lookup_span_preserves_source_tokens_and_derived_offsets()
    {
        var first = Token("で", 4, "デ");
        var second = Token("も", 5, "モ");
        var entries = new[]
        {
            new DictionaryEntry("でも", "でも", [
                new DictionarySense(["接続詞"], ["but"])
            ])
        };

        var span = new LookupSpan([first, second], "でも", entries);

        Assert.Equal("でも", span.Surface);
        Assert.Equal("デモ", span.Reading);
        Assert.Equal("でも", span.LookupKey);
        Assert.Equal(4, span.StartOffset);
        Assert.Equal(6, span.EndOffset);
        Assert.Equal(new[] { first, second }, span.Tokens);
        Assert.Same(entries[0], Assert.Single(span.Entries));
    }

    [Fact]
    public void Grouped_word_exposes_the_resolved_span_entries()
    {
        var token = Token("でも", 0, "デモ");
        var entry = new DictionaryEntry("でも", "でも", []);
        var word = new GroupedWord(
            new LookupSpan([token], "でも", [entry]),
            new ScreenRect(10, 20, 30, 12));

        Assert.Equal("でも", word.Surface);
        Assert.Equal("でも", word.LookupKey);
        Assert.Same(entry, Assert.Single(word.Entries));
        Assert.True(word.HasResolvedLookup);
        Assert.Equal(new ScreenRect(10, 20, 30, 12), word.Bounds);
    }

    [Fact]
    public void Legacy_grouped_words_keep_original_value_equality()
    {
        var token = Token("でも", 0, "デモ");
        var bounds = new ScreenRect(10, 20, 30, 12);

        Assert.Equal(new GroupedWord(token, bounds), new GroupedWord(token, bounds));
        Assert.False(new GroupedWord(token, bounds).HasResolvedLookup);
    }

    [Theory]
    [InlineData("1", "週間", "一週間", "いっしゅうかん")]
    [InlineData("１", "週間", "一週間", "いっしゅうかん")]
    [InlineData("21", "週間", "二十一週間", "にじゅういっしゅうかん")]
    public void NormalizesNumericLookupWithoutChangingTheSurface(string number, string counter, string key, string reading)
    {
        var lookup = new FakeLookup(new DictionaryEntry(key, reading, [])) { MaxCalls = 1 };
        var resolver = new TokenBoundarySpanResolver(lookup);
        var span = Assert.Single(resolver.Resolve([Token(number, 0, ""), Token(counter, number.Length, "シュウカン")]));
        Assert.Equal(number + counter, span.Surface);
        Assert.Equal(key, span.LookupKey);
        Assert.Equal(reading, span.Reading);
        Assert.Contains(key, lookup.RequestedForms);
    }

    [Theory]
    [InlineData("三", "週間", "さんしゅうかん")]
    [InlineData("六", "ヶ月", "ろっかげつ")]
    [InlineData("3", "ヶ月", "さんかげつ")]
    [InlineData("４", "時間", "よじかん")]
    [InlineData("十九", "時間", "じゅうくじかん")]
    [InlineData("四", "年生", "よねんせい")]
    [InlineData("火", "曜日", "かようび")]
    [InlineData("何", "曜日", "なんようび")]
    public void GroupsWhitelistedCountersWithoutDictionaryEntries(string prefix, string counter, string reading)
    {
        var resolver = new TokenBoundarySpanResolver(new FakeLookup(Entry(counter)));
        var span = Assert.Single(resolver.Resolve([Token(prefix, 0, ""), Token(counter, prefix.Length, "")]));
        Assert.Equal(prefix + counter, span.Surface);
        Assert.Equal(reading, span.Reading);
        Assert.Empty(span.Entries);
        Assert.True(span.HasOverriddenReading);
    }

    [Theory]
    [InlineData("百", "一", "度", "いちど")]
    [InlineData("三十", "八", "度", "はちど")]
    [InlineData("一", "十", "分", "じゅうぶん")]
    public void MatchesExactDictionaryCompoundsAtNumericContinuations(
        string prefix, string start, string end, string reading)
    {
        var key = start + end;
        var entry = new DictionaryEntry(key, reading, []);
        var lookup = new FakeLookup(entry);
        var resolver = new TokenBoundarySpanResolver(lookup);

        var spans = resolver.Resolve([Token(prefix, 0, ""), Token(start, prefix.Length, ""),
            Token(end, prefix.Length + start.Length, "")]);

        Assert.Contains(key, lookup.RequestedForms);
        Assert.Equal(new[] { prefix, key }, spans.Select(span => span.Surface));
        Assert.Same(entry, Assert.Single(spans[1].Entries));
        Assert.Equal(reading, spans[1].Reading);
    }

    [Fact]
    public void DoesNotNormalizeACompoundStartingAtTheFractionalPart()
    {
        var lookup = new FakeLookup(new DictionaryEntry("五週間", "ごしゅうかん", []));
        var resolver = new TokenBoundarySpanResolver(lookup);

        var spans = resolver.Resolve([Token("1", 0, ""), Token(".", 1, ""),
            Token("5", 2, ""), Token("週間", 3, "")]);

        Assert.DoesNotContain("五週間", lookup.RequestedForms);
        Assert.Equal(new[] { "1", "5", "週間" }, spans.Select(span => span.Surface));
    }

    [Fact]
    public void DoesNotMergeUnsupportedNumbersOrAcrossBoundaries()
    {
        var resolver = new TokenBoundarySpanResolver(new FakeLookup());
        Assert.Equal(2, resolver.Resolve([Token("三", 0, ""), Token("軒", 1, "")]).Count);
        Assert.Equal(2, resolver.Resolve([Token("10000", 0, ""), Token("週間", 5, "")]).Count);
        Assert.Equal(2, resolver.Resolve([Token("0", 0, ""), Token("週間", 1, "")]).Count);
        Assert.Equal(3, resolver.Resolve([Token("1000", 0, ""), Token("1", 4, ""), Token("週間", 5, "")]).Count);
        Assert.Equal(3, resolver.Resolve([Token("万", 0, ""), Token("三", 1, ""), Token("週間", 2, "")]).Count);
        Assert.Equal(3, resolver.Resolve([Token("1", 0, ""), Token(".", 1, ""), Token("5", 2, ""), Token("週間", 3, "")]).Count);
        Assert.Equal(2, resolver.Resolve([Token("三", 0, ""), Token("週間", 2, "")]).Count);
    }

    [Fact]
    public void MergesHundredsAndMultiTokenKanjiNumeralsWithWhitelistedCounters()
    {
        var resolver = new TokenBoundarySpanResolver(new FakeLookup());

        var arabic = Assert.Single(resolver.Resolve([Token("100", 0, ""), Token("週間", 3, "")]));
        Assert.Equal("100週間", arabic.Surface);
        Assert.Equal("ひゃくしゅうかん", arabic.Reading);

        var kanji = Assert.Single(resolver.Resolve([Token("百", 0, ""), Token("三", 1, ""), Token("週間", 2, "")]));
        Assert.Equal("百三週間", kanji.Surface);
        Assert.Equal("ひゃくさんしゅうかん", kanji.Reading);
    }

    [Theory]
    [InlineData("01")]
    [InlineData("０１")]
    [InlineData("0１")]
    public void PreservesLeadingZerosWithoutInferringACounterReading(string number)
    {
        var lookup = new FakeLookup(new DictionaryEntry("一週間", "いっしゅうかん", []));
        var resolver = new TokenBoundarySpanResolver(lookup);

        var spans = resolver.Resolve([Token(number, 0, ""), Token("週間", number.Length, "シュウカン")]);

        Assert.Equal(new[] { number, "週間" }, spans.Select(span => span.Surface));
        Assert.DoesNotContain("一週間", lookup.RequestedForms);
    }

    [Fact]
    public void Does_not_end_compound_on_prefix_preventing_particle_plus_prefix_collision()
    {
        var lookup = new FakeLookup(Entry("と"), Entry("とお"), Entry("お米"));
        var resolver = new TokenBoundarySpanResolver(lookup);

        var spans = resolver.Resolve([
            Token("と", 0, "ト", pos1: "助詞", pos2: "格助詞"),
            Token("お", 1, "オ", pos1: "接頭辞"),
            Token("米", 2, "コメ", pos1: "名詞", pos2: "普通名詞"),
        ]);

        Assert.Equal(new[] { "と", "お米" }, spans.Select(span => span.Surface));
        Assert.DoesNotContain("とお", lookup.RequestedForms);
    }

    [Fact]
    public void Still_matches_compounds_spanning_multiple_leading_prefixes()
    {
        var lookup = new FakeLookup(Entry("ご無沙汰"));
        var resolver = new TokenBoundarySpanResolver(lookup);

        var spans = resolver.Resolve([
            Token("ご", 0, "ゴ", pos1: "接頭辞"),
            Token("無", 1, "ブ", pos1: "接頭辞"),
            Token("沙汰", 2, "サタ", pos1: "名詞"),
        ]);

        var span = Assert.Single(spans);
        Assert.Equal("ご無沙汰", span.Surface);
        Assert.Equal("ご無沙汰", span.LookupKey);
    }

    [Fact]
    public void Groups_renyoukei_verb_with_adjectival_suffix_and_auxiliaries_when_absent_from_dictionary()
    {
        var lookup = new FakeLookup(Entry("食べる"));
        var resolver = new TokenBoundarySpanResolver(lookup);

        var spans = resolver.Resolve([
            Token("食べ", 0, "タベ", lemma: "食べる", pos1: "動詞", pos2: "一般", cForm: "連用形-一般"),
            Token("やすかっ", 2, "ヤスカッ", lemma: "易い", orthBase: "やすい", pos1: "接尾辞", pos2: "形容詞的", cForm: "連用形-促音便"),
            Token("た", 6, "タ", lemma: "た", pos1: "助動詞"),
        ]);

        var span = Assert.Single(spans);
        Assert.Equal("食べやすかった", span.Surface);
        Assert.Equal("食べる", span.LookupKey);
        Assert.Equal(3, span.Tokens.Count);
    }

    [Fact]
    public void Prefers_dictionary_compound_over_verb_plus_adjectival_suffix_fallback()
    {
        var lookup = new FakeLookup(Entry("分かる"), new DictionaryEntry("分かりやすい", "わかりやすい", []));
        var resolver = new TokenBoundarySpanResolver(lookup);

        var exact = Assert.Single(resolver.Resolve([
            Token("分かり", 0, "ワカリ", lemma: "分かる", pos1: "動詞", pos2: "一般", cForm: "連用形-一般"),
            Token("やすい", 3, "ヤスイ", lemma: "易い", orthBase: "やすい", pos1: "接尾辞", pos2: "形容詞的", cForm: "終止形-一般"),
        ]));
        Assert.Equal("分かりやすい", exact.Surface);
        Assert.Equal("分かりやすい", exact.LookupKey);

        var inflected = Assert.Single(resolver.Resolve([
            Token("分かり", 0, "ワカリ", lemma: "分かる", pos1: "動詞", pos2: "一般", cForm: "連用形-一般"),
            Token("やすかっ", 3, "ヤスカッ", lemma: "易い", orthBase: "やすい", baseReading: "ヤスイ", pos1: "接尾辞", pos2: "形容詞的", cForm: "連用形-促音便"),
            Token("た", 7, "タ", lemma: "た", pos1: "助動詞"),
        ]));
        Assert.Equal("分かりやすかった", inflected.Surface);
        Assert.Equal("分かりやすい", inflected.LookupKey);
        Assert.Equal(3, inflected.Tokens.Count);
    }

    [Fact]
    public void Does_not_attach_adjectival_suffix_to_non_renyoukei_verb()
    {
        var lookup = new FakeLookup(Entry("食べる"));
        var resolver = new TokenBoundarySpanResolver(lookup);

        var spans = resolver.Resolve([
            Token("食べる", 0, "タベル", lemma: "食べる", pos1: "動詞", pos2: "一般", cForm: "終止形-一般"),
            Token("やすい", 3, "ヤスイ", lemma: "易い", orthBase: "やすい", pos1: "接尾辞", pos2: "形容詞的", cForm: "終止形-一般"),
        ]);

        Assert.Equal(new[] { "食べる", "やすい" }, spans.Select(span => span.Surface));
    }

    [Fact]
    public void Rejects_particle_closing_compounds_whose_reading_conflicts_with_the_kanji_stem()
    {
        var lookup = new FakeLookup(
            new DictionaryEntry("一時", "ひととき", []),
            new DictionaryEntry("一時", "いちじ", []),
            new DictionaryEntry("一時に", "いちどきに", []),
            new DictionaryEntry("今日", "きょう", []),
            new DictionaryEntry("今日は", "こんにちは", []),
            new DictionaryEntry("誰", "だれ", []),
            new DictionaryEntry("誰が", "たが", []),
            new DictionaryEntry("彼", "かれ", []),
            new DictionaryEntry("彼の", "あの", []),
            new DictionaryEntry("彼の", "かの", []));
        var resolver = new TokenBoundarySpanResolver(lookup);

        var timeSpans = resolver.Resolve([
            Token("一時", 0, "イチジ", pos1: "名詞", pos2: "普通名詞"),
            Token("に", 2, "ニ", pos1: "助詞", pos2: "格助詞"),
        ]);
        Assert.Equal(new[] { "一時", "に" }, timeSpans.Select(span => span.Surface));
        Assert.Equal("イチジ", timeSpans[0].Reading);
        Assert.False(timeSpans[0].HasOverriddenReading);

        var todaySpans = resolver.Resolve([
            Token("今日", 0, "キョウ", pos1: "名詞", pos2: "普通名詞"),
            Token("は", 2, "ハ", pos1: "助詞", pos2: "係助詞"),
        ]);
        Assert.Equal(new[] { "今日", "は" }, todaySpans.Select(span => span.Surface));
        Assert.Equal("キョウ", todaySpans[0].Reading);
        Assert.False(todaySpans[0].HasOverriddenReading);

        var whoSpans = resolver.Resolve([
            Token("誰", 0, "ダレ", pos1: "代名詞"),
            Token("が", 1, "ガ", pos1: "助詞", pos2: "格助詞"),
        ]);
        Assert.Equal(new[] { "誰", "が" }, whoSpans.Select(span => span.Surface));
        Assert.Equal("ダレ", whoSpans[0].Reading);
        Assert.False(whoSpans[0].HasOverriddenReading);

        var heSpans = resolver.Resolve([
            Token("彼", 0, "カレ", pos1: "代名詞"),
            Token("の", 1, "ノ", pos1: "助詞", pos2: "格助詞"),
        ]);
        Assert.Equal(new[] { "彼", "の" }, heSpans.Select(span => span.Surface));
        Assert.Equal("カレ", heSpans[0].Reading);
        Assert.False(heSpans[0].HasOverriddenReading);
    }

    [Fact]
    public void Rejects_particle_leading_pure_kana_collisions_while_preserving_particle_expressions()
    {
        var lookup = FakeLookup.ByForms(
            ("はいい", new DictionaryEntry("廃位", "はいい", [])),
            ("はいい", new DictionaryEntry("配意", "はいい", [])),
            ("でも", new DictionaryEntry("でも", "でも", [])),
            ("について", new DictionaryEntry("に就いて", "について", [])));
        var resolver = new TokenBoundarySpanResolver(lookup);

        var topicGood = resolver.Resolve([
            Token("は", 0, "ハ", pos1: "助詞", pos2: "係助詞"),
            Token("いい", 1, "イイ", pos1: "形容詞", pos2: "非自立可能"),
        ]);
        Assert.Equal(new[] { "は", "いい" }, topicGood.Select(span => span.Surface));

        var demo = Assert.Single(resolver.Resolve([
            Token("で", 0, "デ", pos1: "助詞", pos2: "格助詞"),
            Token("も", 1, "モ", pos1: "助詞", pos2: "係助詞"),
        ]));
        Assert.Equal("でも", demo.Surface);

        var nitsuite = Assert.Single(resolver.Resolve([
            Token("に", 0, "ニ", pos1: "助詞", pos2: "格助詞"),
            Token("ついて", 1, "ツイテ", pos1: "動詞", pos2: "一般"),
        ]));
        Assert.Equal("について", nitsuite.Surface);
    }

    [Fact]
    public void Keeps_source_reading_when_compound_dictionary_reading_conflicts_with_leading_hiragana()
    {
        var lookup = FakeLookup.ByForms(
            ("いい天気", new DictionaryEntry("良い天気", "よいてんき", [])));
        var resolver = new TokenBoundarySpanResolver(lookup);

        var span = Assert.Single(resolver.Resolve([
            Token("いい", 0, "イイ", pos1: "形容詞", pos2: "非自立可能"),
            Token("天気", 2, "テンキ", pos1: "名詞", pos2: "普通名詞"),
        ]));

        Assert.Equal("いい天気", span.Surface);
        Assert.Equal("イイテンキ", span.Reading);
        Assert.False(span.HasOverriddenReading);
    }

    [Fact]
    public void Preserves_particle_closing_compounds_when_dictionary_reading_matches_token_readings()
    {
        var lookup = new FakeLookup(
            new DictionaryEntry("為", "ため", []),
            new DictionaryEntry("為に", "ために", []),
            new DictionaryEntry("故", "ゆえ", []),
            new DictionaryEntry("故に", "ゆえに", []));
        var resolver = new TokenBoundarySpanResolver(lookup);

        var tameSpan = Assert.Single(resolver.Resolve([
            Token("為", 0, "タメ", pos1: "名詞", pos2: "普通名詞"),
            Token("に", 1, "ニ", pos1: "助詞", pos2: "格助詞"),
        ]));
        Assert.Equal("為に", tameSpan.Surface);
        Assert.Equal("タメニ", tameSpan.Reading);
        Assert.False(tameSpan.HasOverriddenReading);

        var yueSpan = Assert.Single(resolver.Resolve([
            Token("故", 0, "ユエ", pos1: "名詞", pos2: "普通名詞"),
            Token("に", 1, "ニ", pos1: "助詞", pos2: "格助詞"),
        ]));
        Assert.Equal("故に", yueSpan.Surface);
        Assert.Equal("ユエニ", yueSpan.Reading);
        Assert.False(yueSpan.HasOverriddenReading);
    }

    [Fact]
    public void Continues_past_rejected_particle_compound_to_match_longer_idioms()
    {
        var lookup = new FakeLookup(
            new DictionaryEntry("頭", "あたま", []),
            new DictionaryEntry("頭を", "かしらを", []),
            new DictionaryEntry("頭を垂れる", "こうべをたれる", []),
            new DictionaryEntry("目", "め", []),
            new DictionaryEntry("目の", "めの", []),
            new DictionaryEntry("目の当たり", "まのあたり", []),
            new DictionaryEntry("でも", "でも", []));
        var resolver = new TokenBoundarySpanResolver(lookup);

        var bow = Assert.Single(resolver.Resolve([
            Token("頭", 0, "アタマ", pos1: "名詞", pos2: "普通名詞"),
            Token("を", 1, "ヲ", pos1: "助詞", pos2: "格助詞"),
            Token("垂れる", 2, "タレル", pos1: "動詞", pos2: "一般"),
        ]));
        Assert.Equal("頭を垂れる", bow.Surface);
        Assert.Equal("こうべをたれる", bow.Reading);
        Assert.True(bow.HasOverriddenReading);

        var witness = Assert.Single(resolver.Resolve([
            Token("目", 0, "メ", pos1: "名詞", pos2: "普通名詞"),
            Token("の", 1, "ノ", pos1: "助詞", pos2: "格助詞"),
            Token("当たり", 2, "アタリ", pos1: "名詞", pos2: "普通名詞"),
        ]));
        Assert.Equal("目の当たり", witness.Surface);
        Assert.Equal("まのあたり", witness.Reading);
        Assert.True(witness.HasOverriddenReading);

        var demo = Assert.Single(resolver.Resolve([
            Token("で", 0, "デ", pos1: "助詞", pos2: "格助詞"),
            Token("も", 1, "モ", pos1: "助詞", pos2: "係助詞"),
        ]));
        Assert.Equal("でも", demo.Surface);
    }

    [Fact]
    public void Rejects_particle_closing_compound_when_only_a_secondary_reading_matches()
    {
        var lookup = new FakeLookup(
            new DictionaryEntry("一時", "いちじ", []),
            new DictionaryEntry("一時に", "いちどきに", [], ["いちどきに", "いちじに", "いっときに"]));
        var resolver = new TokenBoundarySpanResolver(lookup);

        var spans = resolver.Resolve([
            Token("一時", 0, "イチジ", pos1: "名詞", pos2: "普通名詞"),
            Token("に", 2, "ニ", pos1: "助詞", pos2: "格助詞"),
        ]);

        Assert.Equal(["一時", "に"], spans.Select(span => span.Surface));
    }

    private static Token Token(
        string surface,
        int start,
        string reading,
        string? lemma = null,
        string pos1 = "",
        string pos2 = "",
        string? orthBase = null,
        string? baseReading = null,
        string cForm = "")
        => new(surface, lemma ?? surface, orthBase ?? lemma ?? surface, reading, baseReading ?? reading, reading,
            new PartsOfSpeech(pos1, pos2, "", ""), "", cForm, "", start);

    private static DictionaryEntry Entry(string form)
        => new(form, form, [new DictionarySense([], [$"meaning:{form}"])]);

    private sealed class FakeLookup : IBatchDictionaryLookup
    {
        private readonly Dictionary<string, IReadOnlyList<DictionaryEntry>> _entries;

        public HashSet<string> RequestedForms { get; } = new(StringComparer.Ordinal);

        public int MaxCalls { get; init; } = int.MaxValue;

        private int Calls { get; set; }

        public FakeLookup(params DictionaryEntry[] entries)
            : this(entries.Select(entry => (entry.Headword, entry)).ToArray())
        {
        }

        private FakeLookup((string Form, DictionaryEntry Entry)[] formEntries)
        {
            _entries = formEntries
                .GroupBy(pair => pair.Form, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => (IReadOnlyList<DictionaryEntry>)group.Select(pair => pair.Entry).ToArray(), StringComparer.Ordinal);
        }

        public static FakeLookup ByForms(params (string Form, DictionaryEntry Entry)[] formEntries)
            => new(formEntries);

        public IReadOnlyDictionary<string, IReadOnlyList<DictionaryEntry>> LookupForms(
            IReadOnlyCollection<string> forms)
        {
            Calls++;
            if (Calls > MaxCalls)
                throw new InvalidOperationException("candidate lookup was not batched across OCR lines");
            RequestedForms.UnionWith(forms);
            return forms
                .Where(form => _entries.ContainsKey(form))
                .Distinct(StringComparer.Ordinal)
                .ToDictionary(form => form, form => _entries[form], StringComparer.Ordinal);
        }
    }
}
