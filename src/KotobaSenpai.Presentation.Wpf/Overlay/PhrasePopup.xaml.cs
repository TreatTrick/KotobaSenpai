using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.Localization;
using KotobaSenpai.Core.Logging;
using KotobaSenpai.Core.Overlay;
using KotobaSenpai.Core.PhraseAnalysis;
using KotobaSenpai.Core.Settings;
using KotobaSenpai.Core.Speech;
using KotobaSenpai.Core.TargetWindow;

namespace KotobaSenpai.Presentation.Wpf.Overlay;

/// <summary>
/// Detail popup for both phrase groups and LLM word meanings: shows the group's label/meaning/grammar (plus per-word
/// meanings) or a single word's headword/pos/reading/meaning/grammar. Receives mouse input without activation;
/// the overlay controls its lifetime while the pointer approaches or interacts with it.
/// </summary>
public sealed partial class PhrasePopup : Window
{
    private const int WmMouseActivate = 0x0021;
    private const int WmMouseWheel = 0x020A;
    private const int MaNoActivate = 3;
    private const double ReadingWidth = 440;
    private const double MinimumWidth = 280;

    private readonly IStringLocalizer? _localizer;
    private readonly ILogger? _logger;
    private readonly IOverlayWindowRegistry? _windowRegistry;
    private readonly IPopupMouseHook? _mouseHook;
    private readonly IOverlayNativeHost _nativeHost;
    private readonly SpeechPlaybackCoordinator? _speech;
    private readonly PhrasePopupHoverTracker _hoverTracker = new();
    private ScreenRect? _anchor;
    private TextOrientation _anchorOrientation = TextOrientation.Horizontal;
    private bool _sentenceTranslationEnabled = true;

    public PhrasePopup(
        IStringLocalizer? localizer = null,
        ILogger? logger = null,
        IOverlayWindowRegistry? windowRegistry = null,
        IPopupMouseHook? mouseHook = null,
        IOverlayNativeHost? nativeHost = null,
        SpeechPlaybackCoordinator? speech = null)
    {
        InitializeComponent();
        ApplyAppearance(OverlayAppearanceSettings.Default);
        // Resolve dynamic Fluent brushes from the host while keeping standalone use self-contained.
        if (Application.Current?.TryFindResource("TextFillColorPrimaryBrush") is System.Windows.Media.Brush
            && Application.Current.TryFindResource("SolidBackgroundFillColorBaseBrush") is System.Windows.Media.Brush)
        {
            var fallbackPalette = Resources.MergedDictionaries.First(dictionary =>
                dictionary.Source.OriginalString.EndsWith("PhrasePopupPalette.xaml", StringComparison.Ordinal));
            Resources.MergedDictionaries.Remove(fallbackPalette);
        }
        _localizer = localizer;
        _logger = logger;
        _windowRegistry = windowRegistry;
        _mouseHook = mouseHook;
        _nativeHost = nativeHost ?? NullOverlayNativeHost.Instance;
        _speech = speech;
        if (_speech is not null)
            _speech.AvailabilityChanged += OnSpeechAvailabilityChanged;
        IsVisibleChanged += (_, _) => UpdateMouseInputHook();
        Closed += (_, _) =>
        {
            if (_speech is not null)
                _speech.AvailabilityChanged -= OnSpeechAvailabilityChanged;
            ReleaseMouseInputHook();
        };
        SourceInitialized += (_, _) =>
        {
            ConfigureMouseInput();
            var handle = new WindowInteropHelper(this).Handle;
            HwndSource.FromHwnd(handle)?.AddHook(WindowProc);
            _windowRegistry?.Register(handle);
            // WPF resets WindowInteropHelper.Handle before raising Closed.
            Closed += (_, _) => _windowRegistry?.Unregister(handle);
        };
    }

    public void ShowResult(
        string label, string meaning, string grammar, ScreenRect anchor,
        IReadOnlyList<WordMeaningView>? memberMeanings = null, string reading = "", SentenceTranslation? sentence = null,
        SpeechUtterance? headingUtterance = null, SpeechUtterance? sentenceUtterance = null,
        IReadOnlyList<SpeechUtterance?>? memberUtterances = null,
        TextOrientation orientation = TextOrientation.Horizontal)
    {
        DataContext = PhrasePopupViewModel.ForPhrase(
            label, meaning, grammar, memberMeanings, _localizer, reading, sentence,
            headingUtterance, sentenceUtterance, memberUtterances, _speech?.IsAvailable == true);
        ShowAndPosition(anchor, orientation);
    }

