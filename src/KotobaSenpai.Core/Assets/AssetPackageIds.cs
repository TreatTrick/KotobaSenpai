namespace KotobaSenpai.Core.Assets;

/// <summary>
/// Canonical identifiers for KotobaSenpai's ten single-upstream modular asset packages.
/// </summary>
public static class AssetPackageIds
{
    public const string UniDic = "unidic";
    public const string Jmdict = "jmdict";
    public const string PitchAccentDict = "pitch-accent-dict";
    public const string PitchAccentModel = "pitch-accent-model";
    public const string OcrMeikiDetect = "ocr-meiki-detect";
    public const string OcrMeikiRec = "ocr-meiki-rec";
    public const string OcrPpOcrV5 = "ocr-ppocrv5";
    public const string TtsOpenJtalkDic = "tts-openjtalk-dic";
    public const string TtsVoicevoxNemo = "tts-voicevox-nemo";
    public const string OcrVerticalNdlocr = "ocr-vertical-ndlocr";

    /// <summary>Core packages presented as one indivisible Core Resource Pack card in the UI.</summary>
    public static readonly IReadOnlyList<string> CorePackageIds =
    [
        UniDic,
        Jmdict,
        PitchAccentDict,
        PitchAccentModel,
        OcrMeikiDetect,
        OcrMeikiRec,
        OcrPpOcrV5,
    ];

    /// <summary>Optional packages grouped under the Voice Pack UI card.</summary>
    public static readonly IReadOnlyList<string> VoicePackPackageIds =
    [
        TtsOpenJtalkDic,
        TtsVoicevoxNemo,
    ];

    /// <summary>Optional packages grouped under the Vertical OCR Pack UI card.</summary>
    public static readonly IReadOnlyList<string> VerticalOcrPackageIds =
    [
        OcrVerticalNdlocr,
    ];

    /// <summary>Optional on-demand packages that users can install or uninstall outside the Core bundle.</summary>
    public static readonly IReadOnlyList<string> OptionalPackageIds =
    [
        TtsOpenJtalkDic,
        TtsVoicevoxNemo,
        OcrVerticalNdlocr,
    ];

    /// <summary>All known asset package IDs in canonical order.</summary>
    public static readonly IReadOnlyList<string> AllPackageIds =
    [
        UniDic,
        Jmdict,
        PitchAccentDict,
        PitchAccentModel,
        OcrMeikiDetect,
        OcrMeikiRec,
        OcrPpOcrV5,
        TtsOpenJtalkDic,
        TtsVoicevoxNemo,
        OcrVerticalNdlocr,
    ];

    public static bool IsCore(string packageId) =>
        packageId is UniDic or Jmdict or PitchAccentDict or PitchAccentModel or OcrMeikiDetect or OcrMeikiRec or OcrPpOcrV5;

    public static bool IsOptional(string packageId) =>
        packageId is TtsOpenJtalkDic or TtsVoicevoxNemo or OcrVerticalNdlocr;
}
