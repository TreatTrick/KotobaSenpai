using System.Security.Cryptography;
using System.Text;

namespace KotobaSenpai.Core.Anki;

/// <summary>Deterministic content-addressed filenames for AnkiConnect media deduplication.</summary>
public static class AnkiMediaNaming
{
    public const string VoicevoxNemoEngineId = "voicevox-nemo";
    public const string Mp3FormatTag = "mp3-64k";
    public const string WavFormatTag = "wav-24k";

    public static string BuildScreenshotFileName(ReadOnlySpan<byte> encodedJpegBytes)
        => $"kotobasenpai_img_{HashPrefix16(encodedJpegBytes)}.jpg";

    public static string BuildAudioFileName(
        string engineId,
        int styleId,
        string formatTag,
        string serializedKana,
        string extension)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(engineId);
        ArgumentException.ThrowIfNullOrWhiteSpace(formatTag);
        ArgumentException.ThrowIfNullOrWhiteSpace(serializedKana);
        ArgumentException.ThrowIfNullOrWhiteSpace(extension);

        var normalizedExtension = extension.Trim().TrimStart('.').ToLowerInvariant();
        var key = $"v1|{engineId.Trim()}|{styleId}|{formatTag.Trim()}|{serializedKana}";
        var keyBytes = Encoding.UTF8.GetBytes(key);
        return $"kotobasenpai_tts_{HashPrefix16(keyBytes)}.{normalizedExtension}";
    }

    public static string BuildVoicevoxAudioFileName(int styleId, string serializedKana, bool useWav)
        => BuildAudioFileName(
            VoicevoxNemoEngineId,
            styleId,
            useWav ? WavFormatTag : Mp3FormatTag,
            serializedKana,
            useWav ? "wav" : "mp3");

    private static string HashPrefix16(ReadOnlySpan<byte> data)
    {
        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(data, hash);
        return Convert.ToHexStringLower(hash[..8]);
    }
}
