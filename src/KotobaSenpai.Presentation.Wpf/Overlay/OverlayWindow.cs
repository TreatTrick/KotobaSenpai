using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using KotobaSenpai.Core.Assets;
using KotobaSenpai.Core.Localization;
using KotobaSenpai.Core.Logging;
using KotobaSenpai.Core.Overlay;
using KotobaSenpai.Core.Settings;
using KotobaSenpai.Core.Anki;
using KotobaSenpai.Core.Speech;
using KotobaSenpai.Core.TargetWindow;

namespace KotobaSenpai.Presentation.Wpf.Overlay;

/// <summary>Coordinates target-relative overlay presentation and the lifetime of its annotation and hover modules.</summary>
internal sealed class OverlayWindow : Window
{
    internal const int WmDpiChanged = 0x02E0;
    private readonly OverlayAnnotationLayer _annotations = new();
    private Canvas _canvas => _annotations.Canvas;
    private readonly OverlayDiagnostics _diagnostics;
    private readonly OverlayHoverController _hover;
    private readonly PhrasePopup _phrasePopup;
    private OverlayRecommendationBanner? _recommendationBanner;
    private readonly ITargetWindowTracker? _tracker;
    private readonly ILogger? _logger;
    private readonly IRegionSelector? _regionSelector;
    private readonly IOverlayWindowRegistry? _windowRegistry;
    private readonly IOverlayNativeHost _nativeHost;
    private WordOverlaySession? _session;
    private WordOverlaySession? _renderedSession;
    private bool _presentationSuspended;
    private bool IsPresentationSuppressed => _presentationSuspended || _regionSelector?.IsSelecting == true;
    private TargetWindowSnapshot? _renderedSnapshot;
    private HwndSource? _hwndSource;
    private WindowHandle _ownerHandle;
    private double _fontScale;
    private double _renderedDpiScale = 1d;
    private double _pendingDpiScale;
    private bool _dpiRefreshPending;
    private int _edgePaddingPixels = 1;

    public OverlayWindow(
        IStringLocalizer? localizer = null,
        ITargetWindowTracker? tracker = null,
        ILogger? logger = null,
        IRegionSelector? regionSelector = null,
        IOverlayWindowRegistry? windowRegistry = null,
        IPopupMouseHook? mouseHook = null,
        IOverlayNativeHost? nativeHost = null,
        SpeechPlaybackCoordinator? speech = null,
        AnkiExportCoordinator? anki = null,
        IAssetSettingsNavigator? settingsNavigator = null)
    {
        _nativeHost = nativeHost ?? NullOverlayNativeHost.Instance;
        _phrasePopup = new PhrasePopup(localizer, logger, windowRegistry, mouseHook, _nativeHost, speech, anki, settingsNavigator);
        _hover = new OverlayHoverController(_annotations, _phrasePopup, _nativeHost);
        _diagnostics = new OverlayDiagnostics(logger, _nativeHost);
        _tracker = tracker;
        _logger = logger;
        _regionSelector = regionSelector;
        _windowRegistry = windowRegistry;

        if (_tracker is not null)
            _tracker.Changed += OnTargetChanged;
        if (_regionSelector is not null)
            _regionSelector.SelectionStateChanged += OnRegionSelectionChanged;
        Closed += (_, _) =>
        {
            StopHover();
            _recommendationBanner?.Close();
            _recommendationBanner = null;
            if (_tracker is not null)
                _tracker.Changed -= OnTargetChanged;
            if (_regionSelector is not null)
                _regionSelector.SelectionStateChanged -= OnRegionSelectionChanged;
        };

        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        Topmost = false;
        ShowActivated = false;
        IsHitTestVisible = false;
        Content = _canvas;
        SourceInitialized += (_, _) =>
        {
            _phrasePopup.Owner = this;
            SetOwnerHandle();
            SetClickThrough();
            var handle = new WindowInteropHelper(this).Handle;
            var windowHandle = new WindowHandle(handle);
            _hwndSource = HwndSource.FromHwnd(handle);
            _hwndSource?.AddHook(OnWindowMessage);
            _windowRegistry?.Register(windowHandle);
            Closed += (_, _) =>
            {
                _hwndSource?.RemoveHook(OnWindowMessage);
                _hwndSource = null;
                _windowRegistry?.Unregister(windowHandle);
            };
        };
        IsVisibleChanged += (_, _) => _diagnostics.LogWindowState(this, _ownerHandle, _session, "visibility-changed");
        StateChanged += (_, _) => _diagnostics.LogWindowState(this, _ownerHandle, _session, "window-state-changed");

        _logger?.Log(
            LogLevel.Trace,
            null,
            "[OVERLAY] Overlay window configured: topmost={0}, showActivated={1}, hitTestVisible={2}, trackerAttached={3}.",
            Topmost,
            ShowActivated,
            IsHitTestVisible,
            _tracker is not null);
    }

