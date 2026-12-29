using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using KotobaSenpai.Core.Logging;
using KotobaSenpai.Core.Overlay;
using KotobaSenpai.Core.TargetWindow;
using KotobaSenpai.Presentation.Wpf.Overlay;

namespace KotobaSenpai.Presentation.Wpf.Capture;

/// <summary>Presents a retained window-selection outline and hint without owning native input hooks.</summary>
internal sealed class RainbowWindow : DesktopOverlayWindow
{
    private static readonly SolidColorBrush BlockedHintBorderBrush = CreateFrozenBrush(Color.FromRgb(245, 158, 11));
    private readonly Canvas _canvas = new();
    private readonly RainbowOutline _outline = new();
    private readonly TextBlock _hintText;
    private readonly Border _hint;
    private readonly string _defaultHint;
    private readonly Func<WindowTarget, string>? _elevatedHintFormatter;
    private readonly IOverlayWindowRegistry? _windowRegistry;
    private readonly IWindowPickerNativeHost _pickerHost;

    public RainbowWindow(
        IWindowPickerNativeHost pickerHost,
        string? hint = null,
        Func<WindowTarget, string>? elevatedHintFormatter = null,
        IOverlayWindowRegistry? windowRegistry = null,
        IOverlayNativeHost? nativeHost = null)
        : base(windowRegistry, nativeHost)
    {
        _pickerHost = pickerHost ?? throw new ArgumentNullException(nameof(pickerHost));
        _defaultHint = hint ?? string.Empty;
        _elevatedHintFormatter = elevatedHintFormatter;
        _windowRegistry = windowRegistry;
        _hintText = new TextBlock { Text = _defaultHint, Foreground = Brushes.White, FontSize = 14, TextWrapping = TextWrapping.Wrap };
        _hint = new Border
        {
            Background = CreateFrozenBrush(Color.FromArgb(235, 25, 28, 36)),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 8, 12, 8),
            Child = _hintText,
            Visibility = hint is null ? Visibility.Collapsed : Visibility.Visible,
        };
        _canvas.Children.Add(_outline);
        _canvas.Children.Add(_hint);
        Content = _canvas;
    }

    private static SolidColorBrush CreateFrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    internal void Follow(WindowPickerCandidate selected, ILogger logger)
    {
        var handle = selected.Target.Handle;
        var desktop = DesktopBounds;
        var timer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromMilliseconds(33) };
        void Refresh(object? sender, EventArgs e)
        {
            try
            {
                if (!_pickerHost.HasSameIdentity(handle, selected.ThreadId, selected.ProcessId))
                {
                    Close();
                    return;
                }
                // Recheck identity even while hidden, so a reused HWND never acquires the old outline.
                var current = _pickerHost.ReadCandidate(handle, 0, windowRegistry: _windowRegistry);
                if (current is null) { Hide(); return; }
                if (current.ProcessId != selected.ProcessId || current.ThreadId != selected.ThreadId) { Close(); return; }
                if (!IsVisible || DesktopBounds != desktop)
                {
                    desktop = DesktopBounds;
                    ShowOverDesktop();
                }
                Update(current, 0, 0);
            }
            catch (Exception exception)
            {
                Close();
                logger.LogError(exception, "Failed to follow the selected window outline.");
            }
        }
        timer.Tick += Refresh;
        Closed += (_, _) => { timer.Stop(); timer.Tick -= Refresh; };
        timer.Start();
        Refresh(null, EventArgs.Empty);
    }

    public void Update(WindowPickerCandidate? candidate, int x, int y)
    {
        if (!IsVisible) return;
        _outline.Width = ActualWidth;
        _outline.Height = ActualHeight;
        _outline.Bounds = candidate is not null
            ? FromScreenPixels(new Rect(candidate.FrameBounds.X, candidate.FrameBounds.Y, candidate.FrameBounds.Width, candidate.FrameBounds.Height))
            : Rect.Empty;
        _outline.StrokeScale = (candidate?.Dpi ?? 96) / (96 * VisualTreeHelper.GetDpi(this).DpiScaleX);
        _outline.IsBlocked = candidate?.RequiresElevation == true;
        _outline.InvalidateVisual();
        if (_hint.Visibility != Visibility.Visible) return;
        if (candidate is { RequiresElevation: true } && _elevatedHintFormatter is not null)
        {
            _hintText.Text = _elevatedHintFormatter(candidate.Target);
            _hint.BorderBrush = BlockedHintBorderBrush;
            _hint.BorderThickness = new Thickness(1.5);
        }
        else
        {
            _hintText.Text = _defaultHint;
            _hint.BorderBrush = null;
            _hint.BorderThickness = new Thickness(0);
        }
        var screen = _pickerHost.GetWorkAreaAt(x, y, DesktopBounds);
        var localScreen = FromScreenPixels(new Rect(screen.X, screen.Y, screen.Width, screen.Height));
        _hint.MaxWidth = Math.Max(1, localScreen.Width - 16);
        _hint.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var cursor = PointFromScreen(new Point(x, y));
        Canvas.SetLeft(_hint, Math.Clamp(cursor.X + 20, localScreen.Left + 8, Math.Max(localScreen.Left + 8, localScreen.Right - _hint.DesiredSize.Width - 8)));
        Canvas.SetTop(_hint, Math.Clamp(cursor.Y + 24, localScreen.Top + 8, Math.Max(localScreen.Top + 8, localScreen.Bottom - _hint.DesiredSize.Height - 8)));
    }
}
