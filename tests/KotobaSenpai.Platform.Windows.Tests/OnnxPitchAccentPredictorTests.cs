using System.Diagnostics;
using System.IO;
using System.Text.Json;
using KotobaSenpai.Core.Dictionary;
using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.Japanese;
using KotobaSenpai.Core.Logging;
using KotobaSenpai.Core.Ocr;
using KotobaSenpai.Core.Tokenization;
using KotobaSenpai.Core.WordGrouping;
using KotobaSenpai.Platform.Windows.Dictionary;
using KotobaSenpai.Platform.Windows.Japanese;
using Xunit.Abstractions;

namespace KotobaSenpai.Platform.Windows.Tests;

/// <summary>
/// Cross-language Python↔C# parity tests, fail-closed security/lifecycle tests, and real UniDic + Narcissu
/// Galgame dialogue end-to-end verification for <see cref="OnnxPitchAccentPredictor"/>.
/// </summary>
public sealed class OnnxPitchAccentPredictorTests(ITestOutputHelper output)
{
    [RequiresAssetsFact(TestAssetRequirement.PitchAccentModel | TestAssetRequirement.PitchTrainerParityFixtures)]
    [Trait("Category", "RequiresAssets")]
    [Trait("AssetScope", "LocalTrainer")]
    public void CSharp_encoder_onnx_logits_decoder_and_latency_match_python_parity_fixtures()
    {
        var modelDir = TestAssetLocator.TryResolvePitchModelDir();
        var fixturesPath = TestAssetLocator.TryFindRepoRelativeFile("tools", "PitchAccentModelTrainer", "artifacts", "export", "parity_fixtures.json");
        Assert.True(modelDir is not null && fixturesPath is not null,
            "Expected staged pitch-accent model and Python parity fixtures.");

        using var predictor = OnnxPitchAccentPredictor.CreateOrDisabled(new NullLogger(), modelDir);
        Assert.True(predictor.IsAvailable);

        using var doc = JsonDocument.Parse(File.ReadAllText(fixturesPath));
        var root = doc.RootElement;
        var bTemp = root.GetProperty("boundary_temperature").GetDouble();
        var nTemp = root.GetProperty("nucleus_temperature").GetDouble();
        var bThresh = root.GetProperty("boundary_threshold").GetDouble();
        var fixtures = root.GetProperty("fixtures");
        Assert.Equal(20, fixtures.GetArrayLength());

        var maxLogitDiff = 0.0;
        var maxConfDiff = 0.0;
        EncodedMoraSequence? benchmarkEncoded = null;

        foreach (var fixture in fixtures.EnumerateArray())
        {
            var text = fixture.GetProperty("text").GetString()!;
            var tokens = ParseFixtureTokens(fixture.GetProperty("tokens"));
            var encoded = predictor.EncodeTokens(tokens);
            Assert.NotNull(encoded);
            benchmarkEncoded ??= encoded;

            var expectedFeatureRows = fixture.GetProperty("feature_ids");
            Assert.Equal(expectedFeatureRows.GetArrayLength(), encoded.SequenceLength);

            var expectedPrevGaps = fixture.GetProperty("prev_gaps");
            for (var t = 0; t < encoded.SequenceLength; t++)
            {
                var expectedGap = expectedPrevGaps[t].GetString() == "1";
                Assert.True(
                    expectedGap == encoded.PrevGaps[t],
                    $"prev_gap mismatch on '{text}' at mora {t}: expected {expectedGap}, got {encoded.PrevGaps[t]}.");

                var expectedRow = expectedFeatureRows[t];
                for (var f = 0; f < OnnxPitchFeatureEncoder.FeatureCount; f++)
                {
                    var expectedId = expectedRow[f].GetInt64();
                    var actualId = encoded.FeatureIds[t * OnnxPitchFeatureEncoder.FeatureCount + f];
                    Assert.True(
                        expectedId == actualId,
                        $"feature_id mismatch on '{text}' at mora {t}, feature {f} ({OnnxPitchFeatureEncoder.FeatureNames[f]}): expected {expectedId}, got {actualId}.");
                }
            }

            var raw = predictor.RunRawLogits(encoded.FeatureIds, encoded.SequenceLength);
            Assert.NotNull(raw);
            var (boundaryLogits, nucleusLogits) = raw.Value;

            var expectedB = fixture.GetProperty("boundary_logits");
            var expectedN = fixture.GetProperty("nucleus_logits");
            for (var t = 0; t < encoded.SequenceLength; t++)
            {
                maxLogitDiff = Math.Max(maxLogitDiff, Math.Abs(boundaryLogits[t] - expectedB[t].GetSingle()));
                maxLogitDiff = Math.Max(maxLogitDiff, Math.Abs(nucleusLogits[t] - expectedN[t].GetSingle()));
            }

            var (decoded, boundaryProbs) = OnnxPitchDecoder.DecodeSentence(
                boundaryLogits, nucleusLogits, encoded.PrevGaps, bTemp, nTemp, bThresh);
            Assert.Equal(encoded.SequenceLength, boundaryProbs.Length);
            var invTb = 1.0 / Math.Max(bTemp, 1e-4);
            for (var t = 0; t < encoded.SequenceLength; t++)
            {
                var expectedProb = encoded.PrevGaps[t] ? 1.0f : (float)OnnxPitchDecoder.Sigmoid(boundaryLogits[t] * invTb);
                Assert.True(
                    Math.Abs(expectedProb - boundaryProbs[t]) < 1e-6f,
                    $"boundaryProb mismatch on '{text}' at mora {t}: expected {expectedProb:E3}, got {boundaryProbs[t]:E3}.");
            }
            var expectedPhrases = fixture.GetProperty("decoded_phrases");
            Assert.Equal(expectedPhrases.GetArrayLength(), decoded.Count);
            for (var i = 0; i < decoded.Count; i++)
            {
                var exp = expectedPhrases[i];
                Assert.Equal(exp.GetProperty("start").GetInt32(), decoded[i].StartMora);
                Assert.Equal(exp.GetProperty("length").GetInt32(), decoded[i].MoraCount);
                Assert.Equal(exp.GetProperty("accent_position").GetInt32(), decoded[i].AccentPosition);
                maxConfDiff = Math.Max(maxConfDiff, Math.Abs(decoded[i].Confidence - exp.GetProperty("confidence").GetDouble()));
            }
        }

        Assert.True(maxLogitDiff < 1e-5, $"Expected max logit diff < 1e-5, got {maxLogitDiff:E3}.");
        Assert.True(maxConfDiff < 1e-5, $"Expected max confidence diff < 1e-5, got {maxConfDiff:E3}.");

        // Warmup + 100-run single-sentence CPU latency benchmark.
        Assert.NotNull(benchmarkEncoded);
        for (var i = 0; i < 10; i++)
            predictor.RunRawLogits(benchmarkEncoded.FeatureIds, benchmarkEncoded.SequenceLength);

        var timingsMs = new double[100];
        var sw = new Stopwatch();
        for (var i = 0; i < timingsMs.Length; i++)
        {
            sw.Restart();
            predictor.RunRawLogits(benchmarkEncoded.FeatureIds, benchmarkEncoded.SequenceLength);
            sw.Stop();
            timingsMs[i] = sw.Elapsed.TotalMilliseconds;
        }

        Array.Sort(timingsMs);
        var meanMs = timingsMs.Average();
        var p95Ms = timingsMs[94];
        output.WriteLine($"Parity OK (20/20): maxLogitDiff={maxLogitDiff:E3}, maxConfDiff={maxConfDiff:E3}, cpuMean={meanMs:F3}ms, cpuP95={p95Ms:F3}ms");
        Assert.True(meanMs < 5.0, $"Expected mean CPU latency < 5.0 ms, got {meanMs:F3} ms.");
    }

