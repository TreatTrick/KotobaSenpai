using KotobaSenpai.Core.TargetWindow;
using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Platform.Windows.Overlay;

namespace KotobaSenpai.Platform.Windows.Tests;

public sealed class TargetWindowTrackerTests
{
    [Theory]
    [InlineData(10u, 20u, false, true)]
    [InlineData(11u, 20u, false, false)]
    [InlineData(10u, 21u, false, false)]
    [InlineData(10u, 20u, true, false)]
    public void Reused_or_destroyed_window_identity_is_not_the_selected_target(uint thread, uint process, bool destroyed, bool expected)
        => Assert.Equal(expected, TargetWindowSnapshotReader.IsSameIdentity(10, 20, thread, process, destroyed));

    [Theory]
    [InlineData(0x2800A8L)]
    [InlineData(0x80020L)]
    public void Click_through_layered_helper_bounds_are_not_solid_occluders(long extendedStyle)
    {
        Assert.False(WindowOcclusionEvaluator.CanOcclude(extendedStyle));
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(0x200100L)]
    [InlineData(0x80000L)]
    [InlineData(0x80L)]
    public void Normal_layered_and_tool_windows_still_occlude(long extendedStyle)
    {
        Assert.True(WindowOcclusionEvaluator.CanOcclude(extendedStyle));
    }

    [Fact]
    public void Foreground_events_are_relevant_even_when_the_event_hwnd_is_another_window()
    {
        Assert.True(WinEventTargetWindowTracker.IsRelevantEvent(0x0003, (nint)2, (nint)1, 99, 99));
    }

    [Fact]
    public void Window_events_are_relevant_for_target_and_occluding_windows()
    {
        Assert.True(WinEventTargetWindowTracker.IsRelevantEvent(0x800B, (nint)1, (nint)1, 0, 0));
        Assert.True(WinEventTargetWindowTracker.IsRelevantEvent(0x800B, (nint)2, (nint)1, 0, 0));
        Assert.True(WinEventTargetWindowTracker.IsRelevantEvent(0x8002, (nint)2, (nint)1, 0, 0));
        Assert.True(WinEventTargetWindowTracker.IsRelevantEvent(0x8001, (nint)2, (nint)1, 0, 0));
        Assert.False(WinEventTargetWindowTracker.IsRelevantEvent(
            0x800B,
            (nint)2,
            (nint)1,
            0,
            0,
            new HashSet<WindowHandle> { new((nint)2) }));
        Assert.False(WinEventTargetWindowTracker.IsRelevantEvent(0x800B, (nint)1, (nint)1, 1, 0));
        Assert.False(WinEventTargetWindowTracker.IsRelevantEvent(0x800B, (nint)1, (nint)1, 0, 1));
    }

    [Fact]
    public void Reorder_events_are_relevant_for_z_order_changes()
    {
        Assert.True(WinEventTargetWindowTracker.IsRelevantEvent(0x8004, (nint)2, (nint)1, 0, 0));
        Assert.False(WinEventTargetWindowTracker.IsRelevantEvent(0x8004, (nint)2, (nint)1, 1, 0));
        Assert.False(WinEventTargetWindowTracker.IsRelevantEvent(0x8004, (nint)2, (nint)1, 0, 1));
    }

    [Fact]
    public void Invalid_target_is_reported_uncapturable_and_can_be_detached()
    {
        using var tracker = new WinEventTargetWindowTracker(new InlineUiThread());
        var target = new WindowTarget(new WindowHandle((nint)int.MaxValue), "missing", new ScreenRect(0, 0, 100, 100));

        var snapshot = tracker.Attach(target);

        Assert.False(snapshot.IsValid);
        Assert.False(snapshot.IsCapturable);
        tracker.Detach();
        Assert.Null(tracker.Current);
    }

    [Theory]
    [InlineData(1u)]
    [InlineData(2u)]
    [InlineData(4u)]
    public void Cloaked_windows_are_excluded_from_occlusion(uint cloakedFlags)
    {
        var targetBounds = new ScreenRect(0, 0, 800, 600);
        var candidates = new[]
        {
            new WindowOcclusionEvaluator.OcclusionCandidate((nint)2, targetBounds, 0L, IsAuxiliary: false, CloakResult: 0, CloakedFlags: cloakedFlags),
        };

        var result = WindowOcclusionEvaluator.EvaluateCandidates(targetBounds, candidates);

        Assert.False(result.Occluded);
        Assert.Equal(0.0, result.Ratio, precision: 10);
        Assert.Equal(0, result.OccluderCount);
        Assert.Equal("cloaked", Assert.Single(result.Evaluated).Exclusion);
    }

    [Fact]
    public void Uncloaked_and_failed_cloak_queries_still_treat_solid_windows_as_occluders()
    {
        var targetBounds = new ScreenRect(0, 0, 800, 600);

        var uncloaked = WindowOcclusionEvaluator.EvaluateCandidates(targetBounds,
        [
            new WindowOcclusionEvaluator.OcclusionCandidate((nint)2, targetBounds, 0L, IsAuxiliary: false, CloakResult: 0, CloakedFlags: 0),
        ]);
        Assert.Equal(1.0, uncloaked.Ratio, precision: 10);
        Assert.Equal(1, uncloaked.OccluderCount);
        Assert.Equal("none", Assert.Single(uncloaked.Evaluated).Exclusion);

        var failedQuery = WindowOcclusionEvaluator.EvaluateCandidates(targetBounds,
        [
            new WindowOcclusionEvaluator.OcclusionCandidate((nint)3, targetBounds, 0L, IsAuxiliary: false, CloakResult: -1, CloakedFlags: 1),
        ]);
        Assert.Equal(1.0, failedQuery.Ratio, precision: 10);
        Assert.Equal(1, failedQuery.OccluderCount);
        Assert.Equal("none", Assert.Single(failedQuery.Evaluated).Exclusion);
    }

