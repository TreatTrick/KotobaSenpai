using System.IO;
using System.Runtime.InteropServices;
using KotobaSenpai.Core.Logging;
using Windows.Media.Core;
using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;
using Windows.Storage.Streams;

namespace KotobaSenpai.Platform.Windows.Anki;

/// <summary>Result of transcoding PCM WAV audio to MP3 via Media Foundation.</summary>
public sealed record Mp3TranscodeResult(byte[]? Mp3Bytes, bool IsCodecPermanentlyUnavailable = false);

/// <summary>Port for transcoding 24 kHz 16-bit mono PCM WAV audio to compact MP3 bytes.</summary>
public interface IAudioMp3Transcoder
{
    Task<Mp3TranscodeResult> TranscodeAsync(byte[] wavBytes, CancellationToken cancellationToken = default);
}

/// <summary>
/// Stateless in-memory MP3 transcoder backed by Windows built-in Media Foundation
/// (<c>Microsoft.Windows.SDK.NET.Ref</c>). Resamples 24 kHz VOICEVOX PCM WAV to 44.1 kHz 64 kbps mono MP3.
/// </summary>
public sealed class MediaFoundationMp3Transcoder : IAudioMp3Transcoder
{
    private const int MfETopoCodecNotFound = unchecked((int)0xC00D5212);
    private const int RegDbEClassNotReg = unchecked((int)0x80040154);
    private const uint TargetSampleRate = 44100;
    private const uint TargetChannelCount = 1;
    private const uint TargetBitrate = 64000;
    private const int ChunkDurationMs = 100;

    private readonly ILogger? _logger;

    public MediaFoundationMp3Transcoder(ILogger? logger = null)
    {
        _logger = logger;
    }