    internal void SetSentenceTranslationEnabled(bool enabled) => _phrasePopup.SetSentenceTranslationEnabled(enabled);

    internal void ShowRecommendation(OverlayRecommendation recommendation)
    {
        ArgumentNullException.ThrowIfNull(recommendation);
        if (IsPresentationSuppressed)
            return;

        if (_tracker?.Current is { } snapshot
            && snapshot.Handle == recommendation.Target.Handle
            && (!snapshot.IsValid || !snapshot.IsRenderable))
        {
            HideRecommendation();
            return;
        }

        _recommendationBanner ??= new OverlayRecommendationBanner(_nativeHost, _windowRegistry, _logger);
        var overlayHandle = new WindowInteropHelper(this).Handle;
        var ownerHandle = (overlayHandle != nint.Zero && IsVisible)
            ? overlayHandle
            : (recommendation.Target.Handle.IsValid ? recommendation.Target.Handle.Value : nint.Zero);
        _recommendationBanner.AttachOwner(ownerHandle);
        _recommendationBanner.ShowRecommendation(recommendation);
    }

    internal void UpdateRecommendationIfVisible(OverlayRecommendation recommendation)
    {
        ArgumentNullException.ThrowIfNull(recommendation);
        if (IsPresentationSuppressed || _recommendationBanner is not { IsVisible: true } banner)
            return;

        banner.UpdateContentIfVisible(recommendation);
    }

    internal void HideRecommendation() => _recommendationBanner?.HideBanner();

    public void Render(WordOverlaySession session, double fontScale)
    {
        _presentationSuspended = false;
        _fontScale = fontScale;
        _session = session;
        _ownerHandle = session.Target.Handle;
        _logger?.Log(
            LogLevel.Trace,
            null,
            "[OVERLAY] Render requested: sessionId={0}, targetHandle={1}, visible={2}, topmost={3}, words={4}, underlines={5}, phraseGroups={6}.",
            session.Id,
            session.Target.Handle,
            IsVisible,
            Topmost,
            session.Words.Count,
            session.Lines.Count,
            session.PhraseGroups.Count);
        if (_tracker is not null)
        {
            var snapshot = _tracker.Current;
            if (snapshot is null || snapshot.Handle != session.Target.Handle)
            {
                _logger?.Log(
                    LogLevel.Debug,
                    null,
                    "[OVERLAY] Render skipped: tracker snapshot missing or handle mismatch. sessionId={0}, sessionTargetHandle={1}, snapshotHandle={2}.",
                    session.Id,
                    session.Target.Handle,
                    snapshot?.Handle.ToString() ?? "<none>");
                ClearSession();
                Hide();
                return;
            }
            if (!snapshot.IsValid)
            {
                _logger?.Log(
                    LogLevel.Debug,
                    null,
                    "[OVERLAY] Render skipped and session cleared: targetHandle={0}, target is invalid.",
                    snapshot.Handle);
                ClearSession();
                Hide();
                return;
            }
            if (!snapshot.IsRenderable)
            {
                _logger?.Log(
                    LogLevel.Trace,
                    null,
                    "[OVERLAY] Render skipped and window hidden: targetHandle={0}, visible={1}, minimized={2}, foreground={3}, occluded={4}, capturable={5}, renderable={6}, overlayVisible={7}, topmost={8}, sessionId={9}, targetBounds={10}, dpi={11:0.###}.",
                    snapshot.Handle,
                    snapshot.IsVisible,
                    snapshot.IsMinimized,
                    snapshot.IsForeground,
                    snapshot.IsOccluded,
                    snapshot.IsCapturable,
                    snapshot.IsRenderable,
                    IsVisible,
                    Topmost,
                    session.Id,
                    snapshot.Bounds,
                    snapshot.DpiScale);
                StopHover();
                HideRecommendation();
                Hide();
                return;
            }
            session = session.Reproject(snapshot.Target);
        }

        if (IsPresentationSuppressed)
        {
            StopHover();
            HideRecommendation();
            Hide();
            return;
        }
        RenderCurrent(session, fontScale);
    }

