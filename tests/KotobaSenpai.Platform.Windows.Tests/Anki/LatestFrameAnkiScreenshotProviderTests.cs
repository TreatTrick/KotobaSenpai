using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using KotobaSenpai.Core.Anki;
using KotobaSenpai.Core.TargetWindow;
using KotobaSenpai.Platform.Windows.Anki;
using KotobaSenpai.Platform.Windows.Capture;

namespace KotobaSenpai.Platform.Windows.Tests.Anki;

public sealed class LatestFrameAnkiScreenshotProviderTests
{
    [Fact]
    public void CaptureCurrentReference_returns_null_when_no_frame_is_recorded()
    {
        using var latestFrame = new LatestRecognizedFrame();
        var provider = new LatestFrameAnkiScreenshotProvider(latestFrame);

        Assert.Null(provider.CaptureCurrentReference());
    }

    [Fact]
    public void Encode_produces_opaque_jpeg_with_content_addressed_name_and_respects_cache_and_pinning()
    {
        const int width = 32;
        const int height = 16;
        var pixels = CreateSolidBgraFrame(width, height, b: 0x10, g: 0x40, r: 0xC0, a: 0x00);

        using var latestFrame = new LatestRecognizedFrame();
        latestFrame.Record(1, null, width, height, new CapturedFrame(width, height, pixels));
        var provider = new LatestFrameAnkiScreenshotProvider(latestFrame);

        var pinned = provider.CaptureCurrentReference();
        Assert.NotNull(pinned);

        // Advance the latest frame before encoding the pinned reference; pinned must keep scene 1.
        var newerPixels = CreateSolidBgraFrame(width, height, b: 0xE0, g: 0x20, r: 0x10, a: 0xFF);
        latestFrame.Record(1, null, width, height, new CapturedFrame(width, height, newerPixels));

        var firstShot = pinned!.Encode(AnkiScreenshotQuality.Balanced720p);
        var cachedShot = pinned.Encode(AnkiScreenshotQuality.Balanced720p);
        Assert.NotNull(firstShot);
        Assert.Same(firstShot, cachedShot);
        Assert.Matches(@"^kotobasenpai_img_[0-9a-f]{16}\.jpg$", firstShot!.FileName);

        var jpegBytes = Convert.FromBase64String(firstShot.Base64Data);
        using var stream = new MemoryStream(jpegBytes);
        using var bitmap = new Bitmap(stream);
        Assert.Equal(ImageFormat.Jpeg.Guid, bitmap.RawFormat.Guid);
        Assert.Equal(width, bitmap.Width);
        Assert.Equal(height, bitmap.Height);
        var pixel = bitmap.GetPixel(width / 2, height / 2);
        Assert.Equal(255, pixel.A);
        Assert.InRange(pixel.R, 0xB0, 0xD0);
        Assert.InRange(pixel.G, 0x30, 0x50);
        Assert.InRange(pixel.B, 0x00, 0x20);
    }

    [Fact]
    public void Encode_scales_landscape_and_portrait_down_and_never_upscales()
    {
        using var latestFrame = new LatestRecognizedFrame();
        var provider = new LatestFrameAnkiScreenshotProvider(latestFrame);

        latestFrame.Record(1, null, 2560, 1440, new CapturedFrame(2560, 1440, CreateSolidBgraFrame(2560, 1440, 10, 20, 30, 255)));
        var landscapeShot = provider.CaptureCurrentReference()!.Encode(AnkiScreenshotQuality.Balanced720p)!;
        using (var ms = new MemoryStream(Convert.FromBase64String(landscapeShot.Base64Data)))
        using (var bmp = new Bitmap(ms))
        {
            Assert.Equal(1280, bmp.Width);
            Assert.Equal(720, bmp.Height);
        }

        // Switching preset for the same sequence invalidates the cache slot.
        // 2560x1440 scaled to fit inside 854x480 scales by 480/1440 -> 853x480.
        var compactShot = provider.CaptureCurrentReference()!.Encode(AnkiScreenshotQuality.Compact480p)!;
        Assert.NotEqual(landscapeShot.FileName, compactShot.FileName);
        using (var ms = new MemoryStream(Convert.FromBase64String(compactShot.Base64Data)))
        using (var bmp = new Bitmap(ms))
        {
            Assert.Equal(853, bmp.Width);
            Assert.Equal(480, bmp.Height);
        }

        latestFrame.Record(1, null, 1440, 2560, new CapturedFrame(1440, 2560, CreateSolidBgraFrame(1440, 2560, 10, 20, 30, 255)));
        var portraitShot = provider.CaptureCurrentReference()!.Encode(AnkiScreenshotQuality.Balanced720p)!;
        using (var ms = new MemoryStream(Convert.FromBase64String(portraitShot.Base64Data)))
        using (var bmp = new Bitmap(ms))
        {
            Assert.Equal(720, bmp.Width);
            Assert.Equal(1280, bmp.Height);
        }
    }

    private static byte[] CreateSolidBgraFrame(int width, int height, byte b, byte g, byte r, byte a)
    {
        var pixels = new byte[width * height * 4];
        for (var i = 0; i < width * height; i++)
        {
            pixels[i * 4 + 0] = b;
            pixels[i * 4 + 1] = g;
            pixels[i * 4 + 2] = r;
            pixels[i * 4 + 3] = a;
        }
        return pixels;
    }
}