    public async Task<Mp3TranscodeResult> TranscodeAsync(byte[] wavBytes, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(wavBytes);
        cancellationToken.ThrowIfCancellationRequested();

        if (!TryParsePcmWav(wavBytes, out var pcm))
        {
            _logger?.LogWarning("[ANKI] Cannot transcode audio to MP3: invalid or unsupported PCM WAV payload.");
            return new Mp3TranscodeResult(null);
        }

        var blockAlign = (int)Math.Max(1, pcm.BlockAlign);
        var rawChunkBytes = Math.Max(blockAlign, (int)(pcm.ByteRate * ChunkDurationMs / 1000));
        var chunkSize = (rawChunkBytes / blockAlign) * blockAlign;
        var offset = 0;

        void OnStarting(MediaStreamSource sender, MediaStreamSourceStartingEventArgs args)
        {
            offset = 0;
            args.Request.SetActualStartPosition(TimeSpan.Zero);
        }

        void OnSampleRequested(MediaStreamSource sender, MediaStreamSourceSampleRequestedEventArgs args)
        {
            if (cancellationToken.IsCancellationRequested || offset >= pcm.DataLength)
            {
                args.Request.Sample = null;
                return;
            }

            var remaining = pcm.DataLength - offset;
            var count = Math.Min(chunkSize, remaining);
            var chunk = new byte[count];
            System.Buffer.BlockCopy(wavBytes, pcm.DataOffset + offset, chunk, 0, count);

            using var writer = new DataWriter();
            writer.WriteBytes(chunk);
            var buffer = writer.DetachBuffer();
            var timestamp = TimeSpan.FromSeconds((double)offset / pcm.ByteRate);
            var sampleDuration = TimeSpan.FromSeconds((double)count / pcm.ByteRate);
            var sample = MediaStreamSample.CreateFromBuffer(buffer, timestamp);
            sample.Duration = sampleDuration;

            offset += count;
            args.Request.Sample = sample;
        }

        MediaStreamSource? source = null;
        try
        {
            var audioProperties = AudioEncodingProperties.CreatePcm(pcm.SampleRate, pcm.Channels, pcm.BitsPerSample);
            var streamDescriptor = new AudioStreamDescriptor(audioProperties);
            var duration = TimeSpan.FromSeconds((double)pcm.DataLength / pcm.ByteRate);
            source = new MediaStreamSource(streamDescriptor)
            {
                CanSeek = false,
                Duration = duration,
            };
            source.Starting += OnStarting;
            source.SampleRequested += OnSampleRequested;

            var profile = MediaEncodingProfile.CreateMp3(AudioEncodingQuality.Low);
            profile.Audio = AudioEncodingProperties.CreateMp3(TargetSampleRate, TargetChannelCount, TargetBitrate);

            var transcoder = new MediaTranscoder();
            using var destination = new InMemoryRandomAccessStream();
            var prepared = await transcoder
                .PrepareMediaStreamSourceTranscodeAsync(source, destination, profile)
                .AsTask(cancellationToken)
                .ConfigureAwait(false);

            if (!prepared.CanTranscode)
            {
                var permanentlyUnavailable = prepared.FailureReason == TranscodeFailureReason.CodecNotFound;
                _logger?.LogWarning(
                    "[ANKI] Media Foundation cannot transcode WAV to MP3 (reason={0}).",
                    prepared.FailureReason);
                return new Mp3TranscodeResult(null, IsCodecPermanentlyUnavailable: permanentlyUnavailable);
            }

            await prepared.TranscodeAsync().AsTask(cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();

            if (destination.Size == 0)
            {
                _logger?.LogWarning("[ANKI] Media Foundation MP3 transcoder produced an empty output stream.");
                return new Mp3TranscodeResult(null);
            }

            destination.Seek(0);
            using var reader = destination.AsStreamForRead();
            using var output = new MemoryStream(checked((int)destination.Size));
            await reader.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
            var mp3Bytes = output.ToArray();
            return mp3Bytes.Length > 0
                ? new Mp3TranscodeResult(mp3Bytes)
                : new Mp3TranscodeResult(null);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (COMException ex) when (ex.HResult is MfETopoCodecNotFound or RegDbEClassNotReg)
        {
            _logger?.LogWarning("[ANKI] Media Foundation MP3 codec was not found: {0}", ex.Message);
            return new Mp3TranscodeResult(null, IsCodecPermanentlyUnavailable: true);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning("[ANKI] Media Foundation MP3 transcoding failed: {0}", ex.Message);
            return new Mp3TranscodeResult(null);
        }
        finally
        {
            if (source is not null)
            {
                source.Starting -= OnStarting;
                source.SampleRequested -= OnSampleRequested;
            }
        }
    }

    internal static bool TryParsePcmWav(byte[] wavBytes, out PcmWavLayout layout)
    {
        layout = default;
        if (wavBytes.Length < 44)
            return false;

        if (!MatchesAscii(wavBytes, 0, "RIFF"u8) || !MatchesAscii(wavBytes, 8, "WAVE"u8))
            return false;

        var hasFormat = false;
        uint sampleRate = 0;
        uint channels = 0;
        uint bitsPerSample = 0;
        uint blockAlign = 0;
        uint byteRate = 0;
        var hasData = false;
        var dataOffset = 0;
        var dataLength = 0;

        var position = 12;
        while (position + 8 <= wavBytes.Length)
        {
            var chunkSize = BitConverter.ToUInt32(wavBytes, position + 4);
            var payloadStart = position + 8;
            if (payloadStart > wavBytes.Length)
                break;

            var available = wavBytes.Length - payloadStart;
            var boundedSize = (int)Math.Min(chunkSize, (uint)available);

            if (MatchesAscii(wavBytes, position, "fmt "u8))
            {
                if (boundedSize < 16)
                    return false;

                var audioFormat = BitConverter.ToUInt16(wavBytes, payloadStart);
                if (audioFormat != 1)
                    return false;

                channels = BitConverter.ToUInt16(wavBytes, payloadStart + 2);
                sampleRate = BitConverter.ToUInt32(wavBytes, payloadStart + 4);
                byteRate = BitConverter.ToUInt32(wavBytes, payloadStart + 8);
                blockAlign = BitConverter.ToUInt16(wavBytes, payloadStart + 12);
                bitsPerSample = BitConverter.ToUInt16(wavBytes, payloadStart + 14);
                if (channels == 0 || sampleRate == 0 || bitsPerSample == 0)
                    return false;

                if (blockAlign == 0)
                    blockAlign = channels * (bitsPerSample / 8);
                if (byteRate == 0)
                    byteRate = sampleRate * blockAlign;
                if (blockAlign == 0 || byteRate == 0)
                    return false;

                hasFormat = true;
            }
            else if (MatchesAscii(wavBytes, position, "data"u8))
            {
                dataOffset = payloadStart;
                dataLength = boundedSize;
                hasData = true;
            }

            if (hasFormat && hasData)
                break;

            var paddedSize = chunkSize + (chunkSize & 1);
            var next = (long)payloadStart + paddedSize;
            if (next <= position || next > wavBytes.Length)
                break;
            position = (int)next;
        }

        if (!hasFormat || !hasData || dataLength <= 0)
            return false;

        layout = new PcmWavLayout(sampleRate, channels, bitsPerSample, blockAlign, byteRate, dataOffset, dataLength);
        return true;
    }

    private static bool MatchesAscii(byte[] buffer, int offset, ReadOnlySpan<byte> tag)
        => buffer.AsSpan(offset, tag.Length).SequenceEqual(tag);

    internal readonly record struct PcmWavLayout(
        uint SampleRate,
        uint Channels,
        uint BitsPerSample,
        uint BlockAlign,
        uint ByteRate,
        int DataOffset,
        int DataLength);
}
