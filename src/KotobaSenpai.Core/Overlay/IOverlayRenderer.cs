
namespace KotobaSenpai.Core.Overlay;

/// <summary>Port: shows/hides the underline overlay above the target window.</summary>
public interface IOverlayRenderer
{
    /// <summary>Checks publication eligibility on the rendering thread immediately before displaying the session.</summary>
    void Show(WordOverlaySession session, Func<bool>? canRender = null);

    void Hide();

    /// <summary>Hides presentation while retaining the last session until a fresh result is published.</summary>
    void Suspend();

    /// <summary>Shows or updates a non-modal, non-activating recommendation banner near the target window.</summary>
    void ShowRecommendation(OverlayRecommendation recommendation) { }

    /// <summary>Updates recommendation banner content only if it is already visible (never re-opens an auto-hidden banner).</summary>
    void UpdateRecommendationIfVisible(OverlayRecommendation recommendation) { }

    /// <summary>Hides any currently displayed recommendation banner.</summary>
    void HideRecommendation() { }
}
