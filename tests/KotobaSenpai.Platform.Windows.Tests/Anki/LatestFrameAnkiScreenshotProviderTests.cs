using System.Drawing;
using System.IO;
using KotobaSenpai.Core.TargetWindow;
using KotobaSenpai.Platform.Windows.Anki;
using KotobaSenpai.Platform.Windows.Capture;

namespace KotobaSenpai.Platform.Windows.Tests.Anki;

public sealed class LatestFrameAnkiScreenshotProviderTests
{
    [Fact]
    public void TryCaptureCurrentScreenshot_returns_null_when_no_frame_is_recorded()
    {
        using var latestFrame = new LatestRecognizedFrame();
        var provider = new LatestFrameAnkiScreenshotProvider(latestFrame);

        Assert.Null(provider.TryCaptureCurrentScreenshot("猫"));
    }

    [Fact]
    public void TryCaptureCurrentScreenshot_encodes_zero_alpha_bgra_frame_as_opaque_png()
    {
        const int width = 3;
        const int height = 2;
        var pixels = new byte[width * height * 4];
        for (var i = 0; i < width * height; i++)
        {
            // BGRA with A=0 to confirm Format32bppRgb produces opaque PNG pixels.
            pixels[i * 4 + 0] = 0x10; // B
            pixels[i * 4 + 1] = 0x40; // G
            pixels[i * 4 + 2] = 0xC0; // R
            pixels[i * 4 + 3] = 0x00; // A
        }

        using var latestFrame = new LatestRecognizedFrame();
        latestFrame.Record(1, null, width, height, new CapturedFrame(width, height, pixels));
        var provider = new LatestFrameAnkiScreenshotProvider(latestFrame);

        var shot = provider.TryCaptureCurrentScreenshot("猫");

        Assert.NotNull(shot);
        Assert.EndsWith(".png", shot!.FileName, StringComparison.Ordinal);
        var pngBytes = Convert.FromBase64String(shot.Base64Data);
        using var stream = new MemoryStream(pngBytes);
        using var bitmap = new Bitmap(stream);
        Assert.Equal(width, bitmap.Width);
        Assert.Equal(height, bitmap.Height);
        var pixel = bitmap.GetPixel(1, 1);
        Assert.Equal(255, pixel.A);
        Assert.Equal(0xC0, pixel.R);
        Assert.Equal(0x40, pixel.G);
        Assert.Equal(0x10, pixel.B);
    }
}
