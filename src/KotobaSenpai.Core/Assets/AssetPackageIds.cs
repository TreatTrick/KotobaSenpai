namespace KotobaSenpai.Core.Assets;

/// <summary>
/// Canonical identifiers for KotobaSenpai's six modular asset packages.
/// </summary>
public static class AssetPackageIds
{
    public const string UniDic = "unidic";
    public const string Jmdict = "jmdict";
    public const string PitchAccent = "pitch-accent";
    public const string OcrCore = "ocr-core";
    public const string TtsVoicevoxNemo = "tts-voicevox-nemo";
    public const string OcrVerticalNdlocr = "ocr-vertical-ndlocr";

    /// <summary>Core packages presented as one indivisible bundle during onboarding.</summary>
    public static readonly IReadOnlyList<string> CorePackageIds =
    [
        UniDic,
        Jmdict,
        PitchAccent,
        OcrCore,
    ];

    /// <summary>Optional on-demand packages that users can install or uninstall independently.</summary>
    public static readonly IReadOnlyList<string> OptionalPackageIds =
    [
        TtsVoicevoxNemo,
        OcrVerticalNdlocr,
    ];

    /// <summary>All known asset package IDs in canonical order.</summary>
    public static readonly IReadOnlyList<string> AllPackageIds =
    [
        UniDic,
        Jmdict,
        PitchAccent,
        OcrCore,
        TtsVoicevoxNemo,
        OcrVerticalNdlocr,
    ];

    public static bool IsCore(string packageId) =>
        packageId is UniDic or Jmdict or PitchAccent or OcrCore;

    public static bool IsOptional(string packageId) =>
        packageId is TtsVoicevoxNemo or OcrVerticalNdlocr;
}