    /// <summary>Shows a single word's LLM meaning: headword + pos + reading + meaning + grammar.</summary>
    public void ShowWordMeaning(
        WordMeaningView meaning, ScreenRect anchor, SentenceTranslation? sentence = null,
        SpeechUtterance? headingUtterance = null, SpeechUtterance? sentenceUtterance = null,
        TextOrientation orientation = TextOrientation.Horizontal)
    {
        DataContext = PhrasePopupViewModel.ForWord(
            meaning, _localizer, sentence: sentence,
            headingUtterance: headingUtterance, sentenceUtterance: sentenceUtterance,
            isSpeechAvailable: _speech?.IsAvailable == true);
        ShowAndPosition(anchor, orientation);
    }

    /// <summary>Shows a word that has no LLM meaning: headword + reading + a "no meaning" hint.</summary>
    public void ShowWordWithoutMeaning(
        WordMeaningView meaning, ScreenRect anchor, SentenceTranslation? sentence = null,
        SpeechUtterance? headingUtterance = null, SpeechUtterance? sentenceUtterance = null,
        TextOrientation orientation = TextOrientation.Horizontal)
    {
        DataContext = PhrasePopupViewModel.ForWord(
            meaning, _localizer, showMeaning: false, sentence,
            headingUtterance, sentenceUtterance, _speech?.IsAvailable == true);
        ShowAndPosition(anchor, orientation);
    }

    public void HidePopup()
    {
        _hoverTracker.Reset();
        ResetTranslation();
        if (IsVisible)
            Hide();
    }

    /// <summary>
    /// Refreshes an already open word popup in place with enriched session content instead of hiding and reopening it, so
    /// a progressive publication does not flicker a popup the user is reading. Returns <c>false</c> when it is not open.
    /// </summary>
    internal bool RefreshWordContent(
        WordMeaningView meaning, SentenceTranslation? sentence, bool hasMeaning,
        SpeechUtterance? headingUtterance = null, SpeechUtterance? sentenceUtterance = null)
    {
        if (!IsVisible || _anchor is not { } anchor)
            return false;
        var available = _speech?.IsAvailable == true;
        RefreshContent(anchor, hasMeaning
            ? PhrasePopupViewModel.ForWord(meaning, _localizer, sentence: sentence,
                headingUtterance: headingUtterance, sentenceUtterance: sentenceUtterance, isSpeechAvailable: available)
            : PhrasePopupViewModel.ForWord(meaning, _localizer, showMeaning: false, sentence,
                headingUtterance, sentenceUtterance, available));
        return true;
    }

    /// <summary>Refreshes an already open phrase-group popup in place, preserving its scroll offset and translation state.</summary>
    internal bool RefreshGroupContent(
        string label, string meaning, string grammar,
        IReadOnlyList<WordMeaningView>? memberMeanings, string reading, SentenceTranslation? sentence,
        SpeechUtterance? headingUtterance = null, SpeechUtterance? sentenceUtterance = null,
        IReadOnlyList<SpeechUtterance?>? memberUtterances = null)
    {
        if (!IsVisible || _anchor is not { } anchor)
            return false;
        RefreshContent(anchor,
            PhrasePopupViewModel.ForPhrase(
                label, meaning, grammar, memberMeanings, _localizer, reading, sentence,
                headingUtterance, sentenceUtterance, memberUtterances, _speech?.IsAvailable == true));
        return true;
    }

    private void OnSpeechAvailabilityChanged(object? sender, EventArgs e)
    {
        void Apply()
        {
            if (DataContext is PhrasePopupViewModel current)
                DataContext = current.WithSpeechAvailability(_speech?.IsAvailable == true);
        }

        if (Dispatcher.CheckAccess())
            Apply();
        else
            Dispatcher.BeginInvoke(Apply);
    }

    private void OnSpeakButtonClick(object sender, RoutedEventArgs e)
    {
        if (_speech is null || !_speech.IsAvailable)
            return;
        if (sender is not ButtonBase { Tag: SpeechUtterance { HasContent: true } utterance })
            return;

        _ = SpeakSafeAsync(utterance);
    }

    private async Task SpeakSafeAsync(SpeechUtterance utterance)
    {
        try
        {
            await _speech!.SpeakAsync(utterance);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning("[OVERLAY] Speech playback failed: {0}", ex.Message);
        }
    }