    [Fact]
    public void Missing_tampered_invalid_and_disposed_states_fail_closed_without_throwing()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "KotobaSenpai-PitchTest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            // Missing directory -> disabled cleanly.
            using (var missing = OnnxPitchAccentPredictor.CreateOrDisabled(new NullLogger(), Path.Combine(tempRoot, "absent")))
            {
                Assert.False(missing.IsAvailable);
                Assert.Null(missing.PredictSentence([DummyToken()]));
                Assert.Null(missing.PredictCompound([DummyToken(), DummyToken()]));
            }

            // Tampered SHA-256 -> disabled cleanly.
            var tamperedDir = Path.Combine(tempRoot, "tampered");
            Directory.CreateDirectory(tamperedDir);
            File.WriteAllBytes(Path.Combine(tamperedDir, "pitch-accent.onnx"), [1, 2, 3]);
            File.WriteAllText(Path.Combine(tamperedDir, "vocab.json"), "{}");
            File.WriteAllText(Path.Combine(tamperedDir, "model_config.json"),
                """
                {
                  "schema_version": 1,
                  "model_file": "pitch-accent.onnx",
                  "vocab_file": "vocab.json",
                  "onnx_sha256": "0000000000000000000000000000000000000000000000000000000000000000",
                  "vocab_sha256": "0000000000000000000000000000000000000000000000000000000000000000",
                  "boundary_temperature": 1.0,
                  "nucleus_temperature": 1.0,
                  "boundary_threshold": 0.5,
                  "phrase_confidence_threshold": 0.96,
                  "compound_confidence_threshold": 0.85
                }
                """);
            using (var tampered = OnnxPitchAccentPredictor.CreateOrDisabled(new NullLogger(), tamperedDir))
                Assert.False(tampered.IsAvailable);

