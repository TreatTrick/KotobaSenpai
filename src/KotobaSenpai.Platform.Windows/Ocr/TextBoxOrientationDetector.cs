using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.Logging;
using KotobaSenpai.Core.Ocr;
using KotobaSenpai.Core.TargetWindow;

namespace KotobaSenpai.Platform.Windows.Ocr;

/// <summary>
/// Engine-agnostic orientation detector that combines an <see cref="ITextBoxDetector"/>, pixel-level text-presence
/// filtering, and <see cref="OcrOrientationDecider"/> while returning the raw detected boxes for downstream reuse.
/// </summary>
public sealed class TextBoxOrientationDetector : IOcrOrientationDetector
{
    private readonly ITextBoxDetector _textBoxDetector;
    private readonly ILogger? _logger;
    private readonly Func<CapturedFrame, ScreenRect, bool> _textPresencePredicate;

    public TextBoxOrientationDetector(
        ITextBoxDetector textBoxDetector,
        ILogger? logger = null,
        Func<CapturedFrame, ScreenRect, bool>? textPresencePredicate = null)
    {
        _textBoxDetector = textBoxDetector ?? throw new ArgumentNullException(nameof(textBoxDetector));
        _logger = logger;
        _textPresencePredicate = textPresencePredicate
            ?? ((frame, box) => OcrTextPresenceFilter.HasTextPresence(frame.Bgra32.Span, frame.Width, frame.Height, box));
    }

    public OcrOrientationProbeResult DetectOrientation(CapturedFrame frame, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(frame);
        cancellationToken.ThrowIfCancellationRequested();

        var rawBoxes = _textBoxDetector.DetectTextBoxes(frame, cancellationToken);
        if (rawBoxes.Count == 0)
        {
            var emptyDecision = OcrOrientationDecider.Evaluate(rawBoxes);
            _logger?.LogInformation(
                "OcrOrientation: detected {0} (hBoxes=0 hArea=0, vBoxes=0 vArea=0, rawBoxes=0, filteredOut=0)",
                emptyDecision.Orientation);
            return new OcrOrientationProbeResult(emptyDecision.Orientation, rawBoxes, emptyDecision);
        }

        var presentBoxes = new List<ScreenRect>(rawBoxes.Count);
        var filteredOut = 0;
        for (var i = 0; i < rawBoxes.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var box = rawBoxes[i];
            // Only scan orientation-eligible boxes; degenerate and ambiguous boxes are ignored by OcrOrientationDecider.
            if (box.Width <= 0 || box.Height <= 0
                || (box.Width < box.Height && box.Height <= box.Width * OcrOrientationDecider.VerticalAspectRatioThreshold))
            {
                continue;
            }

            if (_textPresencePredicate(frame, box))
                presentBoxes.Add(box);
            else
                filteredOut++;
        }

        var decision = OcrOrientationDecider.Evaluate(presentBoxes);
        _logger?.LogInformation(
            "OcrOrientation: detected {0} (hBoxes={1} hArea={2}, vBoxes={3} vArea={4}, rawBoxes={5}, filteredOut={6})",
            decision.Orientation,
            decision.HorizontalBoxCount,
            decision.HorizontalArea,
            decision.VerticalBoxCount,
            decision.VerticalArea,
            rawBoxes.Count,
            filteredOut);
        // Forward rawBoxes so downstream recognizers retain neighbor boxes for left-context clipping protection and cluster refinement.
        return new OcrOrientationProbeResult(decision.Orientation, rawBoxes, decision);
    }
}
