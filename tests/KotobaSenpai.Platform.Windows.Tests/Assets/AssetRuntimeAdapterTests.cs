using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using KotobaSenpai.Core.Assets;
using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.Japanese;
using KotobaSenpai.Core.Logging;
using KotobaSenpai.Core.Ocr;
using KotobaSenpai.Core.Settings;
using KotobaSenpai.Core.Speech;
using KotobaSenpai.Core.TargetWindow;
using KotobaSenpai.Platform.Windows.Assets;
using KotobaSenpai.Platform.Windows.Dictionary;
using KotobaSenpai.Platform.Windows.Japanese;
using KotobaSenpai.Platform.Windows.Ocr;
using KotobaSenpai.Platform.Windows.Ocr.MeikiOcr;
using KotobaSenpai.Platform.Windows.Ocr.NdlocrLite;
using KotobaSenpai.Platform.Windows.Speech;
using KotobaSenpai.Platform.Windows.Updates;
using Microsoft.Data.Sqlite;

namespace KotobaSenpai.Platform.Windows.Tests.Assets;

public sealed class AssetRuntimeAdapterTests : IDisposable
{
    private readonly string _tempRoot;

    public AssetRuntimeAdapterTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"ks-adapter-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            try
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    [Fact]
    public void Path_resolution_enforces_precedence_and_ignores_incompatible_store_format()
    {
        var explicitDir = CreateDirectory("explicit");
        var envDir = CreateDirectory("env");
        var storeDir = CreateDirectory("store-v1");
        var legacyDir = CreateDirectory("legacy");

        var store = new FakeAssetPackageStore(_tempRoot);
        store.SetInstalled(AssetPackageIds.OcrMeikiDetect, formatVersion: 1, "0.1.0", storeDir);

        var envVarName = $"KOTOBA_TEST_PATH_{Guid.NewGuid():N}";
        try
        {
            // Explicit beats env, store, and legacy.
            Environment.SetEnvironmentVariable(envVarName, envDir);
            Assert.Equal(explicitDir, AssetPathResolution.ResolveDirectory(
                explicitDir, envVarName, store, AssetPackageIds.OcrMeikiDetect, legacyFallbackDirectory: legacyDir));

            // Env beats store and legacy.
            Assert.Equal(envDir, AssetPathResolution.ResolveDirectory(
                null, envVarName, store, AssetPackageIds.OcrMeikiDetect, legacyFallbackDirectory: legacyDir));

            // Compatible store beats legacy when explicit and env are absent.
            Environment.SetEnvironmentVariable(envVarName, null);
            Assert.Equal(storeDir, AssetPathResolution.ResolveDirectory(
                null, envVarName, store, AssetPackageIds.OcrMeikiDetect, legacyFallbackDirectory: legacyDir));

            // Incompatible store formatVersion is skipped in favor of legacy.
            store.SetInstalled(AssetPackageIds.OcrMeikiDetect, formatVersion: 99, "2.0.0", storeDir);
            Assert.Equal(legacyDir, AssetPathResolution.ResolveDirectory(
                null, envVarName, store, AssetPackageIds.OcrMeikiDetect, legacyFallbackDirectory: legacyDir));
        }
        finally
        {
            Environment.SetEnvironmentVariable(envVarName, null);
        }
    }

    [Fact]
    public void Jmdict_and_pitch_repositories_hot_swap_paths_and_reset_missing_warning_on_path_change()
    {
        var logger = new RecordingLogger();
        var missingA = Path.Combine(_tempRoot, "missing-a.db");
        var missingB = Path.Combine(_tempRoot, "missing-b.db");
        var validJmdict = CreateMinimalJmdictDb("jmdict-v2.db", "neko", "cat");
        var validPitch = CreateMinimalPitchDb("pitch-v2.db", "neko", "neko", "0");

        string? currentJmdict = missingA;
        var jmdictRepo = new JmdictSqliteRepository(() => currentJmdict, logger);
        Assert.Empty(jmdictRepo.FindByKanji("neko"));
        Assert.Empty(jmdictRepo.FindByKanji("neko"));
        Assert.Single(logger.Warnings);

        // Changing missing path resets warning guard and logs the new path once.
        currentJmdict = missingB;
        Assert.Empty(jmdictRepo.FindByKanji("neko"));
        Assert.Equal(2, logger.Warnings.Count);

        // Switching to a valid DB immediately serves entries without rebuilding the repository.
        currentJmdict = validJmdict;
        var entries = jmdictRepo.FindByKanji("neko");
        Assert.Single(entries);
        Assert.Equal("neko", entries[0].Headword);

        var pitchLogger = new RecordingLogger();
        string? currentPitch = missingA;
        var pitchRepo = new PitchAccentSqliteRepository(() => currentPitch, pitchLogger);
        Assert.Empty(pitchRepo.FindByKeys([("neko", "neko")]));
        Assert.Empty(pitchRepo.FindByKeys([("neko", "neko")]));
        Assert.Single(pitchLogger.Warnings);

        currentPitch = missingB;
        Assert.Empty(pitchRepo.FindByKeys([("neko", "neko")]));
        Assert.Equal(2, pitchLogger.Warnings.Count);

        currentPitch = validPitch;
        var pitchMatches = pitchRepo.FindByKeys([("neko", "neko")]);
        Assert.True(pitchMatches.ContainsKey(("neko", "neko")));
    }

