using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using KotobaSenpai.Core.Anki;
using KotobaSenpai.Core.Geometry;
using KotobaSenpai.Core.Overlay;
using KotobaSenpai.Core.PhraseAnalysis;
using KotobaSenpai.Core.Settings;
using KotobaSenpai.Core.TargetWindow;
using KotobaSenpai.Platform.Windows.Overlay;
using KotobaSenpai.Presentation.Wpf.Overlay;

namespace KotobaSenpai.Presentation.Wpf.Tests;

public sealed class PhrasePopupAnkiTests
{
    [Fact]
    public Task Anki_button_stays_synced_with_availability_after_export_and_shows_disabled_tooltip() => RunSta(() =>
    {
        var settings = new MemorySettings();
        var prefs = new AnkiConnectPreferences(settings);
        prefs.Save(new AnkiConnectConfiguration
        {
            Enabled = true,
            DeckName = "Mining",
            ModelName = "Basic",
            WordField = "Word",
        });
        var client = new ControlledAnkiClient();
        var coordinator = new AnkiExportCoordinator(prefs, client);
        var popup = new PhrasePopup(windowRegistry: new OverlayWindowRegistry(), nativeHost: Win32OverlayNativeHost.Instance, anki: coordinator);
        try
        {
            popup.ShowWordMeaning(new WordMeaningView("橋", "はし", "Noun", "bridge", ""), new ScreenRect(100, 100, 60, 25));
            var addButton = Assert.IsType<Button>(popup.FindName("AnkiAddButton"));
            Assert.True(addButton.IsEnabled);
            Assert.True(ToolTipService.GetShowOnDisabled(addButton));

            addButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump();
            Assert.True(addButton.IsEnabled);
            Assert.Equal("Added to Anki", Assert.IsType<TextBlock>(popup.FindName("AnkiStatusText")).Text);

            // Toggling AnkiConnect off must still disable the button even after a prior export.
            prefs.Update(c => c with { Enabled = false });
            Pump();
            Assert.False(addButton.IsEnabled);
            Assert.Contains("Settings → AnkiConnect", Assert.IsType<string>(addButton.ToolTip), StringComparison.Ordinal);

            prefs.Update(c => c with { Enabled = true });
            Pump();
            Assert.True(addButton.IsEnabled);
        }
        finally { popup.Close(); }
    });

    [Fact]
    public Task HidePopup_cancels_in_flight_export_and_clears_busy_state() => RunSta(() =>
    {
        var settings = new MemorySettings();
        var prefs = new AnkiConnectPreferences(settings);
        prefs.Save(new AnkiConnectConfiguration
        {
            Enabled = true,
            DeckName = "Mining",
            ModelName = "Basic",
            WordField = "Word",
        });
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var client = new ControlledAnkiClient
        {
            CanAddHandler = async (_, ct) =>
            {
                started.TrySetResult();
                try
                {
                    await Task.Delay(Timeout.Infinite, ct);
                }
                catch (OperationCanceledException)
                {
                    cancelled.TrySetResult();
                    throw;
                }
                return AnkiConnectResult<IReadOnlyList<CanAddNoteDetail>>.Success([new CanAddNoteDetail(true)]);
            },
        };
        var coordinator = new AnkiExportCoordinator(prefs, client);
        var popup = new PhrasePopup(windowRegistry: new OverlayWindowRegistry(), nativeHost: Win32OverlayNativeHost.Instance, anki: coordinator);
        try
        {
            popup.ShowWordMeaning(new WordMeaningView("桜", "さくら", "Noun", "cherry blossom", ""), new ScreenRect(100, 100, 60, 25));
            var addButton = Assert.IsType<Button>(popup.FindName("AnkiAddButton"));
            Assert.True(addButton.IsEnabled);

            addButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump();
            Assert.True(started.Task.Wait(TimeSpan.FromSeconds(5)));
            Assert.False(addButton.IsEnabled);

            popup.HidePopup();
            Pump();
            Assert.True(cancelled.Task.Wait(TimeSpan.FromSeconds(5)));
            Assert.True(addButton.IsEnabled);
            Assert.Equal(Visibility.Collapsed, Assert.IsType<TextBlock>(popup.FindName("AnkiStatusText")).Visibility);
        }
        finally { popup.Close(); }
    });

