using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.Logging;
using KotobaSenpai.Core.Overlay;
using KotobaSenpai.Core.TargetWindow;

namespace KotobaSenpai.Presentation.Wpf.Overlay;

/// <summary>
/// Non-modal, non-activating floating recommendation card anchored near the top-right inset of the target window.
/// Uses <see cref="IOverlayNativeHost"/> for WS_EX_NOACTIVATE and screen clamping (zero P/Invoke).
/// </summary>
public sealed partial class OverlayRecommendationBanner : Window
{
    private const int WmMouseActivate = 0x0021;
    private const int MaNoActivate = 3;
    private const double BannerWidthDip = 388;
    private const double TargetInsetDip = 16;
    internal static readonly TimeSpan AutoHideDuration = TimeSpan.FromSeconds(12);

    private readonly IOverlayNativeHost _nativeHost;
    private readonly IOverlayWindowRegistry? _windowRegistry;
    private readonly ILogger? _logger;
    private readonly DispatcherTimer _autoHideTimer;
    private OverlayRecommendation? _current;
    private ScreenRect? _lastTargetBounds;
    private nint _ownerHandle;
    private double _lastMeasuredHeightDip;
    private bool _hoverPaused;
    private bool _isClosed;

    public OverlayRecommendationBanner(
        IOverlayNativeHost? nativeHost = null,
        IOverlayWindowRegistry? windowRegistry = null,
        ILogger? logger = null)
    {
        InitializeComponent();
        // Resolve dynamic Fluent brushes from the host while keeping standalone use self-contained.
        if (Application.Current?.TryFindResource("TextFillColorPrimaryBrush") is Brush
            && Application.Current.TryFindResource("SolidBackgroundFillColorBaseBrush") is Brush)
        {
            var fallbackPalette = Resources.MergedDictionaries.FirstOrDefault(dictionary =>
                dictionary.Source.OriginalString.EndsWith("PhrasePopupPalette.xaml", StringComparison.Ordinal));
            if (fallbackPalette is not null)
                Resources.MergedDictionaries.Remove(fallbackPalette);
        }

        _nativeHost = nativeHost ?? NullOverlayNativeHost.Instance;
        _windowRegistry = windowRegistry;
        _logger = logger;
        _autoHideTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = AutoHideDuration,
        };
        _autoHideTimer.Tick += OnAutoHideTick;

