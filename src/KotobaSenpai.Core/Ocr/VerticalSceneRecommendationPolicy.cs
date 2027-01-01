using KotobaSenpai.Core.Settings;

namespace KotobaSenpai.Core.Ocr;

/// <summary>
/// Thread-safe anti-false-positive policy determining when to recommend installing the optional vertical OCR pack.
/// Blank/0-box frames never trigger and always reset the per-window consecutive counter.
/// Duplicate stabilization samples sharing the same recognition ID are never double-counted.
/// </summary>
public sealed class VerticalSceneRecommendationPolicy
{
    public static readonly TimeSpan DefaultCooldown = TimeSpan.FromHours(24);
    public const int RequiredConsecutiveVerticalOnlyFrames = 2;
    public const double MultiColumnVerticalAreaFactor = 1.2;

    private readonly SceneRecommendationPreferences _preferences;
    private readonly Func<DateTimeOffset> _clock;
    private readonly object _gate = new();
    private readonly HashSet<nint> _dismissedWindows = [];
    private readonly Dictionary<nint, int> _consecutiveVerticalOnlyCounts = [];
    private readonly Dictionary<nint, Guid> _lastCountedRecognitionIds = [];

    public VerticalSceneRecommendationPolicy(
        SceneRecommendationPreferences preferences,
        Func<DateTimeOffset>? clock = null)
    {
        _preferences = preferences ?? throw new ArgumentNullException(nameof(preferences));
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    public bool ShouldRecommend(
        nint windowHandle,
        OcrOrientationDecision decision,
        OcrOrientationMode mode,
        bool isVerticalModelInstalled,
        bool isVerticalModelInstalling,
        Guid? recognitionId = null)
    {
        if (mode != OcrOrientationMode.Auto || isVerticalModelInstalled || isVerticalModelInstalling)
        {
            ResetStreak(windowHandle);
            return false;
        }

        // Blank CGs and title screens with zero vertical boxes must never trigger and must reset stale streaks.
        if (decision.VerticalBoxCount <= 0)
        {
            ResetStreak(windowHandle);
            return false;
        }

        if (_preferences.VerticalRecommendationOptOut)
            return false;

        var cooldownUntil = _preferences.VerticalRecommendationCooldownUntilUtc;
        if (cooldownUntil is { } until && _clock() < until)
            return false;

        lock (_gate)
        {
            if (_dismissedWindows.Contains(windowHandle))
                return false;

            // Strong single-frame multi-column vertical dominance triggers immediately.
            if (decision.VerticalBoxCount >= 2
                && decision.VerticalArea > decision.HorizontalArea * MultiColumnVerticalAreaFactor)
            {
                ClearStreakLocked(windowHandle);
                return true;
            }

            // A single vertical-only frame requires confirmation across two consecutive distinct recognitions.
            if (decision.VerticalBoxCount >= 1 && decision.HorizontalBoxCount == 0)
            {
                if (recognitionId is { } id)
                {
                    if (_lastCountedRecognitionIds.TryGetValue(windowHandle, out var lastId) && lastId == id)
                        return false;
                    _lastCountedRecognitionIds[windowHandle] = id;
                }

                var nextCount = _consecutiveVerticalOnlyCounts.GetValueOrDefault(windowHandle) + 1;
                if (nextCount >= RequiredConsecutiveVerticalOnlyFrames)
                {
                    ClearStreakLocked(windowHandle);
                    return true;
                }

                _consecutiveVerticalOnlyCounts[windowHandle] = nextCount;
                return false;
            }

            ClearStreakLocked(windowHandle);
            return false;
        }
    }

    public void DismissForSession(nint windowHandle, TimeSpan? cooldown = null)
    {
        lock (_gate)
        {
            _dismissedWindows.Add(windowHandle);
            ClearStreakLocked(windowHandle);
        }

        var duration = cooldown ?? DefaultCooldown;
        if (duration > TimeSpan.Zero)
            _preferences.VerticalRecommendationCooldownUntilUtc = _clock().Add(duration);
    }

    public void SnoozeCooldown(TimeSpan cooldown)
    {
        if (cooldown <= TimeSpan.Zero)
            return;

        _preferences.VerticalRecommendationCooldownUntilUtc = _clock().Add(cooldown);
    }

    public void OptOutPermanently()
    {
        lock (_gate)
        {
            _consecutiveVerticalOnlyCounts.Clear();
            _lastCountedRecognitionIds.Clear();
        }

        _preferences.VerticalRecommendationOptOut = true;
    }

    public void ResetWindow(nint windowHandle)
    {
        lock (_gate)
        {
            _dismissedWindows.Remove(windowHandle);
            ClearStreakLocked(windowHandle);
        }
    }

    private void ResetStreak(nint windowHandle)
    {
        lock (_gate)
            ClearStreakLocked(windowHandle);
    }

    private void ClearStreakLocked(nint windowHandle)
    {
        _consecutiveVerticalOnlyCounts.Remove(windowHandle);
        _lastCountedRecognitionIds.Remove(windowHandle);
    }
}
