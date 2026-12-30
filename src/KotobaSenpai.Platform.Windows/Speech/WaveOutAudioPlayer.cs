using System.Buffers.Binary;
using System.Runtime.InteropServices;
using KotobaSenpai.Core.Speech;

namespace KotobaSenpai.Platform.Windows.Speech;

/// <summary>
/// Lightweight Win32 <c>winmm.dll</c> <c>waveOut</c> WAV player with immediate interruption via <c>waveOutReset</c>.
/// </summary>
public sealed class WaveOutAudioPlayer : IAudioPlayer, IDisposable
{
    private const uint WaveMapper = 0xFFFFFFFF;
    private const uint CallbackEvent = 0x00050000;
    private const uint WhdrDone = 0x00000001;
    private const int MmsyserrNoerror = 0;

    private readonly object _gate = new();
    private nint _activeDevice;
    private ManualResetEvent? _activeInterrupt;
    private bool _disposed;

    public Task PlayWavAsync(byte[] wavBytes, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(wavBytes);
        if (_disposed || wavBytes.Length == 0 || cancellationToken.IsCancellationRequested)
            return Task.CompletedTask;

        if (!TryParsePcmWav(wavBytes, out var format, out var pcmOffset, out var pcmLength))
            return Task.CompletedTask;

        Stop();
        return Task.Run(() => PlayPcmBlocking(wavBytes, format, pcmOffset, pcmLength, cancellationToken), cancellationToken);
    }

    public void Stop()
    {
        nint device;
        ManualResetEvent? interrupt;
        lock (_gate)
        {
            device = _activeDevice;
            interrupt = _activeInterrupt;
            interrupt?.Set();
        }

        if (device != nint.Zero)
        {
            try { _ = waveOutReset(device); }
            catch { /* Ignore errors if device closed concurrently. */ }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
        }
        Stop();
    }

    private void PlayPcmBlocking(byte[] wavBytes, WaveFormatEx format, int pcmOffset, int pcmLength, CancellationToken cancellationToken)
    {
        using var doneEvent = new AutoResetEvent(false);
        using var interruptEvent = new ManualResetEvent(false);
        using var cancelRegistration = cancellationToken.Register(() =>
        {
            nint dev;
            lock (_gate)
                dev = _activeDevice;
            interruptEvent.Set();
            if (dev != nint.Zero)
            {
                try { _ = waveOutReset(dev); }
                catch { /* Device already closed. */ }
            }
        });

        var eventHandle = doneEvent.SafeWaitHandle.DangerousGetHandle();
        var openResult = waveOutOpen(out var device, WaveMapper, ref format, eventHandle, nint.Zero, CallbackEvent);
        if (openResult != MmsyserrNoerror || device == nint.Zero)
            return;

        lock (_gate)
        {
            if (_disposed || cancellationToken.IsCancellationRequested)
            {
                _ = waveOutClose(device);
                return;
            }
            _activeDevice = device;
            _activeInterrupt = interruptEvent;
        }

        var pinnedPcm = GCHandle.Alloc(wavBytes, GCHandleType.Pinned);
        var header = new WaveHdr
        {
            Data = pinnedPcm.AddrOfPinnedObject() + pcmOffset,
            BufferLength = (uint)pcmLength,
            Flags = 0,
        };
        var prepared = false;
        try
        {
            if (waveOutPrepareHeader(device, ref header, (uint)Marshal.SizeOf<WaveHdr>()) != MmsyserrNoerror)
                return;
            prepared = true;

            if (waveOutWrite(device, ref header, (uint)Marshal.SizeOf<WaveHdr>()) != MmsyserrNoerror)
                return;

            WaitHandle[] waits = [doneEvent, interruptEvent];
            while ((header.Flags & WhdrDone) == 0 && !cancellationToken.IsCancellationRequested)
            {
                var signaled = WaitHandle.WaitAny(waits, TimeSpan.FromMilliseconds(250));
                if (signaled == 1)
                    break;
            }

            if ((header.Flags & WhdrDone) == 0)
                _ = waveOutReset(device);
        }
        finally
        {
            lock (_gate)
            {
                if (_activeDevice == device)
                    _activeDevice = nint.Zero;
                if (ReferenceEquals(_activeInterrupt, interruptEvent))
                    _activeInterrupt = null;
            }

            if (prepared)
                _ = waveOutUnprepareHeader(device, ref header, (uint)Marshal.SizeOf<WaveHdr>());
            pinnedPcm.Free();
            _ = waveOutClose(device);
        }
    }