    private void RefreshContent(ScreenRect anchor, PhrasePopupViewModel model)
    {
        if (HasSameContent(model))
            return;
        DataContext = model;
        // Re-measure and re-place against the same anchor: the popup stays visible and keeps its expanded translation.
        Position(anchor);
        // New content can grow the popup or flip it to the other side, moving it away from the cursor; re-establish the
        // leave distance so the next poll cannot mistake that move for the pointer leaving the popup.
        _hoverTracker.Reset();
    }

    private bool HasSameContent(PhrasePopupViewModel model)
        => DataContext is PhrasePopupViewModel current
            && current.IsSpeechAvailable == model.IsSpeechAvailable
            && current.Heading == model.Heading
            && current.Reading == model.Reading
            && current.Pos == model.Pos
            && current.Pitch == model.Pitch
            && current.PitchMarker == model.PitchMarker
            && current.Meaning == model.Meaning
            && current.Grammar == model.Grammar
            && current.NoMeaningHint == model.NoMeaningHint
            && current.OriginalText == model.OriginalText
            && current.TranslationText == model.TranslationText
            && current.Words.SequenceEqual(model.Words);

    internal void ApplyAppearance(OverlayAppearance appearance)
        => PopupFrame.Opacity = 1 - appearance.PopupBackgroundTransparency;

    protected override void OnMouseEnter(MouseEventArgs e)
    {
        base.OnMouseEnter(e);
        _hoverTracker.MarkEntered();
    }

    internal bool ShouldRemainOpen(int cursorX, int cursorY, bool isOverSource)
    {
        if (!IsVisible)
            return false;
        var handle = new WindowInteropHelper(this).Handle;
        if (!_nativeHost.TryGetWindowBounds(handle, out var bounds))
            return false;
        return _hoverTracker.ShouldRemainOpen(bounds, cursorX, cursorY,
            _nativeHost.ReadDpiScale(handle), isOverSource);
    }

    private void ShowAndPosition(ScreenRect anchor, TextOrientation orientation = TextOrientation.Horizontal)
    {
        _anchor = anchor;
        _anchorOrientation = orientation;
        ResetTranslation();
        _hoverTracker.Reset();
        PopupScrollViewer.ScrollToTop();
        new WindowInteropHelper(this).EnsureHandle();
        Position(anchor);
    }

    public void SetSentenceTranslationEnabled(bool enabled)
    {
        if (_sentenceTranslationEnabled == enabled) return;
        _sentenceTranslationEnabled = enabled;
        ResetTranslation();
        if (IsVisible && _anchor is { } anchor) Position(anchor);
    }

    private void ResetTranslation()
    {
        _translationVersion++;
        TranslationButton.Opacity = 1;
        TranslationButton.IsChecked = false;
        SentenceTranslationContent.Visibility = Visibility.Collapsed;
        SentenceTranslationSection.Visibility = _sentenceTranslationEnabled ? Visibility.Visible : Visibility.Collapsed;
        if (DataContext is PhrasePopupViewModel model) TranslationButton.Content = model.TranslationShowLabel;
    }

    private void OnTranslationToggled(object sender, RoutedEventArgs e)
    {
        var expanded = TranslationButton.IsChecked == true;
        SentenceTranslationContent.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        if (DataContext is PhrasePopupViewModel model)
            TranslationButton.Content = expanded ? model.TranslationHideLabel : model.TranslationShowLabel;
        if (IsVisible && _anchor is { } anchor) Position(anchor);
        // Resizing can move the button away from the cursor; establish distance against the new bounds.
        _hoverTracker.Reset();
    }

    private void MeasureContent(ScreenRect workArea, double scale)
    {
        var availableWidth = workArea.Width / scale;
        var availableHeight = Math.Floor(workArea.Height * 2d / 3) / scale;
        MaxHeight = availableHeight;
        var padding = PopupScrollViewer.Padding.Left + PopupScrollViewer.Padding.Right
            + ContentPanel.Margin.Left + ContentPanel.Margin.Right
            + PopupFrame.BorderThickness.Left + PopupFrame.BorderThickness.Right;

        // Realize the current templates before choosing a readable column or a wider headword.
        PopupLayout.Measure(new Size(availableWidth, double.PositiveInfinity));
        PopupLayout.UpdateLayout();
        Heading.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var readingWidth = Math.Min(availableWidth, Math.Max(ReadingWidth, Heading.DesiredSize.Width + padding + 34));
        PopupLayout.Measure(new Size(readingWidth, double.PositiveInfinity));
        PopupLayout.UpdateLayout();
        PopupLayout.Measure(new Size(readingWidth, double.PositiveInfinity));
        Width = Math.Min(availableWidth, Math.Max(MinimumWidth, PopupLayout.DesiredSize.Width));
        PopupLayout.Measure(new Size(Width, double.PositiveInfinity));
        Height = Math.Min(availableHeight, PopupLayout.DesiredSize.Height);
    }

