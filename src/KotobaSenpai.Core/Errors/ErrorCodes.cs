namespace KotobaSenpai.Core.Errors;

/// <summary>
/// Stable, locale-neutral user-visible error codes. Core/Platform exceptions carry these codes rather than
/// localized text; the App's presentation layer translates them into localized user messages by code. Each code
/// value maps one-to-one to a resource key in the neutral <c>Strings.resx</c>.
/// </summary>
public static class ErrorCodes
{
    public const string AppUpdateCheckFailed = nameof(AppUpdateCheckFailed);
    public const string AppUpdateRateLimited = nameof(AppUpdateRateLimited);
    public const string AppUpdateReleaseUnavailable = nameof(AppUpdateReleaseUnavailable);
    public const string AppUpdateDownloadFailed = nameof(AppUpdateDownloadFailed);
    public const string AppUpdateVerificationFailed = nameof(AppUpdateVerificationFailed);
    public const string AppUpdateInstallFailed = nameof(AppUpdateInstallFailed);
    public const string AppUpdateInstallUnavailable = nameof(AppUpdateInstallUnavailable);
    public const string AppUpdateInstallElevated = nameof(AppUpdateInstallElevated);
    public const string AppUpdateTimedOut = nameof(AppUpdateTimedOut);

    /// <summary>The desktop window picker could not initialize or complete.</summary>
    public const string WindowSelectionFailed = nameof(WindowSelectionFailed);

    /// <summary>meikiocr local model missing (MeikiOcrWordRecognizer/MeikiOcrEngine).</summary>
    public const string OcrModelMissing = nameof(OcrModelMissing);

    /// <summary>meikiocr inference failed (MeikiOcrWordRecognizer).</summary>
    public const string OcrInferenceFailed = nameof(OcrInferenceFailed);

    /// <summary>Overlay session has no target window specified (OverlayTargetMustBeSpecifiedRule).</summary>
    public const string OverlayTargetNotSpecified = nameof(OverlayTargetNotSpecified);

    /// <summary>Capture frame pixel data is too short (CapturedFrame).</summary>
    public const string FramePixelDataTooShort = nameof(FramePixelDataTooShort);

    /// <summary>Window enumeration failed (fallback code when the ViewModel refreshes).</summary>
    public const string WindowEnumerationFailed = nameof(WindowEnumerationFailed);

    /// <summary>Recognition failed (fallback code when the ViewModel recognizes).</summary>
    public const string RecognitionFailed = nameof(RecognitionFailed);

    /// <summary>Selected target is invalid, hidden, minimized, or has no client area.</summary>
    public const string TargetWindowUnavailable = nameof(TargetWindowUnavailable);

    /// <summary>Windows Graphics Capture is unavailable on this device.</summary>
    public const string WindowCaptureNotSupported = nameof(WindowCaptureNotSupported);

    /// <summary>The selected window could not be captured.</summary>
    public const string WindowCaptureFailed = nameof(WindowCaptureFailed);

    /// <summary>No valid frame arrived before the capture deadline.</summary>
    public const string WindowCaptureTimedOut = nameof(WindowCaptureTimedOut);

    /// <summary>UniDic dictionary missing (UniDicTokenizer / UniDicDictionaryInstaller).</summary>
    public const string UniDicDictionaryMissing = nameof(UniDicDictionaryMissing);

    /// <summary>UniDic dictionary present but its version/format/integrity is invalid (UniDicTokenizer / UniDicDictionaryInstaller).</summary>
    public const string UniDicDictionaryInvalid = nameof(UniDicDictionaryInvalid);

    /// <summary>UniDic dictionary extraction/installation failed (UniDicDictionaryInstaller).</summary>
    public const string UniDicInstallFailed = nameof(UniDicInstallFailed);

    /// <summary>No remote or cached asset catalog could be loaded.</summary>
    public const string AssetCatalogUnavailable = nameof(AssetCatalogUnavailable);

    /// <summary>The remote asset catalog signature was missing, invalid, or untrusted.</summary>
    public const string AssetCatalogSignatureInvalid = nameof(AssetCatalogSignatureInvalid);

    /// <summary>Downloading an asset package failed across all candidate mirrors.</summary>
    public const string AssetDownloadFailed = nameof(AssetDownloadFailed);

    /// <summary>An asset package failed integrity, size, or archive path-safety verification.</summary>
    public const string AssetVerificationFailed = nameof(AssetVerificationFailed);

    /// <summary>Extracting or committing an asset package to the local store failed.</summary>
    public const string AssetInstallFailed = nameof(AssetInstallFailed);

    /// <summary>No compatible release exists for the application's required package formatVersion.</summary>
    public const string AssetPackageIncompatible = nameof(AssetPackageIncompatible);

    /// <summary>Attempted to uninstall a required core asset package.</summary>
    public const string AssetUninstallNotAllowed = nameof(AssetUninstallNotAllowed);
}
