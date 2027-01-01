using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using KotobaSenpai.Core.Errors;
using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.Logging;
using KotobaSenpai.Core.Ocr;
using KotobaSenpai.Core.Settings;
using KotobaSenpai.Core.TargetWindow;
using KotobaSenpai.Platform.Windows;
using KotobaSenpai.Platform.Windows.Capture;
using KotobaSenpai.Platform.Windows.Ocr;
using KotobaSenpai.Platform.Windows.Ocr.MeikiOcr;
using KotobaSenpai.Platform.Windows.Ocr.NdlocrLite;

namespace KotobaSenpai.Platform.Windows.Tests;

public sealed class NdlocrLiteAdapterTests
{
    [Fact]
    public void Missing_model_directory_reports_all_required_files_and_license_attribution()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"kotoba-ndlocr-missing-{Guid.NewGuid():N}");
        var status = NdlocrLiteModelAssets.CheckAvailability(tempDir);

        Assert.False(status.IsAvailable);
        Assert.Equal(3, status.MissingFiles.Count);
        Assert.Contains(NdlocrLiteModelAssets.DetectionModelFileName, status.MissingFiles);
        Assert.Contains(NdlocrLiteModelAssets.RecognitionModel100FileName, status.MissingFiles);
        Assert.Contains(NdlocrLiteModelAssets.CharsetFileName, status.MissingFiles);

        var guidance = status.BuildSetupGuidance();
        Assert.Contains(NdlocrLiteModelAssets.ModelDirEnvironmentVariable, guidance, StringComparison.Ordinal);
        Assert.Contains("CC BY 4.0", guidance, StringComparison.Ordinal);
        Assert.Contains("DINOv3", guidance, StringComparison.Ordinal);
    }

    [Fact]
    public void ResolveModelDirectory_prefers_explicit_then_env_var_then_user_fallback()
    {
        var previousEnv = Environment.GetEnvironmentVariable(NdlocrLiteModelAssets.ModelDirEnvironmentVariable);
        var explicitDir = Path.Combine(Path.GetTempPath(), $"kotoba-ndlocr-explicit-{Guid.NewGuid():N}");
        var envDir = Path.Combine(Path.GetTempPath(), $"kotoba-ndlocr-env-{Guid.NewGuid():N}");
        try
        {
            Environment.SetEnvironmentVariable(NdlocrLiteModelAssets.ModelDirEnvironmentVariable, envDir);
            Assert.Equal(Path.GetFullPath(explicitDir), NdlocrLiteModelAssets.ResolveModelDirectory(explicitDir));
            Assert.Equal(Path.GetFullPath(envDir), NdlocrLiteModelAssets.ResolveModelDirectory());

            Environment.SetEnvironmentVariable(NdlocrLiteModelAssets.ModelDirEnvironmentVariable, null);
            var resolved = NdlocrLiteModelAssets.ResolveModelDirectory();
            Assert.True(
                string.Equals(resolved, NdlocrLiteModelAssets.BundledDirectory, StringComparison.OrdinalIgnoreCase)
                || string.Equals(resolved, NdlocrLiteModelAssets.UserInstallDirectory, StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            Environment.SetEnvironmentVariable(NdlocrLiteModelAssets.ModelDirEnvironmentVariable, previousEnv);
        }
    }

    [Fact]
    public async Task Recognizer_fails_gracefully_with_OcrModelMissing_when_weights_are_absent_and_respects_cancellation()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"kotoba-ndlocr-absent-{Guid.NewGuid():N}");
        using var recognizer = new NdlocrLiteWordRecognizer(new StubCapture(), modelDirectory: tempDir);
        var target = new WindowTarget(new WindowHandle(new nint(1)), "Novel", new ScreenRect(0, 0, 800, 600));

        Assert.False(recognizer.GetModelStatus().IsAvailable);
        var ex = await Assert.ThrowsAsync<WindowsPlatformException>(
            () => recognizer.RecognizeAsync(Guid.NewGuid(), target));

        Assert.Equal(ErrorCodes.OcrModelMissing, ex.ErrorCode);
        Assert.Contains("CC BY 4.0", ex.Message, StringComparison.Ordinal);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(
            () => recognizer.RecognizeAsync(Guid.NewGuid(), target, cts.Token));
    }

    [Fact]
    public async Task RoutingWindowWordRecognizer_switches_between_auto_horizontal_and_vertical_and_disposes_children()
    {
        var horizontal = new DisposableStubRecognizer("横");
        var vertical = new DisposableStubRecognizer("縦");
        var mode = OcrOrientationMode.Horizontal;
        var router = new RoutingWindowWordRecognizer(horizontal, vertical, () => mode, ownsChildren: true);
        var target = new WindowTarget(new WindowHandle(new nint(1)), "Game", new ScreenRect(0, 0, 400, 400));

        var hResult = await router.RecognizeAsync(Guid.NewGuid(), target);
        mode = OcrOrientationMode.Vertical;
        var vResult = await router.RecognizeAsync(Guid.NewGuid(), target);
        mode = OcrOrientationMode.Auto;
        var autoResult = await router.RecognizeAsync(Guid.NewGuid(), target);
        router.Dispose();

        Assert.Equal("横", hResult.Lines[0].Text);
        Assert.Equal("縦", vResult.Lines[0].Text);
        Assert.Equal("横", autoResult.Lines[0].Text);
        Assert.Equal(2, horizontal.CallCount);
        Assert.Equal(1, vertical.CallCount);
        Assert.True(horizontal.Disposed);
        Assert.True(vertical.Disposed);
    }

    [Fact]
    public async Task RoutingWindowWordRecognizer_auto_mode_falls_back_to_vertical_only_when_horizontal_is_empty_and_vertical_is_available()
    {
        var emptyHorizontal = new DisposableStubRecognizer(null);
        var vertical = new DisposableStubRecognizer("縦", TextOrientation.Vertical);
        var verticalAvailable = true;
        using var router = new RoutingWindowWordRecognizer(
            emptyHorizontal,
            vertical,
            () => OcrOrientationMode.Auto,
            ownsChildren: false,
            isVerticalAvailable: () => verticalAvailable);
        var target = new WindowTarget(new WindowHandle(new nint(2)), "Novel", new ScreenRect(0, 0, 400, 400));

        var vResult = await router.RecognizeAsync(Guid.NewGuid(), target);
        Assert.Equal("縦", vResult.Lines[0].Text);
        Assert.Equal(TextOrientation.Vertical, vResult.Lines[0].Orientation);
        Assert.Equal(1, emptyHorizontal.CallCount);
        Assert.Equal(1, vertical.CallCount);

        verticalAvailable = false;
        var unavailableResult = await router.RecognizeAsync(Guid.NewGuid(), target);
        Assert.Empty(unavailableResult.Lines);
        Assert.Equal(2, emptyHorizontal.CallCount);
        Assert.Equal(1, vertical.CallCount);

        // Even if availability flips false mid-call with OcrModelMissing, Auto mode degrades gracefully to horizontal result.
        verticalAvailable = true;
        var missingVertical = new MissingModelStubRecognizer();
        using var gracefulRouter = new RoutingWindowWordRecognizer(
            emptyHorizontal,
            missingVertical,
            () => OcrOrientationMode.Auto,
            isVerticalAvailable: () => true);
        var degraded = await gracefulRouter.RecognizeAsync(Guid.NewGuid(), target);
        Assert.Empty(degraded.Lines);
    }

    [Fact]
    public async Task RoutingWindowWordRecognizer_auto_mode_respects_cancellation_and_disposal()
    {
        var horizontal = new DisposableStubRecognizer("横");
        var router = new RoutingWindowWordRecognizer(horizontal, null, () => OcrOrientationMode.Auto);
        var target = new WindowTarget(new WindowHandle(new nint(3)), "Game", new ScreenRect(0, 0, 400, 400));

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => router.RecognizeAsync(Guid.NewGuid(), target, cts.Token));

        router.Dispose();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => router.RecognizeAsync(Guid.NewGuid(), target));
    }

    [Fact]
    public void MeikiTextDetector_validates_threshold_and_reports_missing_detection_model()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"kotoba-meiki-det-missing-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => new MeikiTextDetector(tempDir, detectionThreshold: -0.1f));
            Assert.Throws<ArgumentOutOfRangeException>(() => new MeikiTextDetector(tempDir, detectionThreshold: 1.1f));
            Assert.Throws<ArgumentOutOfRangeException>(() => new MeikiTextDetector(tempDir, detectionThreshold: float.NaN));

            var ex = Assert.Throws<WindowsPlatformException>(() => new MeikiTextDetector(tempDir));
            Assert.Equal(ErrorCodes.OcrModelMissing, ex.ErrorCode);
            Assert.Contains(MeikiTextDetector.DetectionModelFileName, ex.Message, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void TextBoxOrientationDetector_filters_blank_boxes_and_forwards_raw_boxes_for_reuse()
    {
        Assert.Throws<ArgumentNullException>(() => new TextBoxOrientationDetector(null!));

        const int width = 240;
        const int height = 240;
        var frame = new CapturedFrame(width, height, new byte[width * height * 4], 1L);
        var ambiguousBox = new ScreenRect(10, 60, 100, 120); // 1.2x height/width <= 1.25 threshold
        IReadOnlyList<ScreenRect> rawBoxes =
        [
            new ScreenRect(10, 10, 160, 32), // horizontal
            new ScreenRect(180, 10, 32, 180), // vertical
            ambiguousBox,
            default, // degenerate zero-sized box
        ];
        var boxDetector = new StubTextBoxDetector(rawBoxes);
        var scannedBoxes = new List<ScreenRect>();
        var detector = new TextBoxOrientationDetector(
            boxDetector,
            textPresencePredicate: (_, box) =>
            {
                scannedBoxes.Add(box);
                return box.Width > box.Height;
            });

        Assert.Throws<ArgumentNullException>(() => detector.DetectOrientation(null!));

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => detector.DetectOrientation(frame, cts.Token));

        var probe = detector.DetectOrientation(frame);
        Assert.Equal(TextOrientation.Horizontal, probe.Orientation);
        Assert.Equal(rawBoxes, probe.PreDetectedTextBoxes);
        Assert.DoesNotContain(ambiguousBox, scannedBoxes);
        Assert.DoesNotContain(default(ScreenRect), scannedBoxes);
        Assert.Equal(2, scannedBoxes.Count);

        // Blank boxes rejected by the default pixel text-presence filter fall back to Vertical recall net.
        var defaultDetector = new TextBoxOrientationDetector(boxDetector);
        var blankProbe = defaultDetector.DetectOrientation(frame);
        Assert.Equal(TextOrientation.Vertical, blankProbe.Orientation);
        Assert.Equal(rawBoxes, blankProbe.PreDetectedTextBoxes);
    }

    [Fact]
    public async Task RoutingWindowWordRecognizer_decoupled_single_capture_shares_boxes_caches_and_handles_missing_vertical_gracefully()
    {
        const int width = 400;
        const int height = 400;
        var pixels = new byte[width * height * 4];
        var capture = new CountingFrameCapture(width, height, pixels);
        var latestFrame = new LatestRecognizedFrame();
        var target = new WindowTarget(new WindowHandle(new nint(10)), "Decoupled", new ScreenRect(0, 0, width, height));
        IReadOnlyList<ScreenRect> preBoxes = [new ScreenRect(20, 20, 200, 40)];

        var horizontal = new StubCapturedRecognizer("横", TextOrientation.Horizontal, latestFrame);
        var vertical = new StubCapturedRecognizer("縦", TextOrientation.Vertical, latestFrame);
        var orientationDetector = new StubOrientationDetector(TextOrientation.Horizontal, preBoxes);

        // 1. Horizontal probe forwards PreDetectedTextBoxes with a single capture.
        using var router = new RoutingWindowWordRecognizer(
            horizontal,
            vertical,
            () => OcrOrientationMode.Auto,
            ownsChildren: false,
            capture: capture,
            latestRecognizedFrame: latestFrame,
            orientationDetector: orientationDetector);

        var first = await router.RecognizeAsync(Guid.NewGuid(), target);
        Assert.Equal("横", first.Lines[0].Text);
        Assert.Equal(1, capture.CaptureCount);
        Assert.Equal(1, orientationDetector.CallCount);
        Assert.Equal(1, horizontal.CapturedCallCount);
        Assert.Equal(0, vertical.CapturedCallCount);
        Assert.Equal(preBoxes, horizontal.LastPreDetectedBoxes);
        Assert.NotNull(latestFrame.Current);

        // 2. Identical second frame hits auto cache without re-running detector or recognizer, and updates LatestRecognizedFrame.
        latestFrame.Clear();
        var second = await router.RecognizeAsync(Guid.NewGuid(), target);
        Assert.Equal("横", second.Lines[0].Text);
        Assert.Equal(1, orientationDetector.CallCount);
        Assert.Equal(1, horizontal.CapturedCallCount);
        Assert.NotNull(latestFrame.Current);

        // 3. Vertical probe passes null PreDetectedTextBoxes and bypasses horizontal recognizer.
        var vPixels = Enumerable.Repeat((byte)255, width * height * 4).ToArray();
        var vCapture = new CountingFrameCapture(width, height, vPixels);
        var vOrientation = new StubOrientationDetector(TextOrientation.Vertical, preBoxes);
        var vHorizontal = new StubCapturedRecognizer("横", TextOrientation.Horizontal);
        var vVertical = new StubCapturedRecognizer("縦", TextOrientation.Vertical);
        using var vRouter = new RoutingWindowWordRecognizer(
            vHorizontal,
            vVertical,
            () => OcrOrientationMode.Auto,
            ownsChildren: false,
            capture: vCapture,
            orientationDetector: vOrientation);

        var vResult = await vRouter.RecognizeAsync(Guid.NewGuid(), target);
        Assert.Equal("縦", vResult.Lines[0].Text);
        Assert.Equal(1, vVertical.CapturedCallCount);
        Assert.Equal(0, vHorizontal.CapturedCallCount);
        Assert.Null(vVertical.LastPreDetectedBoxes);

        // 4. Vertical OcrModelMissing degrades to horizontal with PreDetectedTextBoxes and skips auto cache so next call retries vertical.
        var fCapture = new CountingFrameCapture(width, height, vPixels);
        var fOrientation = new StubOrientationDetector(TextOrientation.Vertical, preBoxes);
        var fHorizontal = new StubCapturedRecognizer("横", TextOrientation.Horizontal);
        var fVertical = new StubCapturedRecognizer("縦", TextOrientation.Vertical) { ThrowMissingOnFirstCall = true };
        using var fRouter = new RoutingWindowWordRecognizer(
            fHorizontal,
            fVertical,
            () => OcrOrientationMode.Auto,
            ownsChildren: false,
            capture: fCapture,
            orientationDetector: fOrientation);

        var degraded = await fRouter.RecognizeAsync(Guid.NewGuid(), target);
        Assert.Equal("横", degraded.Lines[0].Text);
        Assert.Equal(preBoxes, fHorizontal.LastPreDetectedBoxes);
        Assert.Equal(1, fVertical.CapturedCallCount);

        var recovered = await fRouter.RecognizeAsync(Guid.NewGuid(), target);
        Assert.Equal("縦", recovered.Lines[0].Text);
        Assert.Equal(2, fVertical.CapturedCallCount);

        // 5. ICapturedFrameWordRecognizer.IsAvailable == false bypasses orientation detector cleanly without explicit callback.
        var unavailableDetector = new StubOrientationDetector(TextOrientation.Vertical, preBoxes);
        var unavailableHorizontal = new StubCapturedRecognizer("横", TextOrientation.Horizontal);
        var unavailableVertical = new StubCapturedRecognizer("縦", TextOrientation.Vertical) { IsAvailable = false };
        using var uRouter = new RoutingWindowWordRecognizer(
            unavailableHorizontal,
            unavailableVertical,
            () => OcrOrientationMode.Auto,
            ownsChildren: false,
            capture: capture,
            orientationDetector: unavailableDetector);

        var uResult = await uRouter.RecognizeAsync(Guid.NewGuid(), target);
        Assert.Equal("横", uResult.Lines[0].Text);
        Assert.Equal(0, unavailableDetector.CallCount);
        Assert.Equal(1, unavailableHorizontal.AsyncCallCount);

        // 6. Dispose with ownsChildren disposes horizontal, vertical, and disposable orientation detector once.
        var ownedH = new StubCapturedRecognizer("横", TextOrientation.Horizontal);
        var ownedV = new StubCapturedRecognizer("縦", TextOrientation.Vertical);
        var ownedD = new StubOrientationDetector(TextOrientation.Horizontal, preBoxes);
        var ownedRouter = new RoutingWindowWordRecognizer(
            ownedH, ownedV, () => OcrOrientationMode.Auto, ownsChildren: true, orientationDetector: ownedD);
        ownedRouter.Dispose();
        ownedRouter.Dispose();
        Assert.Equal(1, ownedH.DisposeCount);
        Assert.Equal(1, ownedV.DisposeCount);
        Assert.Equal(1, ownedD.DisposeCount);
    }

    [Fact]
    public async Task NdlocrLiteModelInstaller_handles_sha256_mismatch_http_error_and_cancellation_without_polluting_target()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"kotoba-ndlocr-inst-{Guid.NewGuid():N}");
        var targetDir = Path.Combine(tempRoot, "ndlocr-lite");
        try
        {
            var availability = new NdlocrLiteModelAvailability(targetDir);

            // 1. SHA-256 mismatch leaves target absent and cleans up temp/staging directories.
            using var mismatchClient = new HttpClient(new StubHandler(_ =>
                new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3, 4]) }));
            using var mismatchInstaller = new NdlocrLiteModelInstaller(mismatchClient, availability, targetDirectory: targetDir);
            await Assert.ThrowsAsync<InvalidDataException>(() => mismatchInstaller.InstallAsync(null));
            Assert.False(Directory.Exists(targetDir));
            Assert.Empty(Directory.GetDirectories(tempRoot));

            // 2. HTTP 500 cleans up temp/staging directories.
            using var errorClient = new HttpClient(new StubHandler(_ =>
                new HttpResponseMessage(HttpStatusCode.InternalServerError)));
            using var errorInstaller = new NdlocrLiteModelInstaller(errorClient, availability, targetDirectory: targetDir);
            await Assert.ThrowsAsync<HttpRequestException>(() => errorInstaller.InstallAsync(null));
            Assert.False(Directory.Exists(targetDir));
            Assert.Empty(Directory.GetDirectories(tempRoot));

            // 3. Cancellation cleans up temp/staging directories.
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            using var cancelInstaller = new NdlocrLiteModelInstaller(errorClient, availability, targetDirectory: targetDir);
            await Assert.ThrowsAsync<OperationCanceledException>(() => cancelInstaller.InstallAsync(null, cts.Token));
            Assert.False(Directory.Exists(targetDir));
            Assert.Empty(Directory.GetDirectories(tempRoot));
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task NdlocrLiteModelInstaller_is_side_effect_free_rejects_oversized_downloads_and_checks_existing_hashes()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"kotoba-ndlocr-guards-{Guid.NewGuid():N}");
        var targetDir = Path.Combine(tempRoot, "ndlocr-lite");
        try
        {
            var availability = new NdlocrLiteModelAvailability(targetDir);
            var changedCount = 0;
            availability.AvailabilityChanged += (_, _) => changedCount++;

            using var unusedClient = new HttpClient(new StubHandler(_ =>
                new HttpResponseMessage(HttpStatusCode.InternalServerError)));
            using var installer = new NdlocrLiteModelInstaller(unusedClient, availability, targetDirectory: targetDir);

            // 1. IsInstalled getter must be side-effect-free and never fire AvailabilityChanged.
            Directory.CreateDirectory(targetDir);
            foreach (var asset in NdlocrLiteModelAssets.RequiredAssets)
                File.WriteAllBytes(Path.Combine(targetDir, asset.FileName), [9, 8, 7]);

            Assert.False(installer.IsInstalled);
            Assert.Equal(0, changedCount);

            // Explicit RefreshAvailability updates cached state and fires AvailabilityChanged once.
            Assert.True(availability.RefreshAvailability().IsAvailable);
            Assert.True(installer.IsInstalled);
            Assert.Equal(1, changedCount);

            // 2. Corrupt existing files must NOT short-circuit InstallAsync; HTTP download must be invoked.
            var downloadRequests = 0;
            using var countingClient = new HttpClient(new StubHandler(_ =>
            {
                downloadRequests++;
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3]) };
            }));
            using var recheckInstaller = new NdlocrLiteModelInstaller(countingClient, availability, targetDirectory: targetDir);
            await Assert.ThrowsAsync<InvalidDataException>(() => recheckInstaller.InstallAsync(null));
            Assert.True(downloadRequests > 0, "Expected InstallAsync to re-download corrupt existing required files.");

            // 3. Declared Content-Length exceeding asset MaxBytes is rejected before saving.
            var oversizedTarget = Path.Combine(tempRoot, "oversized");
            var oversizedAvailability = new NdlocrLiteModelAvailability(oversizedTarget);
            using var declaredOversizedClient = new HttpClient(new StubHandler(_ =>
            {
                var content = new ByteArrayContent([]);
                content.Headers.ContentLength = NdlocrLiteModelAssets.DefaultMaxModelBytes + 1;
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
            }));
            using var declaredOversizedInstaller = new NdlocrLiteModelInstaller(
                declaredOversizedClient, oversizedAvailability, targetDirectory: oversizedTarget);
            await Assert.ThrowsAsync<InvalidDataException>(() => declaredOversizedInstaller.InstallAsync(null));
            Assert.False(Directory.Exists(oversizedTarget));
            Assert.Single(Directory.GetDirectories(tempRoot)); // Only targetDir remains.

            // 4. Streaming body without Content-Length exceeding asset MaxBytes is rejected while reading.
            using var streamedOversizedClient = new HttpClient(new StubHandler(_ =>
                new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StreamContent(new RepeatedByteStream(NdlocrLiteModelAssets.DefaultMaxModelBytes + 1024)),
                }));
            using var streamedOversizedInstaller = new NdlocrLiteModelInstaller(
                streamedOversizedClient, oversizedAvailability, targetDirectory: oversizedTarget);
            await Assert.ThrowsAsync<InvalidDataException>(() => streamedOversizedInstaller.InstallAsync(null));
            Assert.False(Directory.Exists(oversizedTarget));
            Assert.Single(Directory.GetDirectories(tempRoot));
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task NdlocrLiteModelInstaller_respects_cancellation_when_target_files_exist()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"kotoba-ndlocr-cancel-existing-{Guid.NewGuid():N}");
        var targetDir = Path.Combine(tempRoot, "ndlocr-lite");
        try
        {
            Directory.CreateDirectory(targetDir);
            foreach (var asset in NdlocrLiteModelAssets.RequiredAssets)
                File.WriteAllBytes(Path.Combine(targetDir, asset.FileName), [1, 2, 3, 4]);

            var httpCalls = 0;
            using var client = new HttpClient(new StubHandler(_ =>
            {
                httpCalls++;
                return new HttpResponseMessage(HttpStatusCode.InternalServerError);
            }));

            var availability = new NdlocrLiteModelAvailability(targetDir);
            using var installer = new NdlocrLiteModelInstaller(client, availability, targetDirectory: targetDir);
            using var cts = new CancellationTokenSource();
            cts.Cancel();

            await Assert.ThrowsAsync<OperationCanceledException>(() => installer.InstallAsync(null, cts.Token));
            Assert.Equal(0, httpCalls);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task NdlocrLiteModelInstaller_serializes_concurrent_installs_and_downloads_each_asset_once()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"kotoba-ndlocr-concurrent-{Guid.NewGuid():N}");
        var targetDir = Path.Combine(tempRoot, "ndlocr-lite");
        try
        {
            var (assets, payloadsByUrl) = CreateSyntheticRequiredAssets();
            var requestCount = 0;
            var activeRequests = 0;
            var maxActiveRequests = 0;
            var firstDownloadEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseFirstDownload = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            using var client = new HttpClient(new AsyncStubHandler(async (req, ct) =>
            {
                var currentActive = Interlocked.Increment(ref activeRequests);
                UpdateMax(ref maxActiveRequests, currentActive);
                try
                {
                    if (Interlocked.Increment(ref requestCount) == 1)
                    {
                        firstDownloadEntered.TrySetResult();
                        await releaseFirstDownload.Task.WaitAsync(ct).ConfigureAwait(false);
                    }

                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new ByteArrayContent(payloadsByUrl[req.RequestUri!.AbsoluteUri]),
                    };
                }
                finally
                {
                    Interlocked.Decrement(ref activeRequests);
                }
            }));

            var availability = new NdlocrLiteModelAvailability(targetDir);
            using var installerA = new NdlocrLiteModelInstaller(client, availability, logger: null, targetDirectory: targetDir, assets);
            using var installerB = new NdlocrLiteModelInstaller(client, availability, logger: null, targetDirectory: targetDir, assets);

            var call1 = installerA.InstallAsync(null);
            await firstDownloadEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

            // Concurrent callers on both the same installer instance and a second instance targeting the same directory.
            var call2 = installerA.InstallAsync(null);
            var call3 = installerB.InstallAsync(null);
            releaseFirstDownload.TrySetResult();

            await Task.WhenAll(call1, call2, call3).WaitAsync(TimeSpan.FromSeconds(10));

            Assert.Equal(assets.Count, Volatile.Read(ref requestCount));
            Assert.Equal(1, Volatile.Read(ref maxActiveRequests));
            Assert.True(installerA.IsInstalled);
            Assert.True(installerB.IsInstalled);
            Assert.Single(Directory.GetDirectories(tempRoot));
            foreach (var asset in assets)
            {
                var path = Path.Combine(targetDir, asset.FileName);
                Assert.True(File.Exists(path));
                Assert.Equal(asset.Sha256, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))), ignoreCase: true);
            }
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task NdlocrLiteModelInstaller_recovers_verified_backup_and_sweeps_orphaned_temp_dirs_without_redownloading()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"kotoba-ndlocr-recover-{Guid.NewGuid():N}");
        var targetDir = Path.Combine(tempRoot, "ndlocr-lite");
        try
        {
            var (assets, payloadsByUrl) = CreateSyntheticRequiredAssets();
            var backupDir = Path.Combine(tempRoot, $"ndlocr-backup-{Guid.NewGuid():N}");
            var staleDownloadDir = Path.Combine(tempRoot, $"ndlocr-download-{Guid.NewGuid():N}");
            var staleStagingDir = Path.Combine(tempRoot, $"ndlocr-staging-{Guid.NewGuid():N}");
            var otherTargetHash = "0011223344556677";
            var otherTargetTempDir = Path.Combine(tempRoot, $"ndlocr-download-{otherTargetHash}-{Guid.NewGuid():N}");

            Directory.CreateDirectory(backupDir);
            foreach (var asset in assets)
                File.WriteAllBytes(Path.Combine(backupDir, asset.FileName), payloadsByUrl[asset.DownloadUrl]);
            Directory.CreateDirectory(staleDownloadDir);
            File.WriteAllBytes(Path.Combine(staleDownloadDir, "partial.bin"), [1, 2, 3]);
            Directory.CreateDirectory(staleStagingDir);
            Directory.CreateDirectory(otherTargetTempDir);

            var httpCalls = 0;
            using var client = new HttpClient(new StubHandler(_ =>
            {
                Interlocked.Increment(ref httpCalls);
                return new HttpResponseMessage(HttpStatusCode.InternalServerError);
            }));

            var availability = new NdlocrLiteModelAvailability(targetDir);
            using var installer = new NdlocrLiteModelInstaller(client, availability, logger: null, targetDirectory: targetDir, assets);

            await installer.InstallAsync(null);

            Assert.Equal(0, Volatile.Read(ref httpCalls));
            Assert.True(installer.IsInstalled);
            Assert.True(Directory.Exists(targetDir));
            Assert.False(Directory.Exists(backupDir));
            Assert.False(Directory.Exists(staleDownloadDir));
            Assert.False(Directory.Exists(staleStagingDir));
            Assert.True(Directory.Exists(otherTargetTempDir), "Temp directory belonging to a different target hash must not be swept.");

            foreach (var asset in assets)
            {
                var path = Path.Combine(targetDir, asset.FileName);
                Assert.True(File.Exists(path));
                Assert.Equal(asset.Sha256, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))), ignoreCase: true);
            }
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task NdlocrLiteModelInstaller_dispose_is_idempotent_and_rejects_subsequent_install()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"kotoba-ndlocr-dispose-{Guid.NewGuid():N}");
        using var client = new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)));
        var availability = new NdlocrLiteModelAvailability(tempDir);
        var installer = new NdlocrLiteModelInstaller(client, availability, targetDirectory: tempDir);

        installer.Dispose();
        installer.Dispose();

        await Assert.ThrowsAsync<ObjectDisposedException>(() => installer.InstallAsync(null));
    }

    [Fact]
    public async Task NdlocrLiteModelInstaller_dispose_cancels_active_and_queued_waiters_without_hanging()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"kotoba-ndlocr-dispose-race-{Guid.NewGuid():N}");
        var targetDir = Path.Combine(tempRoot, "ndlocr-lite");
        try
        {
            var (assets, payloadsByUrl) = CreateSyntheticRequiredAssets();
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var client = new HttpClient(new AsyncStubHandler(async (req, ct) =>
            {
                entered.TrySetResult();
                await release.Task.WaitAsync(ct).ConfigureAwait(false);
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(payloadsByUrl[req.RequestUri!.AbsoluteUri]),
                };
            }));

            var availability = new NdlocrLiteModelAvailability(targetDir);
            var installer = new NdlocrLiteModelInstaller(client, availability, logger: null, targetDirectory: targetDir, assets);

            var call1 = installer.InstallAsync(null, CancellationToken.None);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));

            var call2 = installer.InstallAsync(null, CancellationToken.None);
            installer.Dispose();
            release.TrySetResult();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call1.WaitAsync(TimeSpan.FromSeconds(5)));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call2.WaitAsync(TimeSpan.FromSeconds(5)));
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task NdlocrLiteModelInstaller_preserves_non_guid_dirs_destination_with_temp_prefix_and_sibling_legacy_dirs()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"kotoba-ndlocr-allowlist-{Guid.NewGuid():N}");
        var targetDir = Path.Combine(tempRoot, "ndlocr-backup-custom");
        try
        {
            var (assets, payloadsByUrl) = CreateSyntheticRequiredAssets();
            var manualBackupDir = Path.Combine(tempRoot, "ndlocr-backup-manual");
            var manualDownloadDir = Path.Combine(tempRoot, "ndlocr-download-keep");
            var legacyBackupDir = Path.Combine(tempRoot, $"ndlocr-backup-{Guid.NewGuid():N}");
            var legacyDownloadDir = Path.Combine(tempRoot, $"ndlocr-download-{Guid.NewGuid():N}");

            Directory.CreateDirectory(manualBackupDir);
            Directory.CreateDirectory(manualDownloadDir);
            Directory.CreateDirectory(legacyBackupDir);
            Directory.CreateDirectory(legacyDownloadDir);
            foreach (var asset in assets)
                File.WriteAllBytes(Path.Combine(legacyBackupDir, asset.FileName), payloadsByUrl[asset.DownloadUrl]);

            var httpCalls = 0;
            using var client = new HttpClient(new StubHandler(req =>
            {
                Interlocked.Increment(ref httpCalls);
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(payloadsByUrl[req.RequestUri!.AbsoluteUri]),
                };
            }));

            var availability = new NdlocrLiteModelAvailability(targetDir);
            using var installer = new NdlocrLiteModelInstaller(client, availability, logger: null, targetDirectory: targetDir, assets);

            await installer.InstallAsync(null);
            // Second call verifies an already-installed target starting with a temp prefix is never swept.
            await installer.InstallAsync(null);

            Assert.Equal(assets.Count, Volatile.Read(ref httpCalls));
            Assert.True(installer.IsInstalled);
            Assert.True(Directory.Exists(targetDir), "Destination directory starting with a temp prefix must never be swept.");
            Assert.True(Directory.Exists(manualBackupDir), "Non-GUID ndlocr-backup-* directory must not be swept.");
            Assert.True(Directory.Exists(manualDownloadDir), "Non-GUID ndlocr-download-* directory must not be swept.");
            Assert.True(Directory.Exists(legacyBackupDir), "Legacy unhashed backup must not be claimed by a non-default target directory.");
            Assert.True(Directory.Exists(legacyDownloadDir), "Legacy unhashed download dir must not be swept by a non-default target directory.");
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    private static (IReadOnlyList<NdlocrLiteModelAsset> Assets, Dictionary<string, byte[]> PayloadsByUrl) CreateSyntheticRequiredAssets()
    {
        var assets = new List<NdlocrLiteModelAsset>(NdlocrLiteModelAssets.RequiredModelFiles.Count);
        var payloads = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        for (var i = 0; i < NdlocrLiteModelAssets.RequiredModelFiles.Count; i++)
        {
            var fileName = NdlocrLiteModelAssets.RequiredModelFiles[i];
            var bytes = System.Text.Encoding.UTF8.GetBytes($"synthetic-ndlocr-asset-{i}-{fileName}");
            var sha = Convert.ToHexString(SHA256.HashData(bytes));
            var url = $"https://example.invalid/ndlocr/{fileName}";
            assets.Add(new NdlocrLiteModelAsset(fileName, url, sha, MaxBytes: 1024 * 1024));
            payloads[url] = bytes;
        }
        return (assets, payloads);
    }

    private static void UpdateMax(ref int location, int value)
    {
        while (true)
        {
            var current = Volatile.Read(ref location);
            if (value <= current)
                return;
            if (Interlocked.CompareExchange(ref location, value, current) == current)
                return;
        }
    }

    [Fact]
    [Trait("Category", "RequiresAssets")]
    public async Task NdlocrLiteModelInstaller_trims_trailing_directory_separator_when_installing()
    {
        var sourceDir = NdlocrLiteModelAssets.BundledDirectory;
        Assert.True(NdlocrLiteModelAssets.HasRequiredFiles(sourceDir),
            $"Stage NDLOCR-Lite v2 assets first via scripts/Prepare-NdlocrLite.ps1 ({sourceDir}).");

        var byUrl = NdlocrLiteModelAssets.RequiredAssets.ToDictionary(
            a => a.DownloadUrl,
            a => File.ReadAllBytes(Path.Combine(sourceDir, a.FileName)),
            StringComparer.Ordinal);

        var tempRoot = Path.Combine(Path.GetTempPath(), $"kotoba-ndlocr-trailing-sep-{Guid.NewGuid():N}");
        var targetDir = Path.Combine(tempRoot, "ndlocr-lite");
        var targetDirWithTrailingSeparator = targetDir + Path.DirectorySeparatorChar;
        try
        {
            var availability = new NdlocrLiteModelAvailability(targetDir);
            using var client = new HttpClient(new StubHandler(req =>
                new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(byUrl[req.RequestUri!.AbsoluteUri]),
                }));

            using var installer = new NdlocrLiteModelInstaller(
                client, availability, targetDirectory: targetDirWithTrailingSeparator);
            await installer.InstallAsync(null);

            Assert.True(installer.IsInstalled);
            Assert.True(Directory.Exists(targetDir));
            Assert.Empty(Directory.GetDirectories(targetDir));
            Assert.Single(Directory.GetDirectories(tempRoot));
            foreach (var asset in NdlocrLiteModelAssets.RequiredAssets)
            {
                var path = Path.Combine(targetDir, asset.FileName);
                Assert.True(File.Exists(path));
                var actualSha = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
                Assert.Equal(asset.Sha256, actualSha, ignoreCase: true);
            }
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    [Trait("Category", "RequiresAssets")]
    public async Task NdlocrLiteModelInstaller_replaces_corrupt_files_and_preserves_optional_cascade_models()
    {
        var sourceDir = NdlocrLiteModelAssets.BundledDirectory;
        Assert.True(NdlocrLiteModelAssets.HasRequiredFiles(sourceDir),
            $"Stage NDLOCR-Lite v2 assets first via scripts/Prepare-NdlocrLite.ps1 ({sourceDir}).");

        var byUrl = NdlocrLiteModelAssets.RequiredAssets.ToDictionary(
            a => a.DownloadUrl,
            a => File.ReadAllBytes(Path.Combine(sourceDir, a.FileName)),
            StringComparer.Ordinal);

        var tempRoot = Path.Combine(Path.GetTempPath(), $"kotoba-ndlocr-replace-{Guid.NewGuid():N}");
        var targetDir = Path.Combine(tempRoot, "ndlocr-lite");
        try
        {
            Directory.CreateDirectory(targetDir);
            foreach (var asset in NdlocrLiteModelAssets.RequiredAssets)
                File.WriteAllBytes(Path.Combine(targetDir, asset.FileName), [0xDE, 0xAD, 0xBE, 0xEF]);

            var optionalSentinel = new byte[] { 1, 2, 3, 4, 5 };
            var optionalPath = Path.Combine(targetDir, NdlocrLiteModelAssets.RecognitionModel30FileName);
            File.WriteAllBytes(optionalPath, optionalSentinel);

            var availability = new NdlocrLiteModelAvailability(targetDir);
            using var client = new HttpClient(new StubHandler(req =>
                new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(byUrl[req.RequestUri!.AbsoluteUri]),
                }));

            using var installer = new NdlocrLiteModelInstaller(client, availability, targetDirectory: targetDir);
            await installer.InstallAsync(null);

            foreach (var asset in NdlocrLiteModelAssets.RequiredAssets)
            {
                var path = Path.Combine(targetDir, asset.FileName);
                var actualSha = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
                Assert.Equal(asset.Sha256, actualSha, ignoreCase: true);
            }

            Assert.True(File.Exists(optionalPath));
            Assert.Equal(optionalSentinel, File.ReadAllBytes(optionalPath));
            Assert.Single(Directory.GetDirectories(tempRoot)); // Only targetDir remains; backup cleaned up.
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    [Trait("Category", "RequiresAssets")]
    public async Task NdlocrLiteModelInstaller_installs_real_verified_assets_and_raises_availability_changed()
    {
        var sourceDir = NdlocrLiteModelAssets.BundledDirectory;
        Assert.True(NdlocrLiteModelAssets.HasRequiredFiles(sourceDir),
            $"Stage NDLOCR-Lite v2 assets first via scripts/Prepare-NdlocrLite.ps1 ({sourceDir}).");

        var byUrl = NdlocrLiteModelAssets.RequiredAssets.ToDictionary(
            a => a.DownloadUrl,
            a => File.ReadAllBytes(Path.Combine(sourceDir, a.FileName)),
            StringComparer.Ordinal);

        var tempRoot = Path.Combine(Path.GetTempPath(), $"kotoba-ndlocr-happy-{Guid.NewGuid():N}");
        var targetDir = Path.Combine(tempRoot, "ndlocr-lite");
        try
        {
            var availability = new NdlocrLiteModelAvailability(targetDir);
            var changed = false;
            availability.AvailabilityChanged += (_, _) => changed = true;

            using var client = new HttpClient(new StubHandler(req =>
            {
                var url = req.RequestUri!.AbsoluteUri;
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(byUrl[url]),
                };
            }));

            var stages = new List<NdlocrLiteInstallStage>();
            var progress = new SyncProgress(p => stages.Add(p.Stage));
            using var installer = new NdlocrLiteModelInstaller(client, availability, targetDirectory: targetDir);

            Assert.False(installer.IsInstalled);
            await installer.InstallAsync(progress);

            Assert.True(installer.IsInstalled);
            Assert.True(availability.IsAvailable);
            Assert.True(changed);
            Assert.Contains(NdlocrLiteInstallStage.Downloading, stages);
            Assert.Contains(NdlocrLiteInstallStage.Verifying, stages);
            Assert.Contains(NdlocrLiteInstallStage.Installing, stages);
            Assert.Contains(NdlocrLiteInstallStage.Completed, stages);
            foreach (var asset in NdlocrLiteModelAssets.RequiredAssets)
            {
                var path = Path.Combine(targetDir, asset.FileName);
                Assert.True(File.Exists(path));
                var actualSha = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
                Assert.Equal(asset.Sha256, actualSha, ignoreCase: true);
            }
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    [Trait("Category", "RequiresAssets")]
    public async Task Real_onnx_recognizes_vertical_japanese_columns_orders_rtl_caches_frame_and_records_latest_frame()
    {
        var modelDir = NdlocrLiteModelAssets.BundledDirectory;
        Assert.True(NdlocrLiteModelAssets.HasRequiredFiles(modelDir),
            $"Stage NDLOCR-Lite v2 assets first via scripts/Prepare-NdlocrLite.ps1 ({modelDir}).");

        const int width = 640;
        const int height = 760;
        var pixels = RenderVerticalColumnsBitmap(width, height, "日本語の縦書き", "テスト文章です");
        var capture = new CountingFrameCapture(width, height, pixels);
        var latestFrame = new LatestRecognizedFrame();
        var target = new WindowTarget(new WindowHandle(new nint(42)), "VerticalNovel", new ScreenRect(0, 0, width, height));

        using var recognizer = new NdlocrLiteWordRecognizer(
            capture,
            modelDirectory: modelDir,
            latestRecognizedFrame: latestFrame);

        var first = await recognizer.RecognizeAsync(Guid.NewGuid(), target);
        Assert.Equal(2, first.Lines.Count);
        Assert.All(first.Lines, line => Assert.Equal(TextOrientation.Vertical, line.Orientation));

        var joined = string.Concat(first.Lines.Select(line => line.Text));
        Assert.Contains("日本語", joined, StringComparison.Ordinal);
        Assert.Contains("テスト", joined, StringComparison.Ordinal);
        Assert.True(
            joined.IndexOf("日本語", StringComparison.Ordinal) < joined.IndexOf("テスト", StringComparison.Ordinal),
            $"Expected right-to-left column order ('日本語' before 'テスト'), got: '{joined}'");

        // All character boxes must stay strictly within [0, width) x [0, height) origin and <= frame edges.
        foreach (var word in first.Lines.SelectMany(l => l.Words))
        {
            Assert.InRange(word.FrameBounds.X, 0, width - 1);
            Assert.InRange(word.FrameBounds.Y, 0, height - 1);
            Assert.InRange(word.FrameBounds.Right, word.FrameBounds.X + 1, width);
            Assert.InRange(word.FrameBounds.Bottom, word.FrameBounds.Y + 1, height);
        }

        // LatestRecognizedFrame must be populated for auto-recognition baseline and Anki screenshots.
        Assert.NotNull(latestFrame.Current);
        Assert.Equal(width, latestFrame.Current!.ClientWidth);
        Assert.Equal(height, latestFrame.Current.ClientHeight);

        // Second identical call hits the frame cache and produces identical recognized text.
        var second = await recognizer.RecognizeAsync(Guid.NewGuid(), target);
        Assert.Equal(first.Lines.Select(l => l.Text).ToArray(), second.Lines.Select(l => l.Text).ToArray());

        // Cropped region call offsets recognized boxes into full-frame coordinates.
        var cropRegion = new ScreenRect(280, 40, 320, 680);
        var croppedPixels = CropPixels(pixels, width, cropRegion);
        var croppedCapture = new CountingFrameCapture(cropRegion.Width, cropRegion.Height, croppedPixels);
        using var croppedRecognizer = new NdlocrLiteWordRecognizer(croppedCapture, modelDirectory: modelDir);
        var croppedResult = await croppedRecognizer.RecognizeAsync(Guid.NewGuid(), target, region: cropRegion);
        Assert.NotEmpty(croppedResult.Lines);
        Assert.All(croppedResult.Lines.SelectMany(l => l.Words), word =>
        {
            Assert.True(word.FrameBounds.X >= cropRegion.X - 4, $"Expected cropped box X >= {cropRegion.X}, got {word.FrameBounds}");
            Assert.True(word.FrameBounds.Y >= cropRegion.Y - 4, $"Expected cropped box Y >= {cropRegion.Y}, got {word.FrameBounds}");
        });
    }

    [Fact]
    [Trait("Category", "RequiresAssets")]
    public async Task Real_onnx_auto_mode_routes_horizontal_to_meikiocr_vertical_to_ndlocr_and_gracefully_handles_missing_vertical_models()
    {
        var ndlModelDir = NdlocrLiteModelAssets.BundledDirectory;
        Assert.True(NdlocrLiteModelAssets.HasRequiredFiles(ndlModelDir),
            $"Stage NDLOCR-Lite v2 assets first via scripts/Prepare-NdlocrLite.ps1 ({ndlModelDir}).");

        var meikiModelDir = Path.GetFullPath(Path.Combine(ndlModelDir, ".."));
        var previousMeikiEnv = Environment.GetEnvironmentVariable("KOTOBA_MEIKIOCR_MODEL_DIR");
        Environment.SetEnvironmentVariable("KOTOBA_MEIKIOCR_MODEL_DIR", meikiModelDir);
        try
        {
            var settings = new InMemorySettings();
            var logger = new NoOpLogger();

            // 1. Horizontal frame routes to meikiocr in Auto mode with a single capture and shared detector.
            const int hWidth = 900;
            const int hHeight = 260;
            var hPixels = RenderHorizontalLinesBitmap(hWidth, hHeight, "人気が高い店だ。", "次の角を曲がる。");
            var hCapture = new CountingFrameCapture(hWidth, hHeight, hPixels);
            var hLatest = new LatestRecognizedFrame();
            var hTarget = new WindowTarget(new WindowHandle(new nint(101)), "HorizontalGame", new ScreenRect(0, 0, hWidth, hHeight));
            using var hDetector = new MeikiTextDetector(meikiModelDir, logger: logger);
            var hOrientation = new TextBoxOrientationDetector(hDetector, logger);
            using var hMeiki = new MeikiOcrWordRecognizer(hCapture, logger, settings, hLatest, hDetector);
            using var hNdl = new NdlocrLiteWordRecognizer(hCapture, logger, ndlModelDir, hLatest, settings);
            using var hRouter = new RoutingWindowWordRecognizer(
                hMeiki, hNdl, () => OcrOrientationMode.Auto, ownsChildren: false,
                isVerticalAvailable: () => hNdl.GetModelStatus().IsAvailable,
                capture: hCapture, latestRecognizedFrame: hLatest, orientationDetector: hOrientation);

            var hResult = await hRouter.RecognizeAsync(Guid.NewGuid(), hTarget);
            Assert.NotEmpty(hResult.Lines);
            Assert.All(hResult.Lines, line => Assert.Equal(TextOrientation.Horizontal, line.Orientation));
            Assert.Equal(1, hCapture.CaptureCount);
            Assert.Contains("人気", string.Concat(hResult.Lines.Select(l => l.Text)), StringComparison.Ordinal);
            Assert.NotNull(hLatest.Current);

            // Second identical call confirms repeat-call consistency (frame capture still runs before the auto cache lookup).
            var hSecond = await hRouter.RecognizeAsync(Guid.NewGuid(), hTarget);
            Assert.Equal(2, hCapture.CaptureCount);
            Assert.Equal(hResult.Lines.Select(l => l.Text).ToArray(), hSecond.Lines.Select(l => l.Text).ToArray());

            // 2. Vertical frame routes to NDLOCR-Lite in Auto mode with a single capture and shared detector.
            const int vWidth = 640;
            const int vHeight = 760;
            var vPixels = RenderVerticalColumnsBitmap(vWidth, vHeight, "日本語の縦書き", "テスト文章です");
            var vCapture = new CountingFrameCapture(vWidth, vHeight, vPixels);
            var vLatest = new LatestRecognizedFrame();
            var vTarget = new WindowTarget(new WindowHandle(new nint(102)), "VerticalNovel", new ScreenRect(0, 0, vWidth, vHeight));
            using var vDetector = new MeikiTextDetector(meikiModelDir, logger: logger);
            var vOrientation = new TextBoxOrientationDetector(vDetector, logger);
            using var vMeiki = new MeikiOcrWordRecognizer(vCapture, logger, settings, vLatest, vDetector);
            using var vNdl = new NdlocrLiteWordRecognizer(vCapture, logger, ndlModelDir, vLatest, settings);
            using var vRouter = new RoutingWindowWordRecognizer(
                vMeiki, vNdl, () => OcrOrientationMode.Auto, ownsChildren: false,
                isVerticalAvailable: () => vNdl.GetModelStatus().IsAvailable,
                capture: vCapture, latestRecognizedFrame: vLatest, orientationDetector: vOrientation);

            var vResult = await vRouter.RecognizeAsync(Guid.NewGuid(), vTarget);
            Assert.Equal(2, vResult.Lines.Count);
            Assert.All(vResult.Lines, line => Assert.Equal(TextOrientation.Vertical, line.Orientation));
            Assert.Equal(1, vCapture.CaptureCount);
            var vJoined = string.Concat(vResult.Lines.Select(l => l.Text));
            Assert.Contains("日本語", vJoined, StringComparison.Ordinal);
            Assert.Contains("テスト", vJoined, StringComparison.Ordinal);
            Assert.NotNull(vLatest.Current);

            // 3. When NDLOCR-Lite assets are absent, Auto mode gracefully stays on meikiocr without throwing OcrModelMissing.
            var missingDir = Path.Combine(Path.GetTempPath(), $"kotoba-ndlocr-auto-missing-{Guid.NewGuid():N}");
            var fCapture = new CountingFrameCapture(vWidth, vHeight, vPixels);
            var fLatest = new LatestRecognizedFrame();
            using var fDetector = new MeikiTextDetector(meikiModelDir, logger: logger);
            var fOrientation = new TextBoxOrientationDetector(fDetector, logger);
            using var fMeiki = new MeikiOcrWordRecognizer(fCapture, logger, settings, fLatest, fDetector);
            using var fNdl = new NdlocrLiteWordRecognizer(fCapture, logger, missingDir, fLatest, settings);
            using var fRouter = new RoutingWindowWordRecognizer(
                fMeiki, fNdl, () => OcrOrientationMode.Auto, ownsChildren: false,
                isVerticalAvailable: () => fNdl.GetModelStatus().IsAvailable,
                capture: fCapture, latestRecognizedFrame: fLatest, orientationDetector: fOrientation);

            var fallbackResult = await fRouter.RecognizeAsync(Guid.NewGuid(), vTarget);
            Assert.All(fallbackResult.Lines, line => Assert.Equal(TextOrientation.Horizontal, line.Orientation));
            Assert.NotNull(fLatest.Current);

            // Guard checks on a real MeikiTextDetector instance (null frame, cancelled token, disposed).
            var sampleFrame = new CapturedFrame(vWidth, vHeight, vPixels, 1L);
            Assert.Throws<ArgumentNullException>(() => fDetector.DetectTextBoxes(null!));
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            Assert.Throws<OperationCanceledException>(() => fDetector.DetectTextBoxes(sampleFrame, cts.Token));
            fDetector.Dispose();
            Assert.Throws<ObjectDisposedException>(() => fDetector.DetectTextBoxes(sampleFrame));
        }
        finally
        {
            Environment.SetEnvironmentVariable("KOTOBA_MEIKIOCR_MODEL_DIR", previousMeikiEnv);
        }
    }

    private static byte[] RenderHorizontalLinesBitmap(int width, int height, params string[] lines)
    {
        using var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.Clear(Color.White);
            graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            graphics.SmoothingMode = SmoothingMode.HighQuality;

            var fontName = ResolveJapaneseFontName();
            using var font = new Font(fontName, 44f, FontStyle.Regular, GraphicsUnit.Pixel);
            var y = 36f;
            foreach (var line in lines)
            {
                graphics.DrawString(line, font, Brushes.Black, new PointF(40f, y));
                y += 88f;
            }
        }

        var data = bitmap.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            var bytes = new byte[width * height * 4];
            Marshal.Copy(data.Scan0, bytes, 0, bytes.Length);
            return bytes;
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
    }

    private static byte[] RenderVerticalColumnsBitmap(int width, int height, string rightColumn, string leftColumn)
    {
        using var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.Clear(Color.White);
            graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            graphics.SmoothingMode = SmoothingMode.HighQuality;

            var fontName = ResolveJapaneseFontName();
            using var font = new Font(fontName, 44f, FontStyle.Regular, GraphicsUnit.Pixel);
            using var format = new StringFormat(StringFormatFlags.DirectionVertical);
            graphics.DrawString(rightColumn, font, Brushes.Black, new PointF(430f, 80f), format);
            graphics.DrawString(leftColumn, font, Brushes.Black, new PointF(210f, 80f), format);
        }

        var data = bitmap.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            var bytes = new byte[width * height * 4];
            Marshal.Copy(data.Scan0, bytes, 0, bytes.Length);
            return bytes;
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
    }

    private static byte[] CropPixels(byte[] source, int sourceWidth, ScreenRect crop)
    {
        var result = new byte[crop.Width * crop.Height * 4];
        var rowBytes = crop.Width * 4;
        for (var y = 0; y < crop.Height; y++)
        {
            var srcOffset = ((crop.Y + y) * sourceWidth + crop.X) * 4;
            Buffer.BlockCopy(source, srcOffset, result, y * rowBytes, rowBytes);
        }
        return result;
    }

    private static string ResolveJapaneseFontName()
    {
        string[] candidates = ["Yu Gothic UI", "Yu Gothic", "Meiryo", "MS Gothic"];
        using var fonts = new InstalledFontCollection();
        var installed = fonts.Families.Select(f => f.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return candidates.FirstOrDefault(installed.Contains) ?? FontFamily.GenericSansSerif.Name;
    }

    private sealed class StubCapture : IWindowFrameCapture
    {
        public Task<CapturedFrame> CaptureAsync(WindowTarget target, CancellationToken cancellationToken = default, ScreenRect? crop = null)
            => Task.FromResult(new CapturedFrame(16, 16, new byte[16 * 16 * 4], 0L));

        public void Stop() { }
    }

    private sealed class CountingFrameCapture(int width, int height, byte[] pixels) : IWindowFrameCapture
    {
        public int CaptureCount { get; private set; }

        public Task<CapturedFrame> CaptureAsync(WindowTarget target, CancellationToken cancellationToken = default, ScreenRect? crop = null)
        {
            CaptureCount++;
            return Task.FromResult(new CapturedFrame(width, height, pixels, CaptureCount));
        }

        public void Stop() { }
    }

    private sealed class DisposableStubRecognizer(string? text, TextOrientation orientation = TextOrientation.Horizontal)
        : IWindowWordRecognizer, IDisposable
    {
        public bool Disposed { get; private set; }
        public int CallCount { get; private set; }

        public Task<WordRecognitionResult> RecognizeAsync(Guid recognitionId, WindowTarget target, CancellationToken cancellationToken = default, ScreenRect? region = null)
        {
            CallCount++;
            IReadOnlyList<OcrLine> lines = text is null
                ? []
                : [new OcrLine([new OcrWord(text, new ScreenRect(10, 10, 20, 20))], orientation)];
            return Task.FromResult(new WordRecognitionResult(target.Bounds.Width, target.Bounds.Height, lines));
        }

        public void Dispose() => Disposed = true;
    }

    private sealed class StubTextBoxDetector(IReadOnlyList<ScreenRect> boxes) : ITextBoxDetector
    {
        public IReadOnlyList<ScreenRect> DetectTextBoxes(CapturedFrame frame, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return boxes;
        }
    }

    private sealed class StubOrientationDetector(TextOrientation orientation, IReadOnlyList<ScreenRect>? boxes)
        : IOcrOrientationDetector, IDisposable
    {
        public int CallCount { get; private set; }
        public int DisposeCount { get; private set; }

        public OcrOrientationProbeResult DetectOrientation(CapturedFrame frame, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CallCount++;
            return new OcrOrientationProbeResult(orientation, boxes);
        }

        public void Dispose() => DisposeCount++;
    }

    private sealed class StubCapturedRecognizer(
        string text,
        TextOrientation orientation,
        LatestRecognizedFrame? latestRecognizedFrame = null)
        : ICapturedFrameWordRecognizer, IDisposable
    {
        public bool IsAvailable { get; set; } = true;
        public bool ThrowMissingOnFirstCall { get; set; }
        public int AsyncCallCount { get; private set; }
        public int CapturedCallCount { get; private set; }
        public int DisposeCount { get; private set; }
        public IReadOnlyList<ScreenRect>? LastPreDetectedBoxes { get; private set; }

        public Task<WordRecognitionResult> RecognizeAsync(Guid recognitionId, WindowTarget target, CancellationToken cancellationToken = default, ScreenRect? region = null)
        {
            AsyncCallCount++;
            return Task.FromResult(BuildResult(target.Bounds.Width, target.Bounds.Height));
        }

        public WordRecognitionResult RecognizeCapturedFrame(
            OcrFrameContext context,
            IReadOnlyList<ScreenRect>? preDetectedBoxes = null,
            bool updateFrameCache = true,
            CancellationToken cancellationToken = default)
        {
            CapturedCallCount++;
            LastPreDetectedBoxes = preDetectedBoxes;
            if (ThrowMissingOnFirstCall && CapturedCallCount == 1)
                throw new WindowsPlatformException(ErrorCodes.OcrModelMissing, "missing");
            latestRecognizedFrame?.Record(
                context.Target.Handle.Value, context.Crop, context.FrameWidth, context.FrameHeight, context.Frame);
            return BuildResult(context.FrameWidth, context.FrameHeight);
        }

        private WordRecognitionResult BuildResult(int width, int height)
            => new(width, height, [new OcrLine([new OcrWord(text, new ScreenRect(10, 10, 20, 20))], orientation)]);

        public void Dispose() => DisposeCount++;
    }

    private sealed class MissingModelStubRecognizer : IWindowWordRecognizer
    {
        public Task<WordRecognitionResult> RecognizeAsync(Guid recognitionId, WindowTarget target, CancellationToken cancellationToken = default, ScreenRect? region = null)
            => throw new WindowsPlatformException(ErrorCodes.OcrModelMissing, "missing");
    }

    private sealed class NoOpLogger : ILogger
    {
        public bool IsEnabled(LogLevel level) => false;
        public void Log(LogLevel level, Exception? exception, string messageTemplate, params object?[] args) { }
    }

    private sealed class InMemorySettings : ISettingsService
    {
        private readonly Dictionary<string, string?> _values = new(StringComparer.Ordinal);
        public string? GetValue(string key) => _values.TryGetValue(key, out var value) ? value : null;
        public void SetValue(string key, string? value)
        {
            if (value is null) _values.Remove(key);
            else _values[key] = value;
        }
        public IReadOnlyDictionary<string, string?> GetSnapshot(IEnumerable<string> keys)
            => keys.Distinct(StringComparer.Ordinal).ToDictionary(key => key, GetValue, StringComparer.Ordinal);
        public bool TryUpdate(IReadOnlyDictionary<string, string?> expected, IReadOnlyDictionary<string, string?> changes)
        {
            foreach (var (key, value) in expected)
                if (GetValue(key) != value) return false;
            foreach (var (key, value) in changes)
                SetValue(key, value);
            return true;
        }
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(handler(request));
        }
    }

    private sealed class AsyncStubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return handler(request, cancellationToken);
        }
    }

    private sealed class SyncProgress(Action<NdlocrLiteInstallProgress> report) : IProgress<NdlocrLiteInstallProgress>
    {
        public void Report(NdlocrLiteInstallProgress value) => report(value);
    }

    private sealed class RepeatedByteStream(long totalLength) : Stream
    {
        private long _position;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => totalLength;
        public override long Position { get => _position; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count)
        {
            var remaining = totalLength - _position;
            if (remaining <= 0)
                return 0;
            var toRead = (int)Math.Min(count, remaining);
            Array.Clear(buffer, offset, toRead);
            _position += toRead;
            return toRead;
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