    internal static bool TryParsePcmWav(byte[] wavBytes, out WaveFormatEx format, out int dataOffset, out int dataLength)
    {
        format = default;
        dataOffset = 0;
        dataLength = 0;

        if (wavBytes.Length < 44)
            return false;

        var span = wavBytes.AsSpan();
        if (!span[0..4].SequenceEqual("RIFF"u8) || !span[8..12].SequenceEqual("WAVE"u8))
            return false;

        var hasFmt = false;
        var hasData = false;
        var offset = 12;

        while (offset + 8 <= span.Length)
        {
            var chunkId = span.Slice(offset, 4);
            var chunkSize = BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(offset + 4, 4));
            var payloadStart = offset + 8;
            if (chunkSize > (uint)(span.Length - payloadStart))
                break;

            if (chunkId.SequenceEqual("fmt "u8) && chunkSize >= 16)
            {
                format = new WaveFormatEx
                {
                    FormatTag = BinaryPrimitives.ReadUInt16LittleEndian(span.Slice(payloadStart, 2)),
                    Channels = BinaryPrimitives.ReadUInt16LittleEndian(span.Slice(payloadStart + 2, 2)),
                    SamplesPerSec = BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(payloadStart + 4, 4)),
                    AvgBytesPerSec = BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(payloadStart + 8, 4)),
                    BlockAlign = BinaryPrimitives.ReadUInt16LittleEndian(span.Slice(payloadStart + 12, 2)),
                    BitsPerSample = BinaryPrimitives.ReadUInt16LittleEndian(span.Slice(payloadStart + 14, 2)),
                    Size = 0,
                };
                hasFmt = format.FormatTag == 1 && format.Channels > 0 && format.SamplesPerSec > 0 && format.BitsPerSample > 0;
            }
            else if (chunkId.SequenceEqual("data"u8))
            {
                dataOffset = payloadStart;
                dataLength = (int)chunkSize;
                hasData = dataLength > 0;
            }

            offset = payloadStart + (int)chunkSize + ((int)chunkSize & 1);
            if (hasFmt && hasData)
                return true;
        }

        return hasFmt && hasData;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    internal struct WaveFormatEx
    {
        public ushort FormatTag;
        public ushort Channels;
        public uint SamplesPerSec;
        public uint AvgBytesPerSec;
        public ushort BlockAlign;
        public ushort BitsPerSample;
        public ushort Size;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WaveHdr
    {
        public nint Data;
        public uint BufferLength;
        public uint BytesRecorded;
        public nint User;
        public uint Flags;
        public uint Loops;
        public nint Next;
        public nint Reserved;
    }

    [DllImport("winmm.dll")]
    private static extern int waveOutOpen(
        out nint hWaveOut,
        uint deviceId,
        ref WaveFormatEx format,
        nint callback,
        nint instance,
        uint flags);

    [DllImport("winmm.dll")]
    private static extern int waveOutPrepareHeader(nint hWaveOut, ref WaveHdr header, uint size);

    [DllImport("winmm.dll")]
    private static extern int waveOutWrite(nint hWaveOut, ref WaveHdr header, uint size);

    [DllImport("winmm.dll")]
    private static extern int waveOutReset(nint hWaveOut);

    [DllImport("winmm.dll")]
    private static extern int waveOutUnprepareHeader(nint hWaveOut, ref WaveHdr header, uint size);

    [DllImport("winmm.dll")]
    private static extern int waveOutClose(nint hWaveOut);
}