    [Fact]
    public void Lazy_ocr_and_tokenizer_and_pitch_predictor_do_not_throw_when_packages_are_absent()
    {
        var store = new FakeAssetPackageStore(_tempRoot);
        var manager = new FakeAssetPackageManager();
        var logger = new RecordingLogger();
        var settings = new FakeSettingsService();
        var capture = new StubWindowFrameCapture();
        var emptyDir = CreateDirectory("empty-models");

        using var detector = new MeikiTextDetector(() => emptyDir, logger: logger, packageManager: manager);
        using var recognizer = new MeikiOcrWordRecognizer(
            capture, logger, settings, () => emptyDir, () => emptyDir, () => emptyDir, sharedDetector: detector, packageManager: manager);
        Assert.False(recognizer.IsAvailable);
        manager.RaisePackageChanged(AssetPackageIds.OcrMeikiDetect);
        manager.RaisePackageChanged(AssetPackageIds.OcrMeikiRec);
        manager.RaisePackageChanged(AssetPackageIds.OcrPpOcrV5);
        Assert.False(recognizer.IsAvailable);

        using var predictor = OnnxPitchAccentPredictor.CreateOrDisabled(logger, () => emptyDir, manager);
        Assert.False(predictor.IsAvailable);
        manager.RaisePackageChanged(AssetPackageIds.PitchAccentModel);
        Assert.False(predictor.IsAvailable);

        using var tokenizer = new UniDicTokenizer(logger, store, manager, envOverride: () => null, legacyCacheDirectory: emptyDir);
        Assert.Throws<WindowsPlatformException>(() => tokenizer.Tokenize("test"));
        manager.RaisePackageChanged(AssetPackageIds.UniDic);
    }

    [Fact]
    public async Task Ndlocr_availability_and_installer_bridge_store_and_package_manager()
    {
        var store = new FakeAssetPackageStore(_tempRoot);
        var manager = new FakeAssetPackageManager();
        var packageDir = CreateNdlocrPackageDirectory("ndlocr-v1");
        var previousEnv = Environment.GetEnvironmentVariable(NdlocrLiteModelAssets.ModelDirEnvironmentVariable);
        Environment.SetEnvironmentVariable(NdlocrLiteModelAssets.ModelDirEnvironmentVariable, null);
        try
        {
            var emptyBundled = CreateDirectory("empty-ndlocr-bundled");
            var emptyUser = CreateDirectory("empty-ndlocr-user");
            var availability = new NdlocrLiteModelAvailability(store, modelDirectory: null, emptyBundled, emptyUser);
            Assert.False(availability.IsAvailable);

            var changedCount = 0;
            using var installer = new NdlocrLiteModelInstaller(manager, availability);
            installer.AvailabilityChanged += (_, _) => changedCount++;

            manager.OnInstall = (id, progress, _) =>
            {
                Assert.Equal(AssetPackageIds.OcrVerticalNdlocr, id);
                progress?.Report(new AssetInstallProgress(id, AssetInstallStage.Probing, 0, 100));
                progress?.Report(new AssetInstallProgress(id, AssetInstallStage.Downloading, 50, 100));
                progress?.Report(new AssetInstallProgress(id, AssetInstallStage.Verifying, 100, 100));
                progress?.Report(new AssetInstallProgress(id, AssetInstallStage.Extracting, 100, 100));
                progress?.Report(new AssetInstallProgress(id, AssetInstallStage.Installing, 100, 100));
                store.SetInstalled(id, formatVersion: 1, "1.0.0", packageDir);
                progress?.Report(new AssetInstallProgress(id, AssetInstallStage.Completed, 100, 100));
                manager.RaisePackageChanged(id);
                return Task.CompletedTask;
            };

            var stages = new List<NdlocrLiteInstallStage>();
            var progress = new SyncProgress<NdlocrLiteInstallProgress>(p => stages.Add(p.Stage));
            await installer.InstallAsync(progress);

            Assert.True(installer.IsInstalled);
            Assert.True(availability.IsAvailable);
            Assert.Equal(packageDir, availability.GetStatus().ModelDirectory);
            Assert.True(changedCount >= 1);
            Assert.Contains(NdlocrLiteInstallStage.Downloading, stages);
            Assert.Contains(NdlocrLiteInstallStage.Verifying, stages);
            Assert.Contains(NdlocrLiteInstallStage.Installing, stages);
            Assert.Contains(NdlocrLiteInstallStage.Completed, stages);
        }
        finally
        {
            Environment.SetEnvironmentVariable(NdlocrLiteModelAssets.ModelDirEnvironmentVariable, previousEnv);
        }
    }

