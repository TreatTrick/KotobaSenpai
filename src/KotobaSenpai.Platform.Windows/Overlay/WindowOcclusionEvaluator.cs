using System.Globalization;
using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.Logging;
using KotobaSenpai.Core.TargetWindow;
using static KotobaSenpai.Core.TargetWindow.WindowOcclusionGeometry;
using static KotobaSenpai.Platform.Windows.Overlay.WindowNativeMethods;

namespace KotobaSenpai.Platform.Windows.Overlay;

/// <summary>Collects native occluders and reports changes in their coverage diagnostics.</summary>
internal sealed class WindowOcclusionEvaluator(ILogger? logger, IOverlayWindowRegistry? windowRegistry = null)
{
    private const long WsExLayered = 0x00080000;
    private readonly ILogger? _logger = logger;
    private readonly IOverlayWindowRegistry? _windowRegistry = windowRegistry;
    private string? _lastDiagnosticState;

    public void Reset() => _lastDiagnosticState = null;

    internal readonly record struct OcclusionCandidate(
        nint Handle,
        ScreenRect Bounds,
        long ExtendedStyle,
        bool IsAuxiliary,
        int CloakResult,
        uint CloakedFlags);

    internal readonly record struct EvaluatedCandidate(
        nint Handle,
        ScreenRect Bounds,
        long ExtendedStyle,
        string Exclusion,
        int CloakResult,
        uint CloakedFlags);

    public bool IsOccluded(ScreenRect targetBounds, nint targetHandle)
    {
        var auxiliaryWindowHandles = _windowRegistry?.Snapshot();
        var rawCandidates = new List<OcclusionCandidate>();
        for (var above = WindowNativeMethods.GetWindow(targetHandle, GwHwndPrev);
             above != nint.Zero;
             above = WindowNativeMethods.GetWindow(above, GwHwndPrev))
        {
            if (!WindowNativeMethods.IsWindowVisible(above)
                || WindowNativeMethods.IsIconic(above)
                || !WindowNativeMethods.GetWindowRect(above, out var rect)
                || rect.Right <= rect.Left
                || rect.Bottom <= rect.Top)
                continue;

            var occluderBounds = new ScreenRect(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top);
            if (!HasPositiveAreaIntersection(targetBounds, occluderBounds))
                continue;
            var extendedStyle = WindowNativeMethods.GetWindowLongPtr(above, GwlExStyle).ToInt64();
            var isAuxiliary = auxiliaryWindowHandles?.Contains(new WindowHandle(above)) == true;
            var cloakResult = WindowNativeMethods.DwmGetWindowAttribute(above, DwmwaCloaked, out var cloaked, sizeof(uint));
            rawCandidates.Add(new OcclusionCandidate(above, occluderBounds, extendedStyle, isAuxiliary, cloakResult, cloaked));
        }

        var (occluded, occlusionRatio, evaluated, occluderCount) = EvaluateCandidates(targetBounds, rawCandidates);
        LogOcclusionEvaluation(targetHandle, targetBounds, evaluated, occluderCount, occlusionRatio, occluded);
        return occluded;
    }

    internal static (bool Occluded, double Ratio, List<EvaluatedCandidate> Evaluated, int OccluderCount) EvaluateCandidates(
        ScreenRect targetBounds,
        IReadOnlyList<OcclusionCandidate> rawCandidates)
    {
        var occluders = new List<ScreenRect>();
        var evaluated = new List<EvaluatedCandidate>(rawCandidates.Count);
        foreach (var candidate in rawCandidates)
        {
            var exclusion = ClassifyExclusion(
                candidate.IsAuxiliary,
                candidate.ExtendedStyle,
                IsCloaked(candidate.CloakResult, candidate.CloakedFlags));
            evaluated.Add(new EvaluatedCandidate(
                candidate.Handle,
                candidate.Bounds,
                candidate.ExtendedStyle,
                exclusion,
                candidate.CloakResult,
                candidate.CloakedFlags));
            if (exclusion == "none")
                occluders.Add(candidate.Bounds);
        }

        var occluded = ExceedsOcclusionThreshold(targetBounds, occluders, out var ratio);
        return (occluded, ratio, evaluated, occluders.Count);
    }

    private void LogOcclusionEvaluation(nint targetHandle, ScreenRect targetBounds,
        IReadOnlyList<EvaluatedCandidate> candidates,
        int occluderCount, double ratio, bool occluded)
    {
        if (_logger is null)
            return;
        var state = $"{targetBounds}|{string.Join(";", candidates.Select(window => $"{window.Handle}:{window.Bounds}:{window.ExtendedStyle:X}:{window.Exclusion}"))}";
        if (state == _lastDiagnosticState)
            return;
        _lastDiagnosticState = state;
        _logger.Log(LogLevel.Trace, null, "[OVERLAY] Occlusion evaluated: targetHandle={0}, targetBounds={1}, occlusionRatio={2:R}, hideAboveRatio={3:R}, occluded={4}, occluderCount={5}, intersectingWindowCount={6}.",
            targetHandle, targetBounds, ratio, OcclusionHideThreshold, occluded, occluderCount, candidates.Count);
        foreach (var window in candidates)
        {
            var classNameBuffer = new char[256];
            var classNameLength = WindowNativeMethods.GetClassName(window.Handle, classNameBuffer, classNameBuffer.Length);
            var className = classNameLength > 0 ? new string(classNameBuffer, 0, classNameLength) : string.Empty;
            var threadId = WindowNativeMethods.GetWindowThreadProcessId(window.Handle, out var processId);
            if (threadId == 0) processId = 0;
            _logger.Log(LogLevel.Trace, null, "[OVERLAY] Occlusion candidate: hwnd={0}, processId={1}, className={2}, exStyle=0x{3:X}, bounds={4}, clientIntersection={5}, exclusion={6}, cloaked={7}.",
                window.Handle, processId, className, window.ExtendedStyle, window.Bounds,
                window.Bounds.ClampTo(targetBounds), window.Exclusion, window.CloakResult >= 0 ? window.CloakedFlags.ToString(CultureInfo.InvariantCulture) : "unknown");
        }
    }

    internal static bool IsCloaked(int dwmResult, uint cloakedFlags)
        => dwmResult >= 0 && cloakedFlags != 0;

    internal static string ClassifyExclusion(bool isAuxiliary, long extendedStyle, bool isCloaked)
        => isAuxiliary ? "auxiliary"
            : isCloaked ? "cloaked"
            : !CanOcclude(extendedStyle) ? "layered-click-through"
            : "none";

    internal static bool CanOcclude(long extendedStyle)
    {
        // A layered click-through helper can span transparent desktop areas; its outer rectangle is not a solid occluder.
        const long clickThroughLayered = WsExLayered | WsExTransparent;
        return (extendedStyle & clickThroughLayered) != clickThroughLayered;
    }
}
