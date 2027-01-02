using KotobaSenpai.Core.Speech;

namespace KotobaSenpai.Core.Anki;

/// <summary>Pre-synthesis identity and candidate filenames for an utterance exported to Anki.</summary>
public sealed record AnkiAudioDescriptor(
    string PreferredFileName,
    string FallbackWavFileName,
    int StyleId,
    string SerializedKana);

/// <summary>Encoded audio payload prepared for AnkiConnect <c>storeMediaFile</c>.</summary>
public sealed record AnkiAudioData(string FileName, string Base64Data);

/// <summary>Optional port that describes, synthesizes, and encodes utterance audio for Anki cards.</summary>
public interface IAnkiAudioProvider
{
    bool IsAvailable { get; }

    AnkiAudioDescriptor? TryDescribe(SpeechUtterance? utterance);

    Task<AnkiAudioData?> SynthesizeAndEncodeAsync(
        SpeechUtterance utterance,
        AnkiAudioDescriptor descriptor,
        CancellationToken cancellationToken = default);
}
