namespace KotobaSenpai.Core.Speech;

/// <summary>Port for offline or remote Japanese speech synthesis from engine-agnostic prosody utterances.</summary>
public interface ISpeechSynthesizer
{
    bool IsAvailable { get; }

    event EventHandler? AvailabilityChanged;

    Task<byte[]> SynthesizeWavAsync(SpeechUtterance utterance, int styleId, CancellationToken cancellationToken = default);
}