    private static void Pump()
        => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);

    private static Task RunSta(Action action)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { action(); completion.SetResult(); }
            catch (Exception ex) { completion.SetException(ex); }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    private sealed class ControlledAnkiClient : IAnkiConnectClient
    {
        public Func<IReadOnlyList<AnkiNotePayload>, CancellationToken, Task<AnkiConnectResult<IReadOnlyList<CanAddNoteDetail>>>>? CanAddHandler { get; set; }

        public Task<AnkiConnectResult<int>> GetVersionAsync(AnkiConnectEndpoint endpoint, CancellationToken cancellationToken = default)
            => Task.FromResult(AnkiConnectResult<int>.Success(6));

        public Task<AnkiConnectResult<IReadOnlyList<string>>> GetDeckNamesAsync(AnkiConnectEndpoint endpoint, CancellationToken cancellationToken = default)
            => Task.FromResult(AnkiConnectResult<IReadOnlyList<string>>.Success(["Mining"]));

        public Task<AnkiConnectResult<IReadOnlyList<string>>> GetModelNamesAsync(AnkiConnectEndpoint endpoint, CancellationToken cancellationToken = default)
            => Task.FromResult(AnkiConnectResult<IReadOnlyList<string>>.Success(["Basic"]));

        public Task<AnkiConnectResult<IReadOnlyList<string>>> GetModelFieldNamesAsync(AnkiConnectEndpoint endpoint, string modelName, CancellationToken cancellationToken = default)
            => Task.FromResult(AnkiConnectResult<IReadOnlyList<string>>.Success(["Word"]));

        public Task<AnkiConnectResult<string>> StoreMediaFileAsync(AnkiConnectEndpoint endpoint, string filename, string base64Data, CancellationToken cancellationToken = default)
            => Task.FromResult(AnkiConnectResult<string>.Success(filename));

        public Task<AnkiConnectResult<IReadOnlyList<bool>>> CanAddNotesAsync(AnkiConnectEndpoint endpoint, IReadOnlyList<AnkiNotePayload> notes, CancellationToken cancellationToken = default)
            => Task.FromResult(AnkiConnectResult<IReadOnlyList<bool>>.Success(notes.Select(_ => true).ToArray()));

        public Task<AnkiConnectResult<IReadOnlyList<CanAddNoteDetail>>> CanAddNotesWithErrorDetailAsync(AnkiConnectEndpoint endpoint, IReadOnlyList<AnkiNotePayload> notes, CancellationToken cancellationToken = default)
            => CanAddHandler is not null
                ? CanAddHandler(notes, cancellationToken)
                : Task.FromResult(AnkiConnectResult<IReadOnlyList<CanAddNoteDetail>>.Success(notes.Select(_ => new CanAddNoteDetail(true)).ToArray()));

        public Task<AnkiConnectResult<long>> AddNoteAsync(AnkiConnectEndpoint endpoint, AnkiNotePayload note, CancellationToken cancellationToken = default)
            => Task.FromResult(AnkiConnectResult<long>.Success(99));
    }

    private sealed class MemorySettings : ISettingsService
    {
        private readonly Dictionary<string, string?> _values = [];
        public string? GetValue(string key) => _values.GetValueOrDefault(key);
        public void SetValue(string key, string? value) => _values[key] = value;
        public IReadOnlyDictionary<string, string?> GetSnapshot(IEnumerable<string> keys)
            => keys.ToDictionary(key => key, key => _values.GetValueOrDefault(key));
        public bool TryUpdate(IReadOnlyDictionary<string, string?> expected, IReadOnlyDictionary<string, string?> changes)
        {
            foreach (var (key, value) in changes)
                _values[key] = value;
            return true;
        }
    }
}
