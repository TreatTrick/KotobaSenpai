namespace KotobaSenpai.Core.Speech;

/// <summary>Port for playing WAV byte buffers with immediate stop/interruption semantics.</summary>
public interface IAudioPlayer
{
    Task PlayWavAsync(byte[] wavBytes, CancellationToken cancellationToken = default);

    void Stop();
}
