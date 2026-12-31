using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using KotobaSenpai.Core.Anki;
using KotobaSenpai.Core.Logging;
using KotobaSenpai.Platform.Windows.Capture;

namespace KotobaSenpai.Platform.Windows.Anki;

/// <summary>Encodes the most recently recognized OCR frame to PNG base64 for AnkiConnect media upload.</summary>
public sealed class LatestFrameAnkiScreenshotProvider : IAnkiScreenshotProvider
{
    private readonly LatestRecognizedFrame _latestFrame;
    private readonly ILogger? _logger;

    public LatestFrameAnkiScreenshotProvider(LatestRecognizedFrame latestFrame, ILogger? logger = null)
    {
        _latestFrame = latestFrame ?? throw new ArgumentNullException(nameof(latestFrame));
        _logger = logger;
    }

    public AnkiScreenshotData? TryCaptureCurrentScreenshot(string word)
    {
        var snapshot = _latestFrame.Current;
        if (snapshot is null)
            return null;

        try
        {
            var frame = snapshot.Frame;
            // Use Format32bppRgb so BGRA frames with A=0 export as opaque PNGs.
            using var bitmap = new Bitmap(frame.Width, frame.Height, PixelFormat.Format32bppRgb);
            var rect = new Rectangle(0, 0, frame.Width, frame.Height);
            var bitmapData = bitmap.LockBits(rect, ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
            try
            {
                var rowBytes = frame.Width * 4;
                var source = frame.Bgra32.Span;
                var rowBuffer = new byte[rowBytes];
                for (var y = 0; y < frame.Height; y++)
                {
                    var destination = IntPtr.Add(bitmapData.Scan0, y * bitmapData.Stride);
                    source.Slice(y * rowBytes, rowBytes).CopyTo(rowBuffer);
                    Marshal.Copy(rowBuffer, 0, destination, rowBytes);
                }
            }
            finally
            {
                bitmap.UnlockBits(bitmapData);
            }

            using var stream = new MemoryStream();
            bitmap.Save(stream, ImageFormat.Png);
            var base64 = Convert.ToBase64String(stream.ToArray());
            var fileName = AnkiNotePayloadBuilder.BuildScreenshotFileName(word, DateTimeOffset.UtcNow);
            return new AnkiScreenshotData(fileName, base64);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning("[ANKI] Failed to encode screenshot frame: {0}", ex.Message);
            return null;
        }
    }
}