    private void OnRegionSelectionChanged(object? sender, EventArgs e)
    {
        if (IsPresentationSuppressed)
        {
            StopHover();
            HideRecommendation();
            Hide();
        }
        else if (_session is not null)
        {
            Render(_session, _fontScale);
        }
    }

    internal void ApplyAppearance(OverlayAppearance appearance)
    {
        _phrasePopup.ApplyAppearance(appearance);
        _annotations.ApplyAppearance(appearance);
    }

    private void OnTargetChanged(object? sender, TargetWindowSnapshot snapshot)
    {
        if (_session is null)
        {
            if (_recommendationBanner is { IsVisible: true } banner && banner.TargetHandle == snapshot.Handle)
            {
                if (!snapshot.IsValid || !snapshot.IsRenderable || IsPresentationSuppressed)
                    HideRecommendation();
                else
                    banner.Reposition(snapshot.Target);
            }
            _logger?.Log(
                LogLevel.Trace,
                null,
                "[OVERLAY] Tracker change ignored: no active overlay session. handle={0}, visible={1}, minimized={2}, foreground={3}, occluded={4}, renderable={5}.",
                snapshot.Handle,
                snapshot.IsVisible,
                snapshot.IsMinimized,
                snapshot.IsForeground,
                snapshot.IsOccluded,
                snapshot.IsRenderable);
            return;
        }

        _logger?.Log(
            LogLevel.Trace,
            null,
            "[OVERLAY] Tracker change received: sessionId={0}, handle={1}, visible={2}, minimized={3}, foreground={4}, occluded={5}, capturable={6}, renderable={7}, overlayVisible={8}, topmost={9}.",
            _session.Id,
            snapshot.Handle,
            snapshot.IsVisible,
            snapshot.IsMinimized,
            snapshot.IsForeground,
            snapshot.IsOccluded,
            snapshot.IsCapturable,
            snapshot.IsRenderable,
            IsVisible,
            Topmost);
        if (snapshot.Handle != _session.Target.Handle)
        {
            _logger?.Log(
                LogLevel.Debug,
                null,
                "[OVERLAY] Tracker change caused overlay hide: sessionTargetHandle={0}, snapshotHandle={1}.",
                _session.Target.Handle,
                snapshot.Handle);
            ClearSession();
            Hide();
            return;
        }
        if (!snapshot.IsValid)
        {
            _logger?.Log(
                LogLevel.Debug,
                null,
                "[OVERLAY] Tracker change cleared overlay session because target is invalid: handle={0}.",
                snapshot.Handle);
            ClearSession();
            Hide();
            return;
        }
        if (!snapshot.IsRenderable || IsPresentationSuppressed)
        {
            _logger?.Log(
                IsVisible ? LogLevel.Debug : LogLevel.Trace,
                null,
                "[OVERLAY] Tracker change caused overlay hide because presentation is suppressed or target is not renderable: handle={0}, foreground={1}, occluded={2}.",
                snapshot.Handle,
                snapshot.IsForeground,
                snapshot.IsOccluded);
            StopHover();
            HideRecommendation();
            Hide();
            return;
        }

        _ownerHandle = snapshot.Handle;
        // Reordering an unchanged window must not close and reopen the active hover popup.
        if (RequiresGeometryRender(_renderedSnapshot, snapshot, IsVisible))
            RenderCurrent(_session.Reproject(snapshot.Target), _fontScale);
        else
            PositionAboveTarget(snapshot.Target);
        if (_recommendationBanner is { IsVisible: true } activeBanner && activeBanner.TargetHandle == snapshot.Handle)
            activeBanner.Reposition(snapshot.Target);
    }

