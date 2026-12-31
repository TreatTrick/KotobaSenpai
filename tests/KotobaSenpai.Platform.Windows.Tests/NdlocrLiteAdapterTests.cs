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
using KotobaSenpai.Core.Ocr;
using KotobaSenpai.Core.TargetWindow;
using KotobaSenpai.Platform.Windows;
using KotobaSenpai.Platform.Windows.Capture;
using KotobaSenpai.Platform.Windows.Ocr;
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
        var target = new WindowTarget(new nint(1), "Novel", new ScreenRect(0, 0, 800, 600));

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
    public async Task RoutingWindowWordRecognizer_switches_between_horizontal_and_vertical_and_disposes_children()
    {
        var horizontal = new DisposableStubRecognizer("横");
        var vertical = new DisposableStubRecognizer("縦");
        var mode = TextOrientation.Horizontal;
        var router = new RoutingWindowWordRecognizer(horizontal, vertical, () => mode, ownsChildren: true);
        var target = new WindowTarget(new nint(1), "Game", new ScreenRect(0, 0, 400, 400));

        var hResult = await router.RecognizeAsync(Guid.NewGuid(), target);
        mode = TextOrientation.Vertical;
        var vResult = await router.RecognizeAsync(Guid.NewGuid(), target);
        router.Dispose();

        Assert.Equal("横", hResult.Lines[0].Text);
        Assert.Equal("縦", vResult.Lines[0].Text);
        Assert.True(horizontal.Disposed);
        Assert.True(vertical.Disposed);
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
            var mismatchInstaller = new NdlocrLiteModelInstaller(mismatchClient, availability, targetDirectory: targetDir);
            await Assert.ThrowsAsync<InvalidDataException>(() => mismatchInstaller.InstallAsync(null));
            Assert.False(Directory.Exists(targetDir));
            Assert.Empty(Directory.GetDirectories(tempRoot));

            // 2. HTTP 500 cleans up temp/staging directories.
            using var errorClient = new HttpClient(new StubHandler(_ =>
                new HttpResponseMessage(HttpStatusCode.InternalServerError)));
            var errorInstaller = new NdlocrLiteModelInstaller(errorClient, availability, targetDirectory: targetDir);
            await Assert.ThrowsAsync<HttpRequestException>(() => errorInstaller.InstallAsync(null));
            Assert.False(Directory.Exists(targetDir));
            Assert.Empty(Directory.GetDirectories(tempRoot));

            // 3. Cancellation cleans up temp/staging directories.
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            var cancelInstaller = new NdlocrLiteModelInstaller(errorClient, availability, targetDirectory: targetDir);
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
            var installer = new NdlocrLiteModelInstaller(unusedClient, availability, targetDirectory: targetDir);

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
            var recheckInstaller = new NdlocrLiteModelInstaller(countingClient, availability, targetDirectory: targetDir);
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
            var declaredOversizedInstaller = new NdlocrLiteModelInstaller(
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
            var streamedOversizedInstaller = new NdlocrLiteModelInstaller(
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
            var installer = new NdlocrLiteModelInstaller(client, availability, targetDirectory: targetDir);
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

            var installer = new NdlocrLiteModelInstaller(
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

            var installer = new NdlocrLiteModelInstaller(client, availability, targetDirectory: targetDir);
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
            var installer = new NdlocrLiteModelInstaller(client, availability, targetDirectory: targetDir);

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
        var target = new WindowTarget(new nint(42), "VerticalNovel", new ScreenRect(0, 0, width, height));

        using var recognizer = new NdlocrLiteWordRecognizer(
            capture,
            modelDirectory: modelDir,
            latestRecognizedFrame: latestFrame);

        var first = await recognizer.RecognizeAsync(Guid.NewGuid(), target);
        Assert.NotEmpty(first.Lines);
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

    private sealed class DisposableStubRecognizer(string text) : IWindowWordRecognizer, IDisposable
    {
        public bool Disposed { get; private set; }

        public Task<WordRecognitionResult> RecognizeAsync(Guid recognitionId, WindowTarget target, CancellationToken cancellationToken = default, ScreenRect? region = null)
            => Task.FromResult(new WordRecognitionResult(
                target.Bounds.Width,
                target.Bounds.Height,
                [new OcrLine([new OcrWord(text, new ScreenRect(10, 10, 20, 20))])]));

        public void Dispose() => Disposed = true;
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(handler(request));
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