            // Wrong schema_version -> disabled cleanly.
            var badSchemaDir = Path.Combine(tempRoot, "bad-schema");
            Directory.CreateDirectory(badSchemaDir);
            File.WriteAllBytes(Path.Combine(badSchemaDir, "pitch-accent.onnx"), [1]);
            File.WriteAllText(Path.Combine(badSchemaDir, "vocab.json"), "{}");
            File.WriteAllText(Path.Combine(badSchemaDir, "model_config.json"),
                """
                {
                  "schema_version": 99,
                  "model_file": "pitch-accent.onnx",
                  "vocab_file": "vocab.json",
                  "onnx_sha256": "00",
                  "vocab_sha256": "00",
                  "boundary_temperature": 1.0,
                  "nucleus_temperature": 1.0,
                  "boundary_threshold": 0.5,
                  "phrase_confidence_threshold": 0.96,
                  "compound_confidence_threshold": 0.85
                }
                """);
            using (var badSchema = OnnxPitchAccentPredictor.CreateOrDisabled(new NullLogger(), badSchemaDir))
                Assert.False(badSchema.IsAvailable);

            // Path-traversal model_file -> disabled cleanly.
            var traversalDir = Path.Combine(tempRoot, "traversal");
            Directory.CreateDirectory(traversalDir);
            File.WriteAllBytes(Path.Combine(traversalDir, "pitch-accent.onnx"), [1]);
            File.WriteAllText(Path.Combine(traversalDir, "vocab.json"), "{}");
            File.WriteAllText(Path.Combine(traversalDir, "model_config.json"),
                """
                {
                  "schema_version": 1,
                  "model_file": "../pitch-accent.onnx",
                  "vocab_file": "vocab.json",
                  "onnx_sha256": "00",
                  "vocab_sha256": "00",
                  "boundary_temperature": 1.0,
                  "nucleus_temperature": 1.0,
                  "boundary_threshold": 0.5,
                  "phrase_confidence_threshold": 0.96,
                  "compound_confidence_threshold": 0.85
                }
                """);
            using (var traversal = OnnxPitchAccentPredictor.CreateOrDisabled(new NullLogger(), traversalDir))
                Assert.False(traversal.IsAvailable);