    [Fact]
    public void Mixed_occlusion_candidates_only_count_solid_uncloaked_non_auxiliary_windows()
    {
        var targetBounds = new ScreenRect(0, 0, 800, 600);
        var smallSolid = new ScreenRect(0, 0, 100, 100);
        var candidates = new[]
        {
            new WindowOcclusionEvaluator.OcclusionCandidate((nint)2, targetBounds, 0L, IsAuxiliary: true, CloakResult: 0, CloakedFlags: 0),
            new WindowOcclusionEvaluator.OcclusionCandidate((nint)3, targetBounds, 0L, IsAuxiliary: false, CloakResult: 0, CloakedFlags: 2),
            new WindowOcclusionEvaluator.OcclusionCandidate((nint)4, targetBounds, 0x80020L, IsAuxiliary: false, CloakResult: 0, CloakedFlags: 0),
            new WindowOcclusionEvaluator.OcclusionCandidate((nint)5, smallSolid, 0L, IsAuxiliary: false, CloakResult: 0, CloakedFlags: 0),
        };

        var result = WindowOcclusionEvaluator.EvaluateCandidates(targetBounds, candidates);

        Assert.False(result.Occluded);
        Assert.Equal(1, result.OccluderCount);
        Assert.Equal(["auxiliary", "cloaked", "layered-click-through", "none"], result.Evaluated.Select(c => c.Exclusion).ToArray());
    }

    [Fact]
    public void Is_topmost_style_detects_ws_ex_topmost()
    {
        Assert.True(OverlayWindowNativeHost.IsTopmostStyle(WindowNativeMethods.WsExTopmost));
        Assert.True(OverlayWindowNativeHost.IsTopmostStyle(0x00080008L));
        Assert.False(OverlayWindowNativeHost.IsTopmostStyle(0L));
        Assert.False(OverlayWindowNativeHost.IsTopmostStyle(0x00080020L));
    }

    [Fact]
    public void Z_order_plan_handles_topmost_promotion_demotion_and_already_ordered_states()
    {
        const nint overlay = 100;
        const nint other = 200;

        Assert.Equal(new OverlayWindowNativeHost.ZOrderPlan(null, nint.Zero, KeepZOrder: true),
            OverlayWindowNativeHost.ComputeZOrderPlan(overlay, overlayIsTopmost: false, targetIsTopmost: false, targetPrevHandle: overlay));

        Assert.Equal(new OverlayWindowNativeHost.ZOrderPlan(null, WindowNativeMethods.HwndTopMost, KeepZOrder: false),
            OverlayWindowNativeHost.ComputeZOrderPlan(overlay, overlayIsTopmost: false, targetIsTopmost: true, targetPrevHandle: nint.Zero));

        Assert.Equal(new OverlayWindowNativeHost.ZOrderPlan(null, WindowNativeMethods.HwndTopMost, KeepZOrder: false),
            OverlayWindowNativeHost.ComputeZOrderPlan(overlay, overlayIsTopmost: true, targetIsTopmost: true, targetPrevHandle: nint.Zero));

        Assert.Equal(new OverlayWindowNativeHost.ZOrderPlan(WindowNativeMethods.HwndTopMost, other, KeepZOrder: false),
            OverlayWindowNativeHost.ComputeZOrderPlan(overlay, overlayIsTopmost: false, targetIsTopmost: true, targetPrevHandle: other));

        Assert.Equal(new OverlayWindowNativeHost.ZOrderPlan(null, other, KeepZOrder: false),
            OverlayWindowNativeHost.ComputeZOrderPlan(overlay, overlayIsTopmost: true, targetIsTopmost: true, targetPrevHandle: other));

        Assert.Equal(new OverlayWindowNativeHost.ZOrderPlan(null, nint.Zero, KeepZOrder: true),
            OverlayWindowNativeHost.ComputeZOrderPlan(overlay, overlayIsTopmost: true, targetIsTopmost: true, targetPrevHandle: overlay));

        Assert.Equal(new OverlayWindowNativeHost.ZOrderPlan(null, WindowNativeMethods.HwndNoTopMost, KeepZOrder: false),
            OverlayWindowNativeHost.ComputeZOrderPlan(overlay, overlayIsTopmost: true, targetIsTopmost: false, targetPrevHandle: overlay));

        Assert.Equal(new OverlayWindowNativeHost.ZOrderPlan(null, WindowNativeMethods.HwndNoTopMost, KeepZOrder: false),
            OverlayWindowNativeHost.ComputeZOrderPlan(overlay, overlayIsTopmost: true, targetIsTopmost: false, targetPrevHandle: nint.Zero));

        Assert.Equal(new OverlayWindowNativeHost.ZOrderPlan(WindowNativeMethods.HwndNoTopMost, other, KeepZOrder: false),
            OverlayWindowNativeHost.ComputeZOrderPlan(overlay, overlayIsTopmost: true, targetIsTopmost: false, targetPrevHandle: other));
    }
}
