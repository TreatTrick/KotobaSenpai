using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using KotobaSenpai.Core.Anki;
using KotobaSenpai.Core.Logging;
using KotobaSenpai.Platform.Windows.Capture;

namespace KotobaSenpai.Platform.Windows.Anki;

/// <summary>
/// Pins the most recently recognized frame and encodes it as opaque, downscale-only JPEG with
/// content-addressed filenames and a single-slot encoding cache keyed by frame sequence and quality.
/// </summary>
public sealed class LatestFrameAnkiScreenshotProvider : IAnkiScreenshotProvider
{
    private static readonly ImageCodecInfo? JpegCodec = ImageCodecInfo
        .GetImageEncoders()
        .FirstOrDefault(codec => codec.FormatID == ImageFormat.Jpeg.Guid);

    private readonly LatestRecognizedFrame _latestFrame;
    private readonly ILogger? _logger;
    private readonly object _cacheGate = new();
    private CachedEncoding? _cached;

    public LatestFrameAnkiScreenshotProvider(LatestRecognizedFrame latestFrame, ILogger? logger = null)
    {
        _latestFrame = latestFrame ?? throw new ArgumentNullException(nameof(latestFrame));
        _logger = logger;
    }

    public IAnkiScreenshotCapture? CaptureCurrentReference()
    {
        var snapshot = _latestFrame.Current;
        return snapshot is null ? null : new PinnedScreenshotCapture(this, snapshot);
    }

    private AnkiScreenshotData? EncodeSnapshot(LatestRecognizedFrame.Snapshot snapshot, AnkiScreenshotQuality quality)
    {
        var usedFullClientFrame = snapshot.FullClientFrame is not null;
        var cacheKey = new CacheKey(snapshot.Sequence, quality, usedFullClientFrame);
        lock (_cacheGate)
        {
            if (_cached is { } existing && existing.Key == cacheKey)
                return existing.Data;
        }

        try
        {
            var frame = snapshot.FullClientFrame ?? snapshot.Frame;
            var profile = AnkiScreenshotQualityProfile.For(quality);
            var (targetWidth, targetHeight) = AnkiScreenshotSizing.ComputeTargetDimensions(
                frame.Width, frame.Height, quality);

            // Use Format32bppRgb so BGRA frames with A=0 export as opaque JPEGs.
            using var sourceBitmap = new Bitmap(frame.Width, frame.Height, PixelFormat.Format32bppRgb);
            var sourceRect = new Rectangle(0, 0, frame.Width, frame.Height);
            var bitmapData = sourceBitmap.LockBits(sourceRect, ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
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
                sourceBitmap.UnlockBits(bitmapData);
            }

            using var outputBitmap = targetWidth == frame.Width && targetHeight == frame.Height
                ? null
                : ResizeBitmap(sourceBitmap, targetWidth, targetHeight);
            var bitmapToEncode = outputBitmap ?? sourceBitmap;

            byte[] jpegBytes;
            using (var stream = new MemoryStream())
            {
                if (JpegCodec is not null)
                {
                    using var encoderParameters = new EncoderParameters(1);
                    encoderParameters.Param[0] = new EncoderParameter(Encoder.Quality, (long)profile.JpegQuality);
                    bitmapToEncode.Save(stream, JpegCodec, encoderParameters);
                }
                else
                {
                    bitmapToEncode.Save(stream, ImageFormat.Jpeg);
                }
                jpegBytes = stream.ToArray();
            }

            var fileName = AnkiMediaNaming.BuildScreenshotFileName(jpegBytes);
            var data = new AnkiScreenshotData(fileName, Convert.ToBase64String(jpegBytes));
            lock (_cacheGate)
                _cached = new CachedEncoding(cacheKey, data);
            return data;
        }
        catch (Exception ex)
        {
            _logger?.LogWarning("[ANKI] Failed to encode screenshot frame: {0}", ex.Message);
            return null;
        }
    }

    private static Bitmap ResizeBitmap(Bitmap source, int targetWidth, int targetHeight)
    {
        var destination = new Bitmap(targetWidth, targetHeight, PixelFormat.Format32bppRgb);
        try
        {
            using var graphics = Graphics.FromImage(destination);
            graphics.CompositingMode = CompositingMode.SourceCopy;
            graphics.CompositingQuality = CompositingQuality.HighQuality;
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            graphics.SmoothingMode = SmoothingMode.HighQuality;

            using var attributes = new ImageAttributes();
            attributes.SetWrapMode(WrapMode.TileFlipXY);
            graphics.DrawImage(
                source,
                new Rectangle(0, 0, targetWidth, targetHeight),
                0,
                0,
                source.Width,
                source.Height,
                GraphicsUnit.Pixel,
                attributes);
            return destination;
        }
        catch
        {
            destination.Dispose();
            throw;
        }
    }

    private sealed class PinnedScreenshotCapture(
        LatestFrameAnkiScreenshotProvider owner,
        LatestRecognizedFrame.Snapshot snapshot) : IAnkiScreenshotCapture
    {
        public AnkiScreenshotData? Encode(AnkiScreenshotQuality quality)
            => owner.EncodeSnapshot(snapshot, quality);
    }

    private readonly record struct CacheKey(long Sequence, AnkiScreenshotQuality Quality, bool UsedFullClientFrame);
    private sealed record CachedEncoding(CacheKey Key, AnkiScreenshotData Data);
}