            // Double dispose and post-dispose calls on real model (when staged).
            var modelDir = TryResolvePitchModelDir();
            if (modelDir is not null)
            {
                var real = OnnxPitchAccentPredictor.CreateOrDisabled(new NullLogger(), modelDir);
                Assert.True(real.IsAvailable);
                real.Dispose();
                real.Dispose();
                Assert.False(real.IsAvailable);
                Assert.Null(real.PredictSentence([DummyToken()]));
                Assert.Null(real.PredictCompound([DummyToken(), DummyToken()]));

                // Optional group_compound_confidence_threshold: valid override, fallback when omitted, and invalid rejection.
                VerifyGroupThresholdConfigBehavior(tempRoot, modelDir);
            }
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    private static void VerifyGroupThresholdConfigBehavior(string tempRoot, string sourceModelDir)
    {
        var baseConfigJson = File.ReadAllText(Path.Combine(sourceModelDir, "model_config.json"));
        var baseNode = System.Text.Json.Nodes.JsonNode.Parse(baseConfigJson)!.AsObject();
        var expectedCompound = (float)baseNode["compound_confidence_threshold"]!.GetValue<double>();

        // 1. Omitted -> falls back to the legacy v1 85%-precision calibration point capped by compound_confidence_threshold.
        var omittedDir = Path.Combine(tempRoot, "group-omitted");
        CopyModelFiles(sourceModelDir, omittedDir);
        baseNode.Remove("group_compound_confidence_threshold");
        File.WriteAllText(Path.Combine(omittedDir, "model_config.json"), baseNode.ToJsonString());
        using (var omitted = OnnxPitchAccentPredictor.CreateOrDisabled(new NullLogger(), omittedDir))
        {
            Assert.True(omitted.IsAvailable);
            Assert.Equal(MathF.Min(expectedCompound, 0.50f), omitted.GroupCompoundConfidenceThreshold);
        }

        // 2. Valid explicit value -> honored.
        var explicitDir = Path.Combine(tempRoot, "group-explicit");
        CopyModelFiles(sourceModelDir, explicitDir);
        baseNode["group_compound_confidence_threshold"] = 0.70;
        File.WriteAllText(Path.Combine(explicitDir, "model_config.json"), baseNode.ToJsonString());
        using (var explicitPredictor = OnnxPitchAccentPredictor.CreateOrDisabled(new NullLogger(), explicitDir))
        {
            Assert.True(explicitPredictor.IsAvailable);
            Assert.Equal(0.70f, explicitPredictor.GroupCompoundConfidenceThreshold);
        }

        // 3. Out-of-range values (<= 0 or > 1) -> fail closed.
        foreach (var badValue in new[] { 0.0, -0.2, 1.5 })
        {
            var badDir = Path.Combine(tempRoot, $"group-bad-{badValue}");
            CopyModelFiles(sourceModelDir, badDir);
            baseNode["group_compound_confidence_threshold"] = badValue;
            File.WriteAllText(Path.Combine(badDir, "model_config.json"), baseNode.ToJsonString());
            using var bad = OnnxPitchAccentPredictor.CreateOrDisabled(new NullLogger(), badDir);
            Assert.False(bad.IsAvailable);
        }
    }

    private static void CopyModelFiles(string sourceDir, string destinationDir)
    {
        Directory.CreateDirectory(destinationDir);
        File.Copy(Path.Combine(sourceDir, "pitch-accent.onnx"), Path.Combine(destinationDir, "pitch-accent.onnx"));
        File.Copy(Path.Combine(sourceDir, "vocab.json"), Path.Combine(destinationDir, "vocab.json"));
    }