    private void Position(ScreenRect anchor)
    {
        if (!_nativeHost.TryGetWorkArea(anchor, out var workArea, out var workAreaError))
        {
            _logger?.LogWarning("[OVERLAY] Popup monitor work area is unavailable: error={0}.", workAreaError);
            HidePopup();
            return;
        }

        var handle = new WindowInteropHelper(this).Handle;
        // Native bounds and anchors share physical pixels; WPF Left/Top use DIPs.
        // A move to another monitor may change the popup's DPI and native size once.
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var dpi = _nativeHost.ReadDpi(handle);
            var scale = dpi == 0 ? 1 : dpi / 96d;
            MeasureContent(workArea, scale);
            if (!IsVisible)
                Show();
            if (!_nativeHost.TryGetWindowBounds(handle, out var window))
            {
                _logger?.LogWarning("[OVERLAY] Popup window bounds are unavailable.");
                HidePopup();
                return;
            }
            var gap = (int)Math.Ceiling(8 * scale);
            var placement = CalculatePlacement(anchor, workArea, window.Width, window.Height, gap, _anchorOrientation);
            Height = placement.Height / scale;
            if (!_nativeHost.TrySetWindowPosition(handle, placement, out var positionError))
            {
                _logger?.LogWarning("[OVERLAY] Popup positioning failed: error={0}.", positionError);
                HidePopup();
                return;
            }
            _logger?.Log(LogLevel.Trace, null, "[OVERLAY] Popup positioned: anchor={0}, workArea={1}, dpi={2}, bounds={3}.",
                anchor, workArea, dpi, placement);
            if (_nativeHost.ReadDpi(handle) == dpi)
                break;
        }
    }

    internal static ScreenRect CalculatePlacement(
        ScreenRect anchor,
        ScreenRect workArea,
        int width,
        int height,
        int gap,
        TextOrientation orientation = TextOrientation.Horizontal)
    {
        width = Math.Min(width, workArea.Width);
        height = Math.Min(height, (int)Math.Floor(workArea.Height * 2d / 3));
        var leftSpace = anchor.X - gap - workArea.X;
        var rightSpace = workArea.Right - anchor.Right - gap;
        if (Math.Max(leftSpace, rightSpace) >= width)
        {
            // For vertical text, prefer the left side to keep the active column and right-side furigana uncovered.
            var placeRight = orientation == TextOrientation.Vertical
                ? leftSpace < width
                : rightSpace >= leftSpace;
            var sideX = placeRight ? anchor.Right + gap : anchor.X - gap - width;
            sideX = Math.Clamp(sideX, workArea.X, workArea.Right - width);
            return new ScreenRect(sideX, Math.Clamp(anchor.Y, workArea.Y, workArea.Bottom - height), width, height);
        }

        // If neither side fits, use a vertical slot without clamping the popup over its source.
        var aboveSpace = Math.Max(0, anchor.Y - gap - workArea.Y);
        var belowSpace = Math.Max(0, workArea.Bottom - anchor.Bottom - gap);
        var below = belowSpace >= height || belowSpace >= aboveSpace;
        var verticalSpace = below ? belowSpace : aboveSpace;
        if (verticalSpace > 0)
            height = Math.Min(height, verticalSpace);
        var x = Math.Clamp(anchor.X, workArea.X, workArea.Right - width);
        var y = below ? anchor.Bottom + gap : anchor.Y - height - gap;
        y = Math.Clamp(y, workArea.Y, workArea.Bottom - height);
        return new ScreenRect(x, y, width, height);
    }

    private void ConfigureMouseInput()
    {
        var handle = new WindowInteropHelper(this).Handle;
        _nativeHost.ConfigureInput(handle, clickThrough: false);
    }

    private nint WindowProc(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == WmMouseActivate)
        {
            handled = true;
            return MaNoActivate;
        }
        if (message == WmMouseWheel)
        {
            // Route directly to the scroll viewer even though this window never takes keyboard focus.
            var delta = unchecked((short)(wParam.ToInt64() >> 16));
            ScrollPopup(delta);
            handled = true;
        }
        return nint.Zero;
    }
}
