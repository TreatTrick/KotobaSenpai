using KotobaSenpai.Core.TargetWindow;

namespace KotobaSenpai.Core.Overlay;

/// <summary>Snapshot describing a non-modal recommendation banner rendered relative to a target window.</summary>
public sealed record OverlayRecommendation(
    WindowTarget Target,
    string Title,
    string Message,
    string DownloadLabel,
    string OpenSettingsLabel,
    string OptOutLabel,
    string DismissLabel,
    Action OnDownload,
    Action OnOpenSettings,
    Action OnOptOut,
    Action OnDismiss,
    bool IsDownloading = false,
    double? DownloadProgressPercent = null,
    string? StatusText = null,
    bool IsError = false,
    string? CancelLabel = null,
    Action? OnCancel = null);