    [RequiresAssetsFact(TestAssetRequirement.DictionaryPipeline | TestAssetRequirement.PitchAccentModel)]
    [Trait("Category", "RequiresAssets")]
    [Trait("AssetScope", "LocalTrainer")]
    public void Real_pipeline_preserves_deterministic_regressions_and_curated_galgame_spot_checks()
    {
        var unidic = TestAssetLocator.TryResolveUniDic();
        var jmdict = TestAssetLocator.TryResolveDictionaryAsset("jmdict.db");
        var pitchDb = TestAssetLocator.TryResolveDictionaryAsset("pitch-accent.db");
        var modelDir = TestAssetLocator.TryResolvePitchModelDir();
        Assert.True(unidic is not null && jmdict is not null && pitchDb is not null && modelDir is not null,
            "Expected UniDic, JMdict, Kanjium pitch-accent DB, and staged pitch-accent model.");

        var logger = new NullLogger();
        using var tokenizer = new UniDicTokenizer(logger, unidic);
        using var predictor = OnnxPitchAccentPredictor.CreateOrDisabled(logger, modelDir);
        Assert.True(predictor.IsAvailable);

        var jmdictService = new JmdictLookupService(new JmdictSqliteRepository(jmdict, logger));
        var grouping = new WordGroupingService(tokenizer, new SentenceSegmenter(), new TokenBoundarySpanResolver(jmdictService));
        var pitchDict = new PitchAccentSqliteRepository(pitchDb, logger);
        var resolverL4 = new WordPitchResolver(pitchDict, tokenizer);
        var resolverL5 = new WordPitchResolver(pitchDict, tokenizer, predictor);

        // 1. Existing deterministic regression sentences produce identical Layers 1-4 results.
        foreach (var sentence in new[]
        {
            "彼は静かに頭を垂れた。",
            "彼女は踵を返して去った。",
            "花が美しい。",
            "鼻が赤い。",
            "宿題が多すぎて大変だ。",
            "今日はいい天気だ。",
        })
        {
            var words = GroupSentence(grouping, sentence);
            var w4 = resolverL4.Resolve(words);
            var w5 = resolverL5.Resolve(words);
            Assert.Equal(w4.Count, w5.Count);
            for (var i = 0; i < w4.Count; i++)
            {
                AssertSpanPitchEqual(w4[i].SpanPitch, w5[i].SpanPitch, sentence, w4[i].Surface);
                AssertPhrasePitchEqual(w4[i].PhrasePitch, w5[i].PhrasePitch, sentence, w4[i].Surface);
                Assert.Equal(w4[i].PhraseSegments.Count, w5[i].PhraseSegments.Count);
            }
        }

        // 2. Spot-check curated Narcissu Galgame dialogue lines.
        var spotSamples = new[]
        {
            "新発売のビニールテープを買った。",
            "目の前には、ナースステーション。",
            "「…セツミに風邪なんてひかせたら承知しないわよ」",
            "ドライバーズシートに座る。",
            "トートバックから取り出す。",
            "異世界転生のライトノベル。",
            "スマートフォンゲームを遊ぶ。",
        };
        var spotFallbacks = new List<string>();
        foreach (var sentence in spotSamples)
        {
            var words = GroupSentence(grouping, sentence);
            var w4 = resolverL4.Resolve(words);
            var w5 = resolverL5.Resolve(words);
            AssertNoDeterministicOverwrite(sentence, w4, w5);
            if (sentence == "ドライバーズシートに座る。")
            {
                var sheet = w5.First(w => w.Surface == "シート");
                Assert.Equal(7, sheet.PhrasePitch!.PhraseAccentPosition);
            }
            if (sentence == "スマートフォンゲームを遊ぶ。")
            {
                var game = w5.First(w => w.Surface == "ゲーム");
                Assert.Equal(7, game.PhrasePitch!.PhraseAccentPosition);
            }
            for (var i = 0; i < w5.Count; i++)
            {
                if (w5[i].SpanPitch?.Source == SpanPitchSource.NeuralFallback)
                {
                    spotFallbacks.Add($"{w5[i].Surface}({w5[i].SpanPitch!.Reading})[{w5[i].SpanPitch!.Positions[0]}]");
                }
                else if (w4[i].PhrasePitch is null && w5[i].PhrasePitch is not null)
                {
                    spotFallbacks.Add($"PHRASE:{w5[i].Surface}({w5[i].PhrasePitch!.Reading})[{w5[i].PhrasePitch!.PhraseAccentPosition}]");
                }
            }
        }
        output.WriteLine($"Curated Galgame Layer 5 additions ({spotFallbacks.Count}): {string.Join(", ", spotFallbacks)}");
    }