    private void RenderCurrent(WordOverlaySession session, double fontScale)
    {
        _ownerHandle = session.Target.Handle;
        SetOwnerHandle();
        // A progressive publication only enriches annotations and meanings over an identical word layout, so an open
        // popup is refreshed in place instead of being dismissed and reopened under the reader's cursor.
        var preserveHover = IsVisible && HasIdenticalWordLayout(_renderedSession, session);
        if (!preserveHover)
            StopHover();
        var wasVisible = IsVisible;
        if (!IsVisible)
            Show();

        _session = session;
        var handle = new WindowHandle(new WindowInteropHelper(this).Handle);
        var initialScale = ResolveRenderDpiScale(ReadTargetDpiScale(session.Target.Handle), _nativeHost.ReadDpiScale(handle));
        _edgePaddingPixels = (int)Math.Ceiling(OverlayAppearanceSettings.MaximumOutlineThickness * initialScale);
        // Move onto the target monitor before final DPI read and annotation layout to prevent cross-DPI lag.
        PositionAboveTarget(session.Target);
        var scale = ResolveRenderDpiScale(ReadTargetDpiScale(session.Target.Handle), _nativeHost.ReadDpiScale(handle));
        var updatedPaddingPixels = (int)Math.Ceiling(OverlayAppearanceSettings.MaximumOutlineThickness * scale);
        if (updatedPaddingPixels != _edgePaddingPixels)
        {
            _edgePaddingPixels = updatedPaddingPixels;
            PositionAboveTarget(session.Target);
        }
        var edgePaddingDip = _edgePaddingPixels / scale;
        _canvas.Margin = new Thickness(edgePaddingDip);
        Width = session.Target.Bounds.Width / scale + edgePaddingDip * 2;
        Height = session.Target.Bounds.Height / scale + edgePaddingDip * 2;
        _annotations.Render(session, scale, fontScale);
        _renderedSnapshot = _tracker?.Current;
        _renderedSession = session;
        _renderedDpiScale = scale;
        if (preserveHover)
            _hover.UpdateSession(session);
        else
            _hover.Start(session);

        if (_recommendationBanner is { IsVisible: true } activeBanner && activeBanner.TargetHandle == session.Target.Handle)
        {
            activeBanner.AttachOwner(handle.Value);
            activeBanner.Reposition(session.Target);
        }

        _logger?.Log(
            LogLevel.Trace,
            null,
            "[OVERLAY] Overlay rendered: hwnd={0}, wasVisible={1}, visible={2}, topmost={3}, targetHandle={4}, targetBounds={5}, words={6}, underlines={7}, phraseGroups={8}, canvasChildren={9}.",
            handle,
            wasVisible,
            IsVisible,
            Topmost,
            session.Target.Handle,
            session.Target.Bounds,
            session.Words.Count,
            _annotations.UnderlineCount,
            session.PhraseGroups.Count,
            _canvas.Children.Count);
        _diagnostics.ScheduleAfterLayout(this, _canvas, _annotations, _fontScale, _ownerHandle, _session);
    }

    private void PositionAboveTarget(WindowTarget target)
        => _nativeHost.PositionAboveTarget(new WindowHandle(new WindowInteropHelper(this).Handle), target, _edgePaddingPixels, _logger);

    private double? ReadTargetDpiScale(WindowHandle targetHandle)
    {
        if (_nativeHost.TryReadDpiScale(targetHandle, out var targetDpi))
            return targetDpi;
        var snapshot = _tracker?.Current;
        return snapshot is not null && snapshot.Handle == targetHandle && snapshot.DpiScale > 0
            ? snapshot.DpiScale
            : null;
    }

    private nint OnWindowMessage(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (TryParseDpiChangedScale(msg, wParam, out var newScale))
        {
            _logger?.Log(LogLevel.Trace, null,
                "[OVERLAY] WM_DPICHANGED received: hwnd={0}, newScale={1:0.###}, renderedScale={2:0.###}.",
                hwnd, newScale, _renderedDpiScale);
            ScheduleDpiRefresh(newScale);
        }
        return nint.Zero;
    }

