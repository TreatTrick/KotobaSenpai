using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using KotobaSenpai.Core.Anki;
using KotobaSenpai.Core.Assets;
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
[System.Diagnostics.CodeAnalysis.SuppressMessage(
    "Design",
    "CA1001:Types that own disposable fields should be disposable",
    Justification = "WPF Window cancels and releases its ref-counted CancellationTokenSource in the Closed handler.")]
public sealed partial class PhrasePopup : Window
{
    private const int WmMouseActivate = 0x0021;
    private const int WmMouseWheel = 0x020A;
    private const int MaNoActivate = 3;
    private const double ReadingWidth = 440;
    private const double MinimumWidth = 280;
    // HeadingSpeakButton (26) + gap (4) + AnkiAddButton (26) + container margin (8) = 64 DIP.
    private const double HeadingButtonsReservation = 64;

    private readonly IStringLocalizer? _localizer;
    private readonly ILogger? _logger;
    private readonly IOverlayWindowRegistry? _windowRegistry;
    private readonly IPopupMouseHook? _mouseHook;
    private readonly IOverlayNativeHost _nativeHost;
    private readonly SpeechPlaybackCoordinator? _speech;
    private readonly AnkiExportCoordinator? _anki;
    private readonly IAssetSettingsNavigator? _settingsNavigator;
    private readonly object _closeGate = new();
    private readonly CancellationTokenSource _closeCts = new();
    private int _closeCtsRefs = 1;
    private bool _isAddingCurrentCard;
    private readonly HashSet<Button> _inFlightMemberButtons = [];
    private bool _isClosed;
    private int _ankiDisplayVersion;
    private int _speechRequestVersion;
    private ButtonBase? _activeLoadingButton;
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
        SpeechPlaybackCoordinator? speech = null,
        AnkiExportCoordinator? anki = null,
        IAssetSettingsNavigator? settingsNavigator = null)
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
        _anki = anki;
        _settingsNavigator = settingsNavigator;
        if (_speech is not null)
            _speech.AvailabilityChanged += OnSpeechAvailabilityChanged;
        if (_anki is not null)
            _anki.AvailabilityChanged += OnAnkiAvailabilityChanged;
        IsVisibleChanged += (_, _) => UpdateMouseInputHook();
        Closed += (_, _) =>
        {
            var shouldCancel = false;
            lock (_closeGate)
            {
                if (!_isClosed)
                {
                    _isClosed = true;
                    shouldCancel = true;
                }
            }
            ResetSpeechLoading();
            if (shouldCancel)
            {
                _closeCts.Cancel();
                ReleaseCloseCtsRef();
            }
            if (_speech is not null)
                _speech.AvailabilityChanged -= OnSpeechAvailabilityChanged;
            if (_anki is not null)
                _anki.AvailabilityChanged -= OnAnkiAvailabilityChanged;
            ReleaseMouseInputHook();
        };
        SourceInitialized += (_, _) =>
        {
            ConfigureMouseInput();
            var handle = new WindowInteropHelper(this).Handle;
            var windowHandle = new WindowHandle(handle);
            HwndSource.FromHwnd(handle)?.AddHook(WindowProc);
            _windowRegistry?.Register(windowHandle);
            // WPF resets WindowInteropHelper.Handle before raising Closed.
            Closed += (_, _) => _windowRegistry?.Unregister(windowHandle);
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
            headingUtterance, sentenceUtterance, memberUtterances, _speech?.IsAvailable == true, _anki?.IsEnabled == true);
        UpdateAnkiUiState();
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
            isSpeechAvailable: _speech?.IsAvailable == true,
            isAnkiEnabled: _anki?.IsEnabled == true);
        UpdateAnkiUiState();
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
            headingUtterance, sentenceUtterance, _speech?.IsAvailable == true, _anki?.IsEnabled == true);
        UpdateAnkiUiState();
        ShowAndPosition(anchor, orientation);
    }

    public void HidePopup()
    {
        _hoverTracker.Reset();
        ResetSpeechLoading();
        DetachAnkiDisplay();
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
        SpeechUtterance? headingUtterance = null, SpeechUtterance? sentenceUtterance = null,
        TextOrientation? orientation = null)
    {
        if (!IsVisible || _anchor is not { } anchor)
            return false;
        if (orientation is { } resolvedOrientation)
            _anchorOrientation = resolvedOrientation;
        var available = _speech?.IsAvailable == true;
        RefreshContent(anchor, hasMeaning
            ? PhrasePopupViewModel.ForWord(meaning, _localizer, sentence: sentence,
                headingUtterance: headingUtterance, sentenceUtterance: sentenceUtterance, isSpeechAvailable: available, isAnkiEnabled: _anki?.IsEnabled == true)
            : PhrasePopupViewModel.ForWord(meaning, _localizer, showMeaning: false, sentence,
                headingUtterance, sentenceUtterance, available, _anki?.IsEnabled == true));
        return true;
    }

    /// <summary>Refreshes an already open phrase-group popup in place, preserving its scroll offset and translation state.</summary>
    internal bool RefreshGroupContent(
        string label, string meaning, string grammar,
        IReadOnlyList<WordMeaningView>? memberMeanings, string reading, SentenceTranslation? sentence,
        SpeechUtterance? headingUtterance = null, SpeechUtterance? sentenceUtterance = null,
        IReadOnlyList<SpeechUtterance?>? memberUtterances = null,
        TextOrientation? orientation = null)
    {
        if (!IsVisible || _anchor is not { } anchor)
            return false;
        if (orientation is { } resolvedOrientation)
            _anchorOrientation = resolvedOrientation;
        RefreshContent(anchor,
            PhrasePopupViewModel.ForPhrase(
                label, meaning, grammar, memberMeanings, _localizer, reading, sentence,
                headingUtterance, sentenceUtterance, memberUtterances, _speech?.IsAvailable == true, _anki?.IsEnabled == true));
        return true;
    }

    private void OnSpeechAvailabilityChanged(object? sender, EventArgs e)
    {
        void Apply()
        {
            if (IsWindowClosed())
                return;
            var available = _speech?.IsAvailable == true;
            if (!available)
                ResetSpeechLoading();
            if (DataContext is PhrasePopupViewModel current)
                DataContext = current.WithSpeechAvailability(available);
        }

        if (Dispatcher.CheckAccess())
            Apply();
        else if (!IsWindowClosed() && !Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished)
            Dispatcher.BeginInvoke(Apply);
    }

    private void OnSpeakButtonClick(object sender, RoutedEventArgs e)
    {
        if (_speech is null || !_speech.IsAvailable)
        {
            _settingsNavigator?.NavigateTo(SettingsSection.SpeechVoicePack);
            HidePopup();
            return;
        }
        if (sender is not ButtonBase { Tag: SpeechUtterance { HasContent: true } utterance } button)
            return;

        _ = SpeakSafeAsync(utterance, button);
    }


    private void OnAnkiAvailabilityChanged(object? sender, EventArgs e)
    {
        void Apply()
        {
            if (IsWindowClosed())
                return;
            _inFlightMemberButtons.Clear();
            if (DataContext is PhrasePopupViewModel current)
                DataContext = current.WithAnkiEnabled(_anki?.IsEnabled == true);
            UpdateAnkiUiState();
        }

        if (Dispatcher.CheckAccess())
            Apply();
        else if (!IsWindowClosed() && !Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished)
            Dispatcher.BeginInvoke(Apply);
    }

    private void OnAddToAnkiClick(object sender, RoutedEventArgs e)
    {
        if (_anki is null || !_anki.IsEnabled || _isAddingCurrentCard || IsWindowClosed())
            return;
        if (DataContext is not PhrasePopupViewModel model || !model.CanAddToAnki)
            return;

        var draft = model.BuildAnkiCardDraft();
        var displayVersion = _ankiDisplayVersion;
        _isAddingCurrentCard = true;
        UpdateAnkiUiState();
        AnkiStatusText.Text = _localizer?.Get("Anki_Status_Adding") ?? "Adding to Anki...";
        AnkiStatusText.Visibility = Visibility.Visible;
        RepositionIfVisible();

        BeginAnkiExport(
            draft,
            displayVersion,
            statusMessage =>
            {
                AnkiStatusText.Text = statusMessage;
                AnkiStatusText.Visibility = Visibility.Visible;
                _isAddingCurrentCard = false;
                UpdateAnkiUiState();
                RepositionIfVisible();
            },
            onClosedBeforeStart: () => _isAddingCurrentCard = false);
    }

    private void OnAddMemberToAnkiClick(object sender, RoutedEventArgs e)
    {
        if (_anki is null || !_anki.IsEnabled || IsWindowClosed())
            return;
        if (sender is not Button { Tag: PhrasePopupWordViewModel member } button || !member.CanAddToAnki)
            return;
        if (DataContext is not PhrasePopupViewModel model)
            return;
        if (!_inFlightMemberButtons.Add(button))
            return;

        var draft = model.BuildAnkiCardDraft(member);
        var displayVersion = _ankiDisplayVersion;
        button.IsEnabled = false;
        var statusText = FindMemberStatusText(button);
        if (statusText is not null)
        {
            statusText.Text = _localizer?.Get("Anki_Status_Adding") ?? "Adding to Anki...";
            statusText.Visibility = Visibility.Visible;
        }
        RepositionIfVisible();

        BeginAnkiExport(
            draft,
            displayVersion,
            statusMessage =>
            {
                _inFlightMemberButtons.Remove(button);
                if (statusText is not null)
                {
                    statusText.Text = statusMessage;
                    statusText.Visibility = Visibility.Visible;
                }
                button.IsEnabled = !IsWindowClosed()
                    && DataContext is PhrasePopupViewModel current
                    && current.IsAnkiEnabled
                    && member.CanAddToAnki;
                RepositionIfVisible();
            },
            onClosedBeforeStart: () => _inFlightMemberButtons.Remove(button));
    }

    private void BeginAnkiExport(
        AnkiCardDraft draft,
        int displayVersion,
        Action<string> onDisplayCompletion,
        Action? onClosedBeforeStart = null)
    {
        CancellationToken closeToken;
        lock (_closeGate)
        {
            if (_isClosed)
            {
                onClosedBeforeStart?.Invoke();
                return;
            }
            _closeCtsRefs++;
            closeToken = _closeCts.Token;
        }

        _ = ExportCardInBackgroundAsync(draft, displayVersion, onDisplayCompletion, closeToken);
    }

    private void UpdateAnkiUiState()
    {
        if (DataContext is PhrasePopupViewModel model)
        {
            AnkiAddButton.IsEnabled = !IsWindowClosed() && !_isAddingCurrentCard && model.CanAddToAnki;
            AnkiAddButton.ToolTip = model.AddToAnkiTooltip;
        }
        else
        {
            AnkiAddButton.IsEnabled = false;
            AnkiAddButton.ToolTip = null;
        }
    }

    private bool IsWindowClosed()
    {
        lock (_closeGate)
            return _isClosed;
    }

    private void ReleaseCloseCtsRef()
    {
        bool shouldDispose;
        lock (_closeGate)
        {
            _closeCtsRefs--;
            shouldDispose = _closeCtsRefs == 0;
        }
        if (shouldDispose)
            _closeCts.Dispose();
    }

    private void RepositionIfVisible()
    {
        if (IsVisible && _anchor is { } anchor)
            Position(anchor);
    }

    private string FormatAnkiStatusText(AnkiExportStatus status) => status switch
    {
        AnkiExportStatus.Added => _localizer?.Get("Anki_Status_Added") ?? "Added to Anki",
        AnkiExportStatus.Duplicate => _localizer?.Get("Anki_Status_Duplicate") ?? "Already exists in Anki",
        AnkiExportStatus.Disabled => _localizer?.Get("Anki_DisabledTooltip") ?? "AnkiConnect is disabled",
        AnkiExportStatus.NotConfigured => _localizer?.Get("Anki_Status_NotConfigured") ?? "Select a deck and note type in Settings → AnkiConnect",
        AnkiExportStatus.MissingFieldMapping => _localizer?.Get("Anki_Status_MissingField") ?? "Map at least one field in Settings → AnkiConnect",
        AnkiExportStatus.ConnectionFailed => _localizer?.Get("Anki_Status_ConnectionFailed") ?? "Cannot reach Anki. Keep Anki Desktop open (Step 1/3).",
        AnkiExportStatus.InvalidApiKey => _localizer?.Get("Anki_Status_InvalidApiKey") ?? "API key mismatch. Check AnkiConnect settings.",
        AnkiExportStatus.AddOnMissing => _localizer?.Get("Anki_Status_AddOnMissing") ?? "AnkiConnect not detected. Install add-on 2055492159 (Step 2).",
        AnkiExportStatus.InvalidDeckOrModel => _localizer?.Get("Anki_Status_InvalidDeckOrModel") ?? "Selected deck or note type not found. Refresh in Settings.",
        _ => _localizer?.Get("Anki_Status_Failed") ?? "Failed to add card to Anki",
    };

    private async Task ExportCardInBackgroundAsync(
        AnkiCardDraft draft,
        int displayVersion,
        Action<string> onDisplayCompletion,
        CancellationToken closeToken)
    {
        try
        {
            var result = await _anki!.AddCardAsync(draft, closeToken).ConfigureAwait(false);
            var isSuccess = result.Status == AnkiExportStatus.Added;
            var status = result.Status;
            var detail = result.Detail;
            PostAnkiCompletion(
                applyUi: () =>
                {
                    if (IsWindowClosed() || displayVersion != _ankiDisplayVersion)
                    {
                        if (!isSuccess)
                        {
                            _logger?.LogWarning(
                                "[ANKI] Background export finished with status {0}{1}.",
                                status,
                                string.IsNullOrWhiteSpace(detail) ? string.Empty : $": {detail}");
                        }
                        return;
                    }
                    onDisplayCompletion(FormatAnkiStatusText(status));
                },
                detachedLogAction: () =>
                {
                    if (!isSuccess)
                    {
                        _logger?.LogWarning(
                            "[ANKI] Background export finished after dispatcher shutdown with status {0}{1}.",
                            status,
                            string.IsNullOrWhiteSpace(detail) ? string.Empty : $": {detail}");
                    }
                });
        }
        catch (OperationCanceledException) when (closeToken.IsCancellationRequested)
        {
            // Expected when the popup window is permanently closed while an export is in flight.
        }
        catch (Exception ex)
        {
            _logger?.LogWarning("[ANKI] Unexpected export error: {0}", ex.Message);
            PostAnkiCompletion(
                applyUi: () =>
                {
                    if (IsWindowClosed() || displayVersion != _ankiDisplayVersion)
                        return;
                    onDisplayCompletion(_localizer?.Get("Anki_Status_Failed") ?? "Failed to add card to Anki");
                },
                detachedLogAction: null);
        }
        finally
        {
            ReleaseCloseCtsRef();
        }
    }

    private void PostAnkiCompletion(Action applyUi, Action? detachedLogAction)
    {
        if (Dispatcher.CheckAccess())
        {
            applyUi();
            return;
        }

        if (IsWindowClosed() || Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
        {
            detachedLogAction?.Invoke();
            return;
        }

        try
        {
            Dispatcher.BeginInvoke(applyUi);
        }
        catch (InvalidOperationException)
        {
            detachedLogAction?.Invoke();
        }
    }

    private async Task SpeakSafeAsync(SpeechUtterance utterance, ButtonBase button)
    {
        if (_isClosed)
            return;

        var requestVersion = ++_speechRequestVersion;
        ClearActiveLoadingButton();
        try
        {
            await _speech!.SpeakAsync(
                utterance,
                onPhaseChanged: phase => HandleSpeechPhaseChanged(requestVersion, button, phase));
        }
        catch (Exception ex)
        {
            _logger?.LogWarning("[OVERLAY] Speech playback failed: {0}", ex.Message);
            ClearSpeechLoadingIfCurrent(requestVersion);
        }
    }

    private void HandleSpeechPhaseChanged(int requestVersion, ButtonBase button, SpeechPlaybackPhase phase)
    {
        void Apply()
        {
            if (_isClosed || requestVersion != _speechRequestVersion)
                return;
            if (phase == SpeechPlaybackPhase.Loading)
                SetActiveLoadingButton(button);
            else
                ClearActiveLoadingButton();
        }

        if (Dispatcher.CheckAccess())
            Apply();
        else if (!_isClosed && !Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished)
            Dispatcher.BeginInvoke(Apply);
    }

    private void ResetSpeechLoading()
    {
        _speechRequestVersion++;
        ClearActiveLoadingButton();
    }

    private void ClearSpeechLoadingIfCurrent(int requestVersion)
    {
        if (requestVersion == _speechRequestVersion)
            ClearActiveLoadingButton();
    }

    private void SetActiveLoadingButton(ButtonBase button)
    {
        if (ReferenceEquals(_activeLoadingButton, button))
        {
            SpeakerButtonState.SetIsLoading(button, true);
            return;
        }

        ClearActiveLoadingButton();
        _activeLoadingButton = button;
        button.Unloaded += OnActiveLoadingButtonUnloaded;
        SpeakerButtonState.SetIsLoading(button, true);
    }

    private void ClearActiveLoadingButton()
    {
        if (_activeLoadingButton is not { } button)
            return;
        button.Unloaded -= OnActiveLoadingButtonUnloaded;
        SpeakerButtonState.SetIsLoading(button, false);
        _activeLoadingButton = null;
    }

    private void OnActiveLoadingButtonUnloaded(object sender, RoutedEventArgs e)
    {
        if (ReferenceEquals(_activeLoadingButton, sender))
            ClearActiveLoadingButton();
    }

    private void RefreshContent(ScreenRect anchor, PhrasePopupViewModel model)
    {
        if (HasSameContent(model))
            return;
        DataContext = model;
        UpdateAnkiUiState();
        // Re-measure and re-place against the same anchor: the popup stays visible and keeps its expanded translation.
        Position(anchor);
        // New content can grow the popup or flip it to the other side, moving it away from the cursor; re-establish the
        // leave distance so the next poll cannot mistake that move for the pointer leaving the popup.
        _hoverTracker.Reset();
    }

    private bool HasSameContent(PhrasePopupViewModel model)
        => DataContext is PhrasePopupViewModel current
            && current.IsSpeechAvailable == model.IsSpeechAvailable
            && current.IsAnkiEnabled == model.IsAnkiEnabled
            && current.Heading == model.Heading
            && current.Reading == model.Reading
            && current.Pos == model.Pos
            && current.Pitch == model.Pitch
            && current.PitchMarker == model.PitchMarker
            && current.ExportPitchAccent == model.ExportPitchAccent
            && current.Meaning == model.Meaning
            && current.Grammar == model.Grammar
            && current.NoMeaningHint == model.NoMeaningHint
            && current.OriginalText == model.OriginalText
            && current.TranslationText == model.TranslationText
            && current.Sentence?.State == model.Sentence?.State
            && HasSameUtterance(current.SentenceUtterance, model.SentenceUtterance)
            && HasSameUtterance(current.HeadingUtterance, model.HeadingUtterance)
            && current.Words.SequenceEqual(model.Words);

    private static bool HasSameUtterance(SpeechUtterance? left, SpeechUtterance? right)
    {
        if (ReferenceEquals(left, right))
            return true;
        if (left is null || right is null)
            return false;
        if (!string.Equals(left.DisplayText, right.DisplayText, StringComparison.Ordinal)
            || left.Phrases.Count != right.Phrases.Count)
            return false;

        for (var i = 0; i < left.Phrases.Count; i++)
        {
            var lp = left.Phrases[i];
            var rp = right.Phrases[i];
            if (lp.AccentPosition != rp.AccentPosition
                || lp.HasPauseAfter != rp.HasPauseAfter
                || lp.IsInterrogative != rp.IsInterrogative
                || lp.Morae.Count != rp.Morae.Count)
                return false;

            for (var j = 0; j < lp.Morae.Count; j++)
            {
                if (lp.Morae[j] != rp.Morae[j])
                    return false;
            }
        }

        return true;
    }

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
        var handle = new WindowHandle(new WindowInteropHelper(this).Handle);
        if (!_nativeHost.TryGetWindowBounds(handle, out var bounds))
            return false;
        return _hoverTracker.ShouldRemainOpen(bounds, cursorX, cursorY,
            _nativeHost.ReadDpiScale(handle), isOverSource);
    }

    private void ShowAndPosition(ScreenRect anchor, TextOrientation orientation = TextOrientation.Horizontal)
    {
        _anchor = anchor;
        _anchorOrientation = orientation;
        ResetSpeechLoading();
        DetachAnkiDisplay();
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

    private void DetachAnkiDisplay()
    {
        _ankiDisplayVersion++;
        _isAddingCurrentCard = false;
        _inFlightMemberButtons.Clear();
        AnkiStatusText.Text = string.Empty;
        AnkiStatusText.Visibility = Visibility.Collapsed;
        ResetMemberAnkiVisuals(WordsSection);
        UpdateAnkiUiState();
    }

    private static TextBlock? FindMemberStatusText(DependencyObject memberButton)
    {
        DependencyObject? current = memberButton;
        while (current is not null)
        {
            if (current is Border)
                return FindNamedDescendant<TextBlock>(current, "MemberAnkiStatusText");
            current = VisualTreeHelper.GetParent(current);
        }
        return null;
    }

    private void ResetMemberAnkiVisuals(DependencyObject root)
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is TextBlock text && string.Equals(text.Name, "MemberAnkiStatusText", StringComparison.Ordinal))
            {
                text.Text = string.Empty;
                text.Visibility = Visibility.Collapsed;
            }
            else if (child is Button button
                && string.Equals(button.Name, "MemberAnkiAddButton", StringComparison.Ordinal)
                && button.Tag is PhrasePopupWordViewModel member)
            {
                button.IsEnabled = !IsWindowClosed() && member.CanAddToAnki;
            }
            ResetMemberAnkiVisuals(child);
        }
    }

    private static T? FindNamedDescendant<T>(DependencyObject root, string name) where T : FrameworkElement
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match && string.Equals(match.Name, name, StringComparison.Ordinal))
                return match;
            var nested = FindNamedDescendant<T>(child, name);
            if (nested is not null)
                return nested;
        }
        return null;
    }

    private void ResetTranslation()
    {
        _translationVersion++;
        TranslationButton.Opacity = 1;
        TranslationButton.IsChecked = false;
        TranslationButton.Visibility = _sentenceTranslationEnabled ? Visibility.Visible : Visibility.Collapsed;
        Grid.SetColumn(QuickSentenceSpeakButton, _sentenceTranslationEnabled ? 1 : 0);
        QuickSentenceSpeakButton.Margin = _sentenceTranslationEnabled ? new Thickness(8, 0, 0, 0) : new Thickness(0);
        QuickSentenceSpeakButton.HorizontalAlignment = _sentenceTranslationEnabled ? HorizontalAlignment.Stretch : HorizontalAlignment.Left;
        SentenceTranslationContent.Visibility = Visibility.Collapsed;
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
        var readingWidth = Math.Min(availableWidth, Math.Max(ReadingWidth, Heading.DesiredSize.Width + padding + HeadingButtonsReservation));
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

        var handle = new WindowHandle(new WindowInteropHelper(this).Handle);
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
        var handle = new WindowHandle(new WindowInteropHelper(this).Handle);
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