    [RequiresAssetsFact(TestAssetRequirement.DictionaryPipeline | TestAssetRequirement.PitchAccentModel | TestAssetRequirement.PitchTrainerGalgameEval)]
    [Trait("Category", "RequiresAssets")]
    [Trait("AssetScope", "LocalTrainer")]
    public void Real_pipeline_improves_narcissu_galgame_eval_coverage_without_overwriting_deterministic_layers()
    {
        var unidic = TestAssetLocator.TryResolveUniDic();
        var jmdict = TestAssetLocator.TryResolveDictionaryAsset("jmdict.db");
        var pitchDb = TestAssetLocator.TryResolveDictionaryAsset("pitch-accent.db");
        var modelDir = TestAssetLocator.TryResolvePitchModelDir();
        var galgamePath = TestAssetLocator.TryFindRepoRelativeFile("tools", "PitchAccentModelTrainer", "data", "processed", "galgame_eval_150.jsonl");
        Assert.True(unidic is not null && jmdict is not null && pitchDb is not null && modelDir is not null && galgamePath is not null,
            "Expected dictionary pipeline, staged pitch-accent model, and galgame_eval_150.jsonl.");

        var logger = new NullLogger();
        using var tokenizer = new UniDicTokenizer(logger, unidic);
        using var predictor = OnnxPitchAccentPredictor.CreateOrDisabled(logger, modelDir);
        Assert.True(predictor.IsAvailable);

        var jmdictService = new JmdictLookupService(new JmdictSqliteRepository(jmdict, logger));
        var grouping = new WordGroupingService(tokenizer, new SentenceSegmenter(), new TokenBoundarySpanResolver(jmdictService));
        var pitchDict = new PitchAccentSqliteRepository(pitchDb, logger);
        var resolverL4 = new WordPitchResolver(pitchDict, tokenizer);
        var resolverL5 = new WordPitchResolver(pitchDict, tokenizer, predictor);

        var totalWords = 0;
        var resolvedL4 = 0;
        var resolvedL5 = 0;
        var neuralCompounds = 0;
        var neuralPhrases = 0;
        var lines = File.ReadAllLines(galgamePath).Where(l => !string.IsNullOrWhiteSpace(l)).ToArray();

        foreach (var rawLine in lines)
        {
            using var lineDoc = JsonDocument.Parse(rawLine);
            var text = lineDoc.RootElement.GetProperty("text").GetString()!;
            var words = GroupSentence(grouping, text);
            var w4 = resolverL4.Resolve(words);
            var w5 = resolverL5.Resolve(words);

            AssertNoDeterministicOverwrite(text, w4, w5);
            for (var i = 0; i < w5.Count; i++)
            {
                totalWords++;
                if (IsWordPitchResolved(w4[i])) resolvedL4++;
                if (IsWordPitchResolved(w5[i])) resolvedL5++;
                if (w5[i].SpanPitch?.Source == SpanPitchSource.NeuralFallback) neuralCompounds++;
                if (w4[i].PhrasePitch is null && w5[i].PhrasePitch is not null && w5[i].SpanPitch?.Source != SpanPitchSource.NeuralFallback)
                    neuralPhrases++;
            }
        }

        output.WriteLine(
            $"Narcissu 150 ({lines.Length} lines, {totalWords} words): " +
            $"L4={resolvedL4} ({resolvedL4 * 100.0 / Math.Max(1, totalWords):F2}%) -> " +
            $"L5={resolvedL5} ({resolvedL5 * 100.0 / Math.Max(1, totalWords):F2}%), " +
            $"gain=+{resolvedL5 - resolvedL4} words (neuralCompounds={neuralCompounds}, neuralPhrases={neuralPhrases})");
        Assert.True(resolvedL5 > resolvedL4, $"Expected Layer 5 to improve Galgame coverage over L4 ({resolvedL4} -> {resolvedL5}).");
    }

    [RequiresAssetsFact(TestAssetRequirement.UniDic | TestAssetRequirement.PitchAccentModel)]
    [Trait("Category", "RequiresAssets")]
    [Trait("AssetScope", "LocalTrainer")]
    public void Real_onnx_model_resolves_multi_token_galgame_compounds_and_layer5a_fallback_end_to_end()
    {
        var unidic = TestAssetLocator.TryResolveUniDic();
        var modelDir = TestAssetLocator.TryResolvePitchModelDir();
        Assert.True(unidic is not null && modelDir is not null,
            "Expected UniDic dictionary and staged pitch-accent model.");

        var logger = new NullLogger();
        using var tokenizer = new UniDicTokenizer(logger, unidic);
        using var predictor = OnnxPitchAccentPredictor.CreateOrDisabled(logger, modelDir);
        Assert.True(predictor.IsAvailable);

        var predSentence = predictor.PredictSentence(tokenizer.Tokenize("五時以後は出入り禁止だ。"));
        Assert.NotNull(predSentence);
        Assert.NotNull(predSentence.BoundaryProbabilities);
        Assert.Equal(predSentence.MoraTokenIndices.Count, predSentence.BoundaryProbabilities.Count);

        foreach (var (compound, expectedAccent) in new[]
        {
            ("ビニールテープ", 5),
            ("ドライバーズシート", 7),
            ("トートバック", 4),
            ("ライトノベル", 4),
            ("喫煙ルーム", 5),
            ("スマートフォンゲーム", 7),
        })
        {
            var tokens = tokenizer.Tokenize(compound);
            Assert.True(tokens.Count >= 2, $"Expected multi-token UniDic split for '{compound}'.");
            var pred = predictor.PredictCompound(tokens);
            Assert.NotNull(pred);
            Assert.Equal(expectedAccent, pred.AccentPosition);
            Assert.True(
                pred.Confidence >= predictor.CompoundConfidenceThreshold,
                $"Expected '{compound}' confidence >= {predictor.CompoundConfidenceThreshold:F2}, got {pred.Confidence:F4}.");
        }

        // End-to-end Layer 5a + downstream deterministic particle attachment on ビニールテープ + に
        // with second token's aConType omitted so Layers 1-4 return null and Layer 5a owns the compound.
        var compoundTokens = tokenizer.Tokenize("ビニールテープ");
        Assert.Equal(2, compoundTokens.Count);
        var strippedSecond = new Token(
            compoundTokens[1].Surface,
            compoundTokens[1].Lemma,
            compoundTokens[1].OrthBase,
            compoundTokens[1].Reading,
            compoundTokens[1].BaseReading,
            compoundTokens[1].Pronunciation,
            compoundTokens[1].PartsOfSpeech,
            compoundTokens[1].ConjugationType,
            compoundTokens[1].ConjugationForm,
            compoundTokens[1].AType,
            compoundTokens[1].StartOffset,
            aConType: string.Empty,
            aModType: compoundTokens[1].AModType);
        var compoundWord = new GroupedWord(
            new LookupSpan([compoundTokens[0], strippedSecond], "ビニールテープ", []),
            new ScreenRect(0, 0, 140, 30)).WithSegmentId("s0-0");
        var niToken = tokenizer.Tokenize("に")[0];
        var particleOffset = compoundTokens[1].StartOffset + compoundTokens[1].Surface.Length;
        var niAdjusted = new Token(
            niToken.Surface,
            niToken.Lemma,
            niToken.OrthBase,
            niToken.Reading,
            niToken.BaseReading,
            niToken.Pronunciation,
            niToken.PartsOfSpeech,
            niToken.ConjugationType,
            niToken.ConjugationForm,
            niToken.AType,
            particleOffset,
            niToken.AConType,
            niToken.AModType);
        var particleWord = new GroupedWord(niAdjusted, new ScreenRect(140, 0, 20, 30)).WithSegmentId("s0-0");

        var resolver = new WordPitchResolver(new EmptyPitchDictionary(), tokenizer, predictor);
        var resolved = resolver.Resolve([compoundWord, particleWord]);

        Assert.NotNull(resolved[0].SpanPitch);
        Assert.Equal(SpanPitchSource.NeuralFallback, resolved[0].SpanPitch!.Source);
        Assert.Equal("びにーるてーぷ", resolved[0].SpanPitch!.Reading);
        Assert.Equal([5], resolved[0].SpanPitch!.Positions);
        Assert.NotNull(resolved[1].PhrasePitch);
        Assert.Equal(5, resolved[1].PhrasePitch!.PhraseAccentPosition);
        Assert.Equal([false], resolved[1].PhrasePitch!.HighMorae);
    }