    private void ScheduleDpiRefresh(double incomingScale)
    {
        _pendingDpiScale = incomingScale;
        if (_dpiRefreshPending)
            return;
        _dpiRefreshPending = true;
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Render, () =>
        {
            _dpiRefreshPending = false;
            if (_session is null || !IsVisible || IsPresentationSuppressed)
                return;

            var sessionToRender = _session;
            var snapshot = _tracker?.Current;
            var geometryChanged = false;
            if (snapshot is not null && snapshot.Handle == _session.Target.Handle)
            {
                if (!snapshot.IsValid)
                {
                    ClearSession();
                    Hide();
                    return;
                }
                if (!snapshot.IsRenderable)
                {
                    StopHover();
                    HideRecommendation();
                    Hide();
                    return;
                }
                geometryChanged = RequiresGeometryRender(_renderedSnapshot, snapshot, IsVisible);
                sessionToRender = _session.Reproject(snapshot.Target);
            }

            var handle = new WindowHandle(new WindowInteropHelper(this).Handle);
            var effectiveScale = ResolveRenderDpiScale(ReadTargetDpiScale(sessionToRender.Target.Handle),
                _nativeHost.ReadDpiScale(handle));
            if (!geometryChanged
                && !ShouldRefreshForDpiChange(_renderedDpiScale, effectiveScale)
                && !ShouldRefreshForDpiChange(_renderedDpiScale, _pendingDpiScale))
                return;

            RenderCurrent(sessionToRender, _fontScale);
        });
    }

    internal static double ResolveRenderDpiScale(double? targetDpiScale, double overlayDpiScale)
        => targetDpiScale is > 0 ? targetDpiScale.Value : (overlayDpiScale > 0 ? overlayDpiScale : 1d);

    internal static bool TryParseDpiChangedScale(int msg, nint wParam, out double scale)
    {
        if (msg == WmDpiChanged)
        {
            var raw = (ulong)wParam.ToInt64();
            var dpiX = (uint)(raw & 0xFFFF);
            var dpiY = (uint)((raw >> 16) & 0xFFFF);
            var dpi = dpiX > 0 ? dpiX : dpiY;
            if (dpi > 0)
            {
                scale = dpi / 96d;
                return true;
            }
        }
        scale = 1d;
        return false;
    }

    internal static bool ShouldRefreshForDpiChange(double renderedDpiScale, double incomingDpiScale)
        => incomingDpiScale > 0 && Math.Abs(renderedDpiScale - incomingDpiScale) > 1e-4;

    public void ClearSession()
    {
        _logger?.Log(
            LogLevel.Debug,
            null,
            "[OVERLAY] Session cleared: sessionId={0}, overlayVisible={1}, topmost={2}, words={3}, underlines={4}, phraseGroups={5}.",
            _session?.Id.ToString() ?? "<none>",
            IsVisible,
            Topmost,
            _session?.Words.Count ?? 0,
            _annotations.UnderlineCount,
            _session?.PhraseGroups.Count ?? 0);
        _session = null;
        _renderedSession = null;
        _diagnostics.InvalidateScheduledLayout();
        _renderedSnapshot = null;
        _hover.ClearSession();
        _annotations.Clear();
        HideRecommendation();
    }

    internal void SuspendPresentation()
    {
        _presentationSuspended = true;
        StopHover();
        HideRecommendation();
        Hide();
    }

    private void SetOwnerHandle()
    {
        if (!_ownerHandle.IsValid)
            return;
        var helper = new WindowInteropHelper(this);
        if (helper.Handle != nint.Zero)
            helper.Owner = _ownerHandle.Value;
    }

    public void StopHover() => _hover.Stop();

    internal void PollHover(int cursorX, int cursorY) => _hover.PollHover(cursorX, cursorY);

    private void SetClickThrough()
    {
        var handle = new WindowHandle(new WindowInteropHelper(this).Handle);
        _nativeHost.ConfigureInput(handle, clickThrough: true);
    }

    internal static bool RequiresGeometryRender(TargetWindowSnapshot? rendered, TargetWindowSnapshot current, bool isVisible)
        => !isVisible || rendered is null
            || rendered.Handle != current.Handle
            || rendered.Bounds != current.Bounds
            || rendered.DpiScale != current.DpiScale;

    /// <summary>
    /// True when the incoming session keeps exactly the same word text and screen rectangles as the rendered one, i.e. it
    /// only adds underlines, meanings or translations, so hover state can survive the refresh.
    /// </summary>
    internal static bool HasIdenticalWordLayout(WordOverlaySession? rendered, WordOverlaySession current)
    {
        ArgumentNullException.ThrowIfNull(current);
        if (rendered is null || rendered.Words.Count != current.Words.Count)
            return false;
        for (var index = 0; index < current.Words.Count; index++)
        {
            var before = rendered.Words[index];
            var after = current.Words[index];
            if (!string.Equals(before.Surface, after.Surface, StringComparison.Ordinal)
                || !before.Rects.SequenceEqual(after.Rects))
                return false;
        }
        return true;
    }
}