    [Fact]
    public async Task Voicevox_split_paths_and_installer_bridge_resolve_native_and_two_voice_packages_separately()
    {
        var nativeDir = CreateDirectory("tts-native");
        File.WriteAllBytes(Path.Combine(nativeDir, VoicevoxAssetPaths.CoreDllFileName), [1]);
        File.WriteAllBytes(Path.Combine(nativeDir, VoicevoxAssetPaths.OnnxRuntimeDllFileName), [2]);

        var voiceModelDir = CreateDirectory("tts-vvm-v1");
        File.WriteAllBytes(Path.Combine(voiceModelDir, VoicevoxAssetPaths.NemoVvmFileName), [3]);

        var openJtalkRootDir = CreateDirectory("tts-openjtalk-v1");
        var dicDir = Path.Combine(openJtalkRootDir, VoicevoxAssetPaths.OpenJtalkDicDirectoryName);
        Directory.CreateDirectory(dicDir);
        File.WriteAllBytes(Path.Combine(dicDir, VoicevoxAssetPaths.OpenJtalkSentinelFileName), [4]);

        Assert.True(VoicevoxAssetPaths.HasNativeRuntimeAssets(nativeDir));
        Assert.False(VoicevoxAssetPaths.HasVoiceModelAsset(nativeDir));
        Assert.False(VoicevoxAssetPaths.HasOpenJtalkDicAsset(nativeDir));
        Assert.False(VoicevoxAssetPaths.HasVoiceDataAssets(nativeDir));
        Assert.False(VoicevoxAssetPaths.HasRequiredAssets(nativeDir));

        Assert.True(VoicevoxAssetPaths.HasVoiceModelAsset(voiceModelDir));
        Assert.False(VoicevoxAssetPaths.HasOpenJtalkDicAsset(voiceModelDir));
        Assert.False(VoicevoxAssetPaths.HasVoiceDataAssets(voiceModelDir));

        Assert.False(VoicevoxAssetPaths.HasVoiceModelAsset(openJtalkRootDir));
        Assert.True(VoicevoxAssetPaths.HasOpenJtalkDicAsset(openJtalkRootDir));
        Assert.False(VoicevoxAssetPaths.HasVoiceDataAssets(openJtalkRootDir));

        var store = new FakeAssetPackageStore(_tempRoot);
        store.SetInstalled(AssetPackageIds.TtsVoicevoxNemo, formatVersion: 1, "0.18.0", voiceModelDir);
        store.SetInstalled(AssetPackageIds.TtsOpenJtalkDic, formatVersion: 1, "1.11.1", openJtalkRootDir);
        var previousEnv = Environment.GetEnvironmentVariable(VoicevoxAssetPaths.EnvironmentVariableName);
        Environment.SetEnvironmentVariable(VoicevoxAssetPaths.EnvironmentVariableName, null);
        try
        {
            Assert.True(VoicevoxAssetPaths.TryResolveVoiceModelDirectory(null, out var resolvedVvm, store));
            Assert.Equal(voiceModelDir, resolvedVvm);
            Assert.True(VoicevoxAssetPaths.TryResolveOpenJtalkDirectory(null, out var resolvedDic, store));
            Assert.Equal(openJtalkRootDir, resolvedDic);

            // Incompatible package format version is ignored.
            store.SetInstalled(AssetPackageIds.TtsVoicevoxNemo, formatVersion: 2, "2.0.0", voiceModelDir);
            var resolvedIncompatible = VoicevoxAssetPaths.TryResolveVoiceModelDirectory(null, out var afterIncompatible, store);
            Assert.True(!resolvedIncompatible || !string.Equals(afterIncompatible, voiceModelDir, StringComparison.OrdinalIgnoreCase));

            var manager = new FakeAssetPackageManager();
            var installedIds = new List<string>();
            using var synth = new VoicevoxNemoSynthesizer(new RecordingLogger(), store, assetDirectory: null);
            using var installer = new VoicevoxVoicePackInstaller(manager, synth);

            manager.OnInstall = (id, progress, _) =>
            {
                installedIds.Add(id);
                var targetDir = id == AssetPackageIds.TtsOpenJtalkDic ? openJtalkRootDir : voiceModelDir;
                var targetVersion = AssetCatalogRegistry.GetDefinition(id).LegacyBaselineVersion;
                progress?.Report(new AssetInstallProgress(id, AssetInstallStage.Downloading, 10, 20));
                progress?.Report(new AssetInstallProgress(id, AssetInstallStage.Verifying, 20, 20));
                progress?.Report(new AssetInstallProgress(id, AssetInstallStage.Extracting, 20, 20));
                store.SetInstalled(id, formatVersion: 1, targetVersion, targetDir);
                progress?.Report(new AssetInstallProgress(id, AssetInstallStage.Completed, 20, 20));
                manager.RaisePackageChanged(id);
                return Task.CompletedTask;
            };

            var stages = new List<VoicePackInstallStage>();
            await installer.InstallAsync(new SyncProgress<VoicePackInstallProgress>(p => stages.Add(p.Stage)));

            Assert.Equal(AssetPackageIds.VoicePackPackageIds, installedIds);
            Assert.Contains(VoicePackInstallStage.Downloading, stages);
            Assert.Contains(VoicePackInstallStage.Verifying, stages);
            Assert.Contains(VoicePackInstallStage.Extracting, stages);
            Assert.Contains(VoicePackInstallStage.Completed, stages);
        }
        finally
        {
            Environment.SetEnvironmentVariable(VoicevoxAssetPaths.EnvironmentVariableName, previousEnv);
        }
    }