    private sealed class EmptyPitchDictionary : IPitchAccentDictionary
    {
        public IReadOnlyDictionary<(string Surface, string Reading), IReadOnlyList<int>> FindByKeys(
            IReadOnlyCollection<(string Surface, string Reading)> keys)
            => new Dictionary<(string Surface, string Reading), IReadOnlyList<int>>();
    }

    private static bool IsWordPitchResolved(GroupedWord word)
        => word.SpanPitch is not null
            || word.PhrasePitch is not null
            || word.PhraseSegments.Count > 0
            || word.WordPitch is not null
            || (word.SourceTokens.Count == 1 && word.Token.PitchAccentPosition is not null);

    private static void AssertNoDeterministicOverwrite(string sentence, IReadOnlyList<GroupedWord> l4, IReadOnlyList<GroupedWord> l5)
    {
        Assert.Equal(l4.Count, l5.Count);
        for (var i = 0; i < l4.Count; i++)
        {
            if (l4[i].SpanPitch is not null)
                AssertSpanPitchEqual(l4[i].SpanPitch, l5[i].SpanPitch, sentence, l4[i].Surface);
            if (l4[i].PhrasePitch is not null)
                AssertPhrasePitchPreservedOrLeftExtended(l4, l5, i, sentence);
        }
    }

    private static void AssertPhrasePitchPreservedOrLeftExtended(
        IReadOnlyList<GroupedWord> l4,
        IReadOnlyList<GroupedWord> l5,
        int index,
        string sentence)
    {
        var expected = l4[index].PhrasePitch!;
        var actual = l5[index].PhrasePitch;
        if (actual is not null
            && expected.Reading == actual.Reading
            && expected.PhraseAccentPosition == actual.PhraseAccentPosition
            && expected.PhraseMoraOffset == actual.PhraseMoraOffset
            && expected.PhraseMoraCount == actual.PhraseMoraCount
            && expected.HighMorae.SequenceEqual(actual.HighMorae))
        {
            return;
        }

        // Allow only strict leftward nominal-compound extension where the word's own reading stays identical
        // and the preceding word now belongs to the same contiguous phrase.
        var addedPrefix = actual is null ? 0 : actual.PhraseMoraCount - expected.PhraseMoraCount;
        var hasLeftNeighborInSamePhrase = actual is not null
            && index > 0
            && l5[index - 1].PhrasePitch is { } prevPitch
            && prevPitch.PhraseAccentPosition == actual.PhraseAccentPosition
            && prevPitch.PhraseMoraCount == actual.PhraseMoraCount
            && prevPitch.PhraseMoraOffset + prevPitch.HighMorae.Count == actual.PhraseMoraOffset;

        Assert.True(
            actual is not null
                && expected.Reading == actual.Reading
                && addedPrefix > 0
                && actual.PhraseMoraOffset == expected.PhraseMoraOffset + addedPrefix
                && hasLeftNeighborInSamePhrase,
            $"Layer 5 altered PhrasePitch on '{sentence}' word '{l4[index].Surface}'.");
    }