        MouseEnter += OnBannerMouseEnter;
        MouseLeave += OnBannerMouseLeave;
        SourceInitialized += (_, _) =>
        {
            var handle = new WindowHandle(new WindowInteropHelper(this).Handle);
            ApplyOwnerHandle();
            _nativeHost.ConfigureInput(handle, clickThrough: false);
            HwndSource.FromHwnd(handle.Value)?.AddHook(WindowProc);
            _windowRegistry?.Register(handle);
            Closed += (_, _) => _windowRegistry?.Unregister(handle);
        };
        Closed += (_, _) =>
        {
            _isClosed = true;
            _autoHideTimer.Stop();
            _autoHideTimer.Tick -= OnAutoHideTick;
        };
    }

    internal WindowHandle TargetHandle => _current?.Target.Handle ?? default;
    internal nint OwnerHandle => _ownerHandle;
    internal bool IsHoverPaused => _hoverPaused;
    internal bool IsAutoHideTimerRunning => _autoHideTimer.IsEnabled;

    internal void AttachOwner(nint ownerHandle)
    {
        if (_isClosed || _ownerHandle == ownerHandle)
            return;

        _ownerHandle = ownerHandle;
        ApplyOwnerHandle();
    }

    public void ShowRecommendation(OverlayRecommendation recommendation)
    {
        ArgumentNullException.ThrowIfNull(recommendation);
        if (_isClosed)
            return;

        var wasVisible = IsVisible;
        var previousTargetBounds = _lastTargetBounds;
        var previousHeight = _lastMeasuredHeightDip;
        _current = recommendation;
        ApplyContent(recommendation);
        new WindowInteropHelper(this).EnsureHandle();
        ApplyOwnerHandle();

        if (wasVisible
            && previousTargetBounds == recommendation.Target.Bounds
            && !HasHeightChanged(previousHeight, recommendation.Target.Bounds))
        {
            // Keep existing native position during high-frequency progress updates to avoid Win32 layout storms.
        }
        else
        {
            PositionRelativeToTarget(recommendation.Target);
        }

        if (recommendation.IsDownloading)
            _autoHideTimer.Stop();
        else if (!_hoverPaused)
            RestartAutoHideTimer();
    }

    public void UpdateContentIfVisible(OverlayRecommendation recommendation)
    {
        ArgumentNullException.ThrowIfNull(recommendation);
        if (_isClosed || !IsVisible)
            return;

        ShowRecommendation(recommendation);
    }

    public void Reposition(WindowTarget target)
    {
        if (_isClosed || !IsVisible || _current is null)
            return;

        _current = _current with { Target = target };
        PositionRelativeToTarget(target);
    }

    public void HideBanner()
    {
        _autoHideTimer.Stop();
        _hoverPaused = false;
        _current = null;
        _lastTargetBounds = null;
        _lastMeasuredHeightDip = 0;
        if (IsVisible)
            Hide();
    }

    internal static ScreenRect CalculatePlacement(
        ScreenRect targetBounds,
        ScreenRect workArea,
        int width,
        int height,
        int margin)
    {
        width = Math.Min(width, workArea.Width);
        height = Math.Min(height, workArea.Height);
        var x = targetBounds.Right - margin - width;
        var y = targetBounds.Y + margin;
        x = Math.Clamp(x, workArea.X, workArea.Right - width);
        y = Math.Clamp(y, workArea.Y, workArea.Bottom - height);
        return new ScreenRect(x, y, width, height);
    }

    private void ApplyOwnerHandle()
    {
        if (_ownerHandle == nint.Zero)
            return;

        var helper = new WindowInteropHelper(this);
        if (helper.Handle != nint.Zero)
            helper.Owner = _ownerHandle;
    }

    private bool HasHeightChanged(double previousHeightDip, ScreenRect targetBounds)
    {
        var handle = new WindowHandle(new WindowInteropHelper(this).Handle);
        var dpi = _nativeHost.ReadDpi(handle);
        var scale = dpi == 0 ? 1d : dpi / 96d;
        var widthDip = BannerWidthDip;
        if (_nativeHost.TryGetWorkArea(targetBounds, out var workArea, out _))
            widthDip = Math.Min(BannerWidthDip, workArea.Width / scale);

        BannerLayout.Measure(new Size(widthDip, double.PositiveInfinity));
        return Math.Abs(BannerLayout.DesiredSize.Height - previousHeightDip) > 1.0;
    }

    private void ApplyContent(OverlayRecommendation recommendation)
    {
        TitleText.Text = recommendation.Title;
        MessageText.Text = recommendation.Message;
        DownloadButton.Content = recommendation.DownloadLabel;
        DownloadButton.Visibility = recommendation.IsDownloading ? Visibility.Collapsed : Visibility.Visible;
        OpenSettingsButton.Content = recommendation.OpenSettingsLabel;
        OptOutButton.Content = recommendation.OptOutLabel;
        DismissButton.ToolTip = recommendation.DismissLabel;
        AutomationProperties.SetName(DismissButton, recommendation.DismissLabel);

        var showCancel = recommendation.IsDownloading && !string.IsNullOrEmpty(recommendation.CancelLabel) && recommendation.OnCancel is not null;
        CancelButton.Content = recommendation.CancelLabel ?? string.Empty;
        CancelButton.Visibility = showCancel ? Visibility.Visible : Visibility.Collapsed;

        if (recommendation.IsDownloading)
        {
            DownloadProgressBar.Visibility = Visibility.Visible;
            if (recommendation.DownloadProgressPercent is { } percent)
            {
                DownloadProgressBar.IsIndeterminate = false;
                DownloadProgressBar.Value = Math.Clamp(percent, 0, 100);
            }
            else
            {
                DownloadProgressBar.IsIndeterminate = true;
            }
        }
        else
        {
            DownloadProgressBar.Visibility = Visibility.Collapsed;
            DownloadProgressBar.IsIndeterminate = false;
        }

        if (!string.IsNullOrWhiteSpace(recommendation.StatusText))
        {
            StatusText.Text = recommendation.StatusText;
            StatusText.Visibility = Visibility.Visible;
            var brushKey = recommendation.IsError ? "SystemFillColorCriticalBrush" : "TextFillColorSecondaryBrush";
            if (TryFindResource(brushKey) is Brush statusBrush)
                StatusText.Foreground = statusBrush;
        }
        else
        {
            StatusText.Text = string.Empty;
            StatusText.Visibility = Visibility.Collapsed;
        }
    }

    private void PositionRelativeToTarget(WindowTarget target)
    {
        if (!_nativeHost.TryGetWorkArea(target.Bounds, out var workArea, out var workAreaError))
        {
            _logger?.LogWarning("[OVERLAY] Recommendation banner work area unavailable: error={0}.", workAreaError);
            HideBanner();
            return;
        }

        var handle = new WindowHandle(new WindowInteropHelper(this).Handle);
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var dpi = _nativeHost.ReadDpi(handle);
            var scale = dpi == 0 ? 1d : dpi / 96d;
            var widthDip = Math.Min(BannerWidthDip, workArea.Width / scale);
            Width = widthDip;
            BannerLayout.Measure(new Size(widthDip, double.PositiveInfinity));
            BannerLayout.UpdateLayout();
            var measuredHeight = Math.Min(workArea.Height / scale, BannerLayout.DesiredSize.Height);
            Height = measuredHeight;

            if (!IsVisible)
                Show();

            if (!_nativeHost.TryGetWindowBounds(handle, out var windowBounds))
            {
                _logger?.LogWarning("[OVERLAY] Recommendation banner bounds unavailable.");
                HideBanner();
                return;
            }

            var margin = (int)Math.Ceiling(TargetInsetDip * scale);
            var placement = CalculatePlacement(target.Bounds, workArea, windowBounds.Width, windowBounds.Height, margin);
            if (!_nativeHost.TrySetWindowPosition(handle, placement, out var positionError))
            {
                _logger?.LogWarning("[OVERLAY] Recommendation banner positioning failed: error={0}.", positionError);
                HideBanner();
                return;
            }

            _lastTargetBounds = target.Bounds;
            _lastMeasuredHeightDip = measuredHeight;
            if (_nativeHost.ReadDpi(handle) == dpi)
                break;
        }
    }

    private void RestartAutoHideTimer()
    {
        _autoHideTimer.Stop();
        _autoHideTimer.Interval = AutoHideDuration;
        _autoHideTimer.Start();
    }

    private void OnAutoHideTick(object? sender, EventArgs e)
    {
        if (_current is { IsDownloading: true })
        {
            _autoHideTimer.Stop();
            return;
        }

        HideBanner();
    }

    private void OnBannerMouseEnter(object sender, MouseEventArgs e)
    {
        _hoverPaused = true;
        _autoHideTimer.Stop();
    }

    private void OnBannerMouseLeave(object sender, MouseEventArgs e)
    {
        _hoverPaused = false;
        if (IsVisible && _current is { IsDownloading: false })
            RestartAutoHideTimer();
    }

    private void OnDownloadClick(object sender, RoutedEventArgs e)
        => _current?.OnDownload();

    private void OnCancelClick(object sender, RoutedEventArgs e)
        => _current?.OnCancel?.Invoke();

    private void OnOpenSettingsClick(object sender, RoutedEventArgs e)
    {
        var action = _current?.OnOpenSettings;
        HideBanner();
        action?.Invoke();
    }

    private void OnOptOutClick(object sender, RoutedEventArgs e)
    {
        var action = _current?.OnOptOut;
        HideBanner();
        action?.Invoke();
    }

    private void OnDismissClick(object sender, RoutedEventArgs e)
    {
        var action = _current?.OnDismiss;
        HideBanner();
        action?.Invoke();
    }

    private nint WindowProc(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == WmMouseActivate)
        {
            handled = true;
            return MaNoActivate;
        }

        return nint.Zero;
    }
}