    [Fact]
    public void Sign_asset_catalog_script_output_verifies_with_update_signature_verifier()
    {
        var pwsh = FindExecutableOnPath("pwsh");
        if (pwsh is null)
            return;

        var scriptPath = FindRepoFile("scripts", "Sign-AssetCatalog.ps1");
        var catalogPath = Path.Combine(_tempRoot, "catalog.json");
        var privateKeyPath = Path.Combine(_tempRoot, "test-private.pem");
        var sigPath = Path.Combine(_tempRoot, "catalog.json.sig");

        var catalogBytes = Encoding.UTF8.GetBytes("{\"schemaVersion\":1,\"generatedAtUtc\":\"2026-01-01T00:00:00Z\",\"packages\":[]}");
        File.WriteAllBytes(catalogPath, catalogBytes);

        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        File.WriteAllText(privateKeyPath, ecdsa.ExportPkcs8PrivateKeyPem(), new UTF8Encoding(false));
        var publicPem = ecdsa.ExportSubjectPublicKeyInfoPem();
        var keyId = UpdateSignatureVerifier.ComputeKeyId(ecdsa.ExportSubjectPublicKeyInfo());

        var psi = new ProcessStartInfo(pwsh)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add("-NoProfile");
        psi.ArgumentList.Add("-File");
        psi.ArgumentList.Add(scriptPath);
        psi.ArgumentList.Add("-CatalogPath");
        psi.ArgumentList.Add(catalogPath);
        psi.ArgumentList.Add("-PrivateKeyPath");
        psi.ArgumentList.Add(privateKeyPath);
        psi.ArgumentList.Add("-OutputPath");
        psi.ArgumentList.Add(sigPath);

        using var process = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start pwsh.");
        var stdout = process.StandardOutput.ReadToEnd();
        var stderr = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, $"Sign-AssetCatalog.ps1 failed ({process.ExitCode}): {stdout} {stderr}");