    private static void AssertSpanPitchEqual(SpanPitch? expected, SpanPitch? actual, string sentence, string surface)
    {
        if (expected is null || actual is null)
        {
            Assert.True(expected is null && actual is null, $"SpanPitch mismatch on '{sentence}' word '{surface}'.");
            return;
        }
        Assert.True(
            expected.Reading == actual.Reading
                && expected.Source == actual.Source
                && expected.Positions.SequenceEqual(actual.Positions),
            $"Layer 5 altered SpanPitch on '{sentence}' word '{surface}': expected {expected.Reading}[{string.Join(",", expected.Positions)}] ({expected.Source}), actual {actual.Reading}[{string.Join(",", actual.Positions)}] ({actual.Source}).");
    }

    private static void AssertPhrasePitchEqual(AccentualPhrasePitch? expected, AccentualPhrasePitch? actual, string sentence, string surface)
    {
        if (expected is null || actual is null)
        {
            Assert.True(expected is null && actual is null, $"PhrasePitch mismatch on '{sentence}' word '{surface}'.");
            return;
        }
        Assert.True(
            expected.Reading == actual.Reading
                && expected.PhraseAccentPosition == actual.PhraseAccentPosition
                && expected.PhraseMoraOffset == actual.PhraseMoraOffset
                && expected.PhraseMoraCount == actual.PhraseMoraCount
                && expected.HighMorae.SequenceEqual(actual.HighMorae),
            $"Layer 5 altered PhrasePitch on '{sentence}' word '{surface}'.");
    }

    private static IReadOnlyList<GroupedWord> GroupSentence(WordGroupingService grouping, string text)
    {
        var words = new List<OcrWord>(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (char.IsWhiteSpace(ch))
                continue;
            words.Add(new OcrWord(ch.ToString(), new ScreenRect(i * 20, 0, 20, 30)));
        }
        return words.Count == 0 ? [] : grouping.Group([new OcrLine(words)]);
    }

    private static IReadOnlyList<Token> ParseFixtureTokens(JsonElement tokensElement)
    {
        var list = new List<Token>(tokensElement.GetArrayLength());
        foreach (var el in tokensElement.EnumerateArray())
        {
            list.Add(new Token(
                el.GetProperty("surface").GetString()!,
                el.GetProperty("lemma").GetString()!,
                el.GetProperty("orth_base").GetString()!,
                el.GetProperty("reading").GetString()!,
                el.GetProperty("reading").GetString()!,
                el.GetProperty("pron").GetString()!,
                new PartsOfSpeech(
                    el.GetProperty("pos1").GetString()!,
                    el.GetProperty("pos2").GetString()!,
                    el.GetProperty("pos3").GetString()!,
                    el.GetProperty("pos4").GetString()!),
                el.GetProperty("c_type").GetString()!,
                el.GetProperty("c_form").GetString()!,
                el.GetProperty("a_type").GetString()!,
                el.GetProperty("start_offset").GetInt32(),
                el.GetProperty("a_con_type").GetString()!,
                el.GetProperty("a_mod_type").GetString()!,
                el.GetProperty("is_unknown").GetBoolean()));
        }
        return list;
    }

    private static Token DummyToken()
        => new("花", "花", "花", "ハナ", "ハナ", "ハナ", new("名詞", "普通名詞", "", ""), "*", "*", "2", 0, "C3", "*");

    private static string? TryResolvePitchModelDir() => TestAssetLocator.TryResolvePitchModelDir();

    private sealed class NullLogger : ILogger
    {
        public void Log(LogLevel level, Exception? exception, string message, params object[] args) { }
    }
}