        var sigJson = File.ReadAllText(sigPath, Encoding.UTF8);
        var policy = new UpdateTrustPolicy(new Dictionary<string, string>(StringComparer.Ordinal) { [keyId] = publicPem });
        var verifier = new UpdateSignatureVerifier(policy);
        verifier.VerifyDetachedPayloadSignature(catalogBytes, sigJson, AssetCatalogDefaults.DomainPrefix);
    }

    [Fact]
    public void UniDic_installer_recognizes_compatible_store_package_without_bundled_zip()
    {
        var store = new FakeAssetPackageStore(_tempRoot);
        var missingZip = Path.Combine(_tempRoot, "missing-unidic.zip");
        var emptyCache = CreateDirectory("empty-unidic-cache");
        var manifest = new UniDicManifest(
            UniDicAssets.Version,
            UniDicAssets.SourceUrl,
            UniDicAssets.Sha256,
            UniDicAssets.Format,
            UniDicAssets.RequiredRuntimeFiles);

        using var installer = new UniDicDictionaryInstaller(missingZip, emptyCache, manifest, () => null, store);
        Assert.False(installer.IsInstalled);

        var validDic = CreateDirectory("unidic-store-v1");
        foreach (var file in UniDicAssets.RequiredRuntimeFiles)
            File.WriteAllBytes(Path.Combine(validDic, file), [1]);
        File.WriteAllText(Path.Combine(validDic, UniDicAssets.DicrcFileName), $"output-format-type = {UniDicAssets.Format}");

        store.SetInstalled(AssetPackageIds.UniDic, formatVersion: 1, "1.0.0", validDic);
        Assert.True(installer.IsInstalled);

        store.SetInstalled(AssetPackageIds.UniDic, formatVersion: 99, "2.0.0", validDic);
        Assert.False(installer.IsInstalled);
    }

    [Fact]
    public void Package_changed_refreshes_ndlocr_availability_and_voicevox_synthesizer_from_separate_directories()
    {
        var store = new FakeAssetPackageStore(_tempRoot);
        var manager = new FakeAssetPackageManager();
        var ndlDir = CreateNdlocrPackageDirectory("direct-ndlocr-v1");

        var prevNdlEnv = Environment.GetEnvironmentVariable(NdlocrLiteModelAssets.ModelDirEnvironmentVariable);
        var prevTtsEnv = Environment.GetEnvironmentVariable(VoicevoxAssetPaths.EnvironmentVariableName);
        Environment.SetEnvironmentVariable(NdlocrLiteModelAssets.ModelDirEnvironmentVariable, null);
        Environment.SetEnvironmentVariable(VoicevoxAssetPaths.EnvironmentVariableName, null);
        try
        {
            using var availability = new NdlocrLiteModelAvailability(store, manager, modelDirectory: null);
            var ndlChanged = 0;
            availability.AvailabilityChanged += (_, _) => ndlChanged++;

            store.SetInstalled(AssetPackageIds.OcrVerticalNdlocr, formatVersion: 1, "2.0.0", ndlDir);
            manager.RaisePackageChanged(AssetPackageIds.OcrVerticalNdlocr);
            Assert.True(availability.IsAvailable);
            Assert.Equal(ndlDir, availability.GetStatus().ModelDirectory);
            Assert.True(ndlChanged >= 1);

            var vvmDir = CreateDirectory("direct-tts-vvm");
            File.WriteAllBytes(Path.Combine(vvmDir, VoicevoxAssetPaths.NemoVvmFileName), [3]);
            var dicRootDir = CreateDirectory("direct-tts-dic");
            var dicDir = Path.Combine(dicRootDir, VoicevoxAssetPaths.OpenJtalkDicDirectoryName);
            Directory.CreateDirectory(dicDir);
            File.WriteAllBytes(Path.Combine(dicDir, VoicevoxAssetPaths.OpenJtalkSentinelFileName), [4]);

            using var synth = new VoicevoxNemoSynthesizer(new RecordingLogger(), store, manager);
            var synthChanged = 0;
            synth.AvailabilityChanged += (_, _) => synthChanged++;

            store.SetInstalled(AssetPackageIds.TtsVoicevoxNemo, formatVersion: 1, "0.18.0", vvmDir);
            manager.RaisePackageChanged(AssetPackageIds.TtsVoicevoxNemo);

            store.SetInstalled(AssetPackageIds.TtsOpenJtalkDic, formatVersion: 1, "1.11.1", dicRootDir);
            manager.RaisePackageChanged(AssetPackageIds.TtsOpenJtalkDic);

            if (VoicevoxAssetPaths.TryResolveNativeRuntimeDirectory(null, out var nativeDir))
            {
                Assert.True(VoicevoxAssetPaths.TryResolveSplitDirectories(null, store, out var resolvedNative, out var resolvedVvm, out var resolvedDic));
                Assert.Equal(nativeDir, resolvedNative);
                Assert.Equal(vvmDir, resolvedVvm);
                Assert.Equal(dicRootDir, resolvedDic);
                Assert.True(synth.IsAvailable);
                Assert.True(synthChanged >= 1);

                // Updating open_jtalk_dic to a new directory triggers AvailabilityChanged even though n0.vvm is unchanged.
                var dicRootDir2 = CreateDirectory("direct-tts-dic-v2");
                var dicDir2 = Path.Combine(dicRootDir2, VoicevoxAssetPaths.OpenJtalkDicDirectoryName);
                Directory.CreateDirectory(dicDir2);
                File.WriteAllBytes(Path.Combine(dicDir2, VoicevoxAssetPaths.OpenJtalkSentinelFileName), [5]);
                var beforeCount = synthChanged;
                store.SetInstalled(AssetPackageIds.TtsOpenJtalkDic, formatVersion: 1, "1.11.2", dicRootDir2);
                manager.RaisePackageChanged(AssetPackageIds.TtsOpenJtalkDic);
                Assert.True(synthChanged > beforeCount);
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable(NdlocrLiteModelAssets.ModelDirEnvironmentVariable, prevNdlEnv);
            Environment.SetEnvironmentVariable(VoicevoxAssetPaths.EnvironmentVariableName, prevTtsEnv);
        }
    }

    [Fact]
    public void Fallback_catalog_emits_all_ten_packages_with_baseline_versions()
    {
        var fallback = AssetCatalogDefaults.CreateFallbackCatalog();
        Assert.Equal(10, fallback.Packages.Count);
        foreach (var def in AssetCatalogRegistry.All)
        {
            var entry = Assert.Single(fallback.Packages, p => p.Id == def.Id);
            var release = Assert.Single(entry.Releases);
            Assert.Equal(def.SupportedFormatVersion, release.FormatVersion);
            Assert.Equal(def.LegacyBaselineVersion, release.Version);
        }
    }

    [Fact]
    public void Meiki_resolvers_resolve_three_separate_directories_and_engine_tracks_changes_independently()
    {
        var store = new FakeAssetPackageStore(_tempRoot);
        var detectDir = CreateDirectory("meiki-det");
        File.WriteAllBytes(Path.Combine(detectDir, MeikiTextDetector.DetectionModelFileName), [1]);
        var recDir = CreateDirectory("meiki-rec");
        File.WriteAllBytes(Path.Combine(recDir, MeikiOcrInferenceSession.RecModelName), [2]);
        var ppDir = CreateDirectory("ppocrv5");
        File.WriteAllBytes(Path.Combine(ppDir, PpOcrV5LineRecognizer.ModelFileName), [3]);
        File.WriteAllBytes(Path.Combine(ppDir, PpOcrV5LineRecognizer.DictionaryFileName), [4]);

        store.SetInstalled(AssetPackageIds.OcrMeikiDetect, formatVersion: 1, "0.1.0", detectDir);
        store.SetInstalled(AssetPackageIds.OcrMeikiRec, formatVersion: 1, "0.1.0", recDir);
        store.SetInstalled(AssetPackageIds.OcrPpOcrV5, formatVersion: 1, "5.0.0", ppDir);

        var prevEnv = Environment.GetEnvironmentVariable("KOTOBA_MEIKIOCR_MODEL_DIR");
        Environment.SetEnvironmentVariable("KOTOBA_MEIKIOCR_MODEL_DIR", null);
        try
        {
            Assert.Equal(detectDir, MeikiOcrWordRecognizer.ResolveDetectModelDirectory(store));
            Assert.Equal(recDir, MeikiOcrWordRecognizer.ResolveRecModelDirectory(store));
            Assert.Equal(ppDir, MeikiOcrWordRecognizer.ResolvePpOcrV5ModelDirectory(store));

            var manager = new FakeAssetPackageManager();
            var logger = new RecordingLogger();
            var capture = new StubWindowFrameCapture();
            var settings = new FakeSettingsService();

            // Recognizer with owned detector resolves all 3 distinct directories and clears cache on OcrMeikiDetect change.
            using (var recognizer = new MeikiOcrWordRecognizer(
                capture,
                logger,
                settings,
                () => MeikiOcrWordRecognizer.ResolveDetectModelDirectory(store),
                () => MeikiOcrWordRecognizer.ResolveRecModelDirectory(store),
                () => MeikiOcrWordRecognizer.ResolvePpOcrV5ModelDirectory(store),
                sharedDetector: null,
                packageManager: manager))
            {
                Assert.True(recognizer.IsAvailable);
                var frame = new CapturedFrame(1, 1, new byte[4]);
                recognizer.FrameCache.Remember((nint)1, null, frame, []);
                Assert.True(recognizer.FrameCache.HasEntry);

                manager.RaisePackageChanged(AssetPackageIds.OcrMeikiDetect);
                Assert.False(recognizer.FrameCache.HasEntry);
            }

            // Use loader counters on MeikiOcrEngine to prove independent reloads and single-attempt negative caching.
            using var detector = new MeikiTextDetector(
                () => MeikiOcrWordRecognizer.ResolveDetectModelDirectory(store),
                logger: logger,
                packageManager: manager);
            Assert.True(detector.HasRequiredModel());

            var recLoads = 0;
            var ppLoads = 0;
            PpOcrV5LineRecognizer? ppResult = null;
            using var engine = new MeikiOcrEngine(
                () => MeikiOcrWordRecognizer.ResolveRecModelDirectory(store),
                () => MeikiOcrWordRecognizer.ResolvePpOcrV5ModelDirectory(store),
                detector,
                maxBatchSize: 8,
                logger: logger,
                recLoaderOverride: _ => { recLoads++; return true; },
                ppOcrLoaderOverride: _ => { ppLoads++; return ppResult; });
            Assert.True(engine.HasRequiredModels());

            // Initial refresh loads both once.
            Assert.True(engine.RefreshFromStore());
            Assert.Equal(1, recLoads);
            Assert.Equal(1, ppLoads);
            Assert.Equal(recDir, engine.LoadedRecDirectory);
            Assert.Equal(ppDir, engine.LoadedPpOcrDirectory);

            // Repeated refresh with failed/missing PP-OCRv5 (returns null) does NOT retry loading.
            Assert.False(engine.RefreshFromStore());
            Assert.Equal(1, recLoads);
            Assert.Equal(1, ppLoads);

            // Switching ONLY ocr-ppocrv5 invokes pp loader and does NOT invoke rec loader.
            var ppDir2 = CreateDirectory("ppocrv5-v2");
            File.WriteAllBytes(Path.Combine(ppDir2, PpOcrV5LineRecognizer.ModelFileName), [5]);
            File.WriteAllBytes(Path.Combine(ppDir2, PpOcrV5LineRecognizer.DictionaryFileName), [6]);
            store.SetInstalled(AssetPackageIds.OcrPpOcrV5, formatVersion: 1, "5.0.1", ppDir2);
            Assert.Equal(ppDir2, MeikiOcrWordRecognizer.ResolvePpOcrV5ModelDirectory(store));
            Assert.Equal(recDir, MeikiOcrWordRecognizer.ResolveRecModelDirectory(store));
            Assert.True(engine.RefreshFromStore());
            Assert.Equal(1, recLoads);
            Assert.Equal(2, ppLoads);
            Assert.Equal(recDir, engine.LoadedRecDirectory);
            Assert.Equal(ppDir2, engine.LoadedPpOcrDirectory);

            // Switching ONLY ocr-meiki-rec invokes rec loader and does NOT invoke pp loader.
            var recDir2 = CreateDirectory("meiki-rec-v2");
            File.WriteAllBytes(Path.Combine(recDir2, MeikiOcrInferenceSession.RecModelName), [7]);
            store.SetInstalled(AssetPackageIds.OcrMeikiRec, formatVersion: 1, "0.2.0", recDir2);
            Assert.True(engine.RefreshFromStore());
            Assert.Equal(2, recLoads);
            Assert.Equal(2, ppLoads);
            Assert.Equal(recDir2, engine.LoadedRecDirectory);
            Assert.Equal(ppDir2, engine.LoadedPpOcrDirectory);

            // Deleting rec drops back from store dir to legacy fallback; an engine pointed at an empty rec dir reports unavailable while detect stays true.
            var emptyRecDir = CreateDirectory("meiki-rec-empty");
            store.DeletePackage(AssetPackageIds.OcrMeikiRec);
            Assert.NotEqual(recDir2, MeikiOcrWordRecognizer.ResolveRecModelDirectory(store));
            Assert.True(detector.HasRequiredModel());
            using var missingRecEngine = new MeikiOcrEngine(
                () => emptyRecDir,
                () => MeikiOcrWordRecognizer.ResolvePpOcrV5ModelDirectory(store),
                detector,
                logger: logger);
            Assert.False(missingRecEngine.HasRequiredModels());
        }
        finally
        {
            Environment.SetEnvironmentVariable("KOTOBA_MEIKIOCR_MODEL_DIR", prevEnv);
        }
    }

    [Fact]
    public void Meiki_recognizer_with_no_shared_detector_disposes_and_unsubscribes_owned_detector()
    {
        var manager = new FakeAssetPackageManager();
        var logger = new RecordingLogger();
        var settings = new FakeSettingsService();
        var capture = new StubWindowFrameCapture();
        var emptyDir = CreateDirectory("owned-detector-empty");

        var recognizer = new MeikiOcrWordRecognizer(
            capture, logger, settings, () => emptyDir, () => emptyDir, () => emptyDir, sharedDetector: null, packageManager: manager);
        Assert.False(recognizer.IsAvailable);
        recognizer.RefreshFromStore();
        recognizer.Reload();
        recognizer.Dispose();
        Assert.Equal(0, manager.SubscriberCount);
    }

    private string CreateDirectory(string name)
    {
        var path = Path.Combine(_tempRoot, name);
        Directory.CreateDirectory(path);
        return path;
    }

    private string CreateNdlocrPackageDirectory(string name)
    {
        var dir = CreateDirectory(name);
        foreach (var file in NdlocrLiteModelAssets.RequiredModelFiles)
            File.WriteAllBytes(Path.Combine(dir, file), [1, 2, 3]);
        return dir;
    }

    private string CreateMinimalJmdictDb(string fileName, string headword, string gloss)
    {
        var dbPath = Path.Combine(_tempRoot, fileName);
        using var conn = new SqliteConnection($"Data Source={dbPath};Pooling=False");
        conn.Open();
        using var cmd = conn.CreateCommand();
        var sensesJson = $$"""[{"glosses":["{{gloss}}"],"partsOfSpeech":[]}]""";
        cmd.CommandText = $"""
            CREATE TABLE entries(id INTEGER PRIMARY KEY, headword TEXT, reading TEXT, readings TEXT, senses TEXT);
            CREATE TABLE kanji(form TEXT, entry_id INTEGER);
            CREATE TABLE reading(form TEXT, entry_id INTEGER);
            INSERT INTO entries VALUES(1, '{headword}', '{headword}', NULL, '{sensesJson}');
            INSERT INTO kanji VALUES('{headword}', 1);
            INSERT INTO reading VALUES('{headword}', 1);
            """;
        cmd.ExecuteNonQuery();
        return dbPath;
    }

    private string CreateMinimalPitchDb(string fileName, string surface, string reading, string positions)
    {
        var dbPath = Path.Combine(_tempRoot, fileName);
        using var conn = new SqliteConnection($"Data Source={dbPath};Pooling=False");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"""
            CREATE TABLE entries(surface TEXT, reading TEXT, positions TEXT);
            INSERT INTO entries VALUES('{surface}', '{reading}', '{positions}');
            """;
        cmd.ExecuteNonQuery();
        return dbPath;
    }

    private static string? FindExecutableOnPath(string name)
    {
        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (var candidate in new[] { Path.Combine(dir, name), Path.Combine(dir, name + ".exe") })
            {
                if (File.Exists(candidate))
                    return candidate;
            }
        }
        return null;
    }

    private static string FindRepoFile(params string[] segments)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, ".git")) || File.Exists(Path.Combine(dir.FullName, ".git")))
                return Path.Combine([dir.FullName, .. segments]);
        }
        throw new InvalidOperationException("Could not locate repository root.");
    }

    private sealed class FakeAssetPackageStore(string rootDirectory) : IAssetPackageStore
    {
        private readonly Dictionary<string, InstalledAssetPackage> _items = new(StringComparer.Ordinal);

        public string RootDirectory { get; } = rootDirectory;

        public void SetInstalled(string id, int formatVersion, string version, string directoryPath)
            => _items[id] = new InstalledAssetPackage(id, formatVersion, version, "0000", 1, DateTimeOffset.UtcNow, directoryPath);

        public InstalledAssetPackage? GetInstalled(string packageId)
            => _items.TryGetValue(packageId, out var pkg) ? pkg : null;

        public IReadOnlyDictionary<string, InstalledAssetPackage> GetAllInstalled() => _items;

        public string? ResolveActiveDirectory(string packageId) => GetInstalled(packageId)?.DirectoryPath;

        public void CommitStagedPackage(string packageId, int formatVersion, string version, string sha256, long sizeBytes, string stagingDirectoryPath)
            => SetInstalled(packageId, formatVersion, version, stagingDirectoryPath);

        public void DeletePackage(string packageId) => _items.Remove(packageId);

        public int CleanupInactiveVersions() => 0;
    }

    private sealed class FakeAssetPackageManager : IAssetPackageManager
    {
        public event EventHandler<string>? PackageChanged;

        public event EventHandler? CatalogRefreshed
        {
            add { }
            remove { }
        }

        public int SubscriberCount => PackageChanged?.GetInvocationList().Length ?? 0;

        public Func<string, IProgress<AssetInstallProgress>?, CancellationToken, Task>? OnInstall { get; set; }

        public void RaisePackageChanged(string packageId) => PackageChanged?.Invoke(this, packageId);

        public IReadOnlyList<AssetPackageStatus> GetStatuses() => [];

        public AssetPackageStatus GetStatus(string packageId)
            => new(AssetCatalogRegistry.GetDefinition(packageId), AssetPackageState.NotInstalled, null, null);

        public Task<AssetCatalog> RefreshCatalogAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(AssetCatalogDefaults.CreateFallbackCatalog());

        public Task InstallCoreBundleAsync(IProgress<CoreBundleInstallProgress>? progress = null, CancellationToken cancellationToken = default)
            => Task.CompletedTask;

        public Task InstallOrUpgradePackageAsync(string packageId, IProgress<AssetInstallProgress>? progress = null, CancellationToken cancellationToken = default)
            => OnInstall is not null ? OnInstall(packageId, progress, cancellationToken) : Task.CompletedTask;

        public Task UninstallOptionalPackageAsync(string packageId, CancellationToken cancellationToken = default)
            => Task.CompletedTask;
    }

    private sealed class RecordingLogger : ILogger
    {
        public List<string> Warnings { get; } = [];

        public void Log(LogLevel level, Exception? exception, string messageTemplate, params object?[] args)
        {
            if (level == LogLevel.Warning)
                Warnings.Add(string.Format(System.Globalization.CultureInfo.InvariantCulture, messageTemplate, args));
        }
    }

    private sealed class FakeSettingsService : ISettingsService
    {
        public string? GetValue(string key) => null;
        public void SetValue(string key, string? value) { }
        public IReadOnlyDictionary<string, string?> GetSnapshot(IEnumerable<string> keys)
            => keys.ToDictionary(k => k, _ => (string?)null, StringComparer.Ordinal);
        public bool TryUpdate(IReadOnlyDictionary<string, string?> expected, IReadOnlyDictionary<string, string?> changes) => true;
    }

    private sealed class StubWindowFrameCapture : IWindowFrameCapture
    {
        public Task<CapturedFrame> CaptureAsync(WindowTarget target, CancellationToken cancellationToken = default, ScreenRect? region = null)
            => Task.FromException<CapturedFrame>(new NotSupportedException());
        public void Stop() { }
    }

    private sealed class SyncProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }
}
