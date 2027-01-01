using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KotobaSenpai.App.Logging;
using KotobaSenpai.App.Resources;
using KotobaSenpai.Core.Assets;
using KotobaSenpai.Core.Diagnostics;
using KotobaSenpai.Core.Localization;
using KotobaSenpai.Core.Logging;
using KotobaSenpai.Core.Settings;
using KotobaSenpai.Core.PhraseAnalysis;

namespace KotobaSenpai.App.ViewModels;

public sealed partial class ThemeModeChoice(AppThemeMode mode, string name) : ObservableObject
{
    public AppThemeMode Mode { get; } = mode;

    [ObservableProperty]
    private string _name = name;
}

/// <summary>Owns page preferences and composes shared language and LLM settings state.</summary>
public sealed partial class SettingsPageViewModel : ObservableObject, IDisposable
{
    public const double MinimumFuriganaFontScale = 0.1;
    public const double MaximumFuriganaFontScale = 0.5;

    private readonly ISettingsService _settings;
    private readonly IStringLocalizer _localizer;
    private readonly IExplanationLanguagePreferences _explanationPreferences;
    private readonly CaptureBorderPreferences _captureBorder;
    private readonly SentenceTranslationPreferences _sentenceTranslation;
    private readonly IDiagnosticBundleExporter _diagnosticBundleExporter;
    private readonly ILogger _logger;
    private bool _isExportingDiagnosticBundle;
    private bool _diagnosticRecordingSaveFailed;
    private string? _sentenceTranslationStatusKey;
    private string? _captureBorderErrorKey;
    private string? _logLevelErrorKey;
    private string? _explanationStatusKey;
    private double _furiganaFontScale;
    private LogLevel _selectedLogLevel;
    private bool _disposed;

    public SettingsPageViewModel(ISettingsService settings,
        ILanguagePreferences language, LlmSettingsViewModel llm, IStringLocalizer localizer,
        IExplanationLanguagePreferences explanationLanguage, OverlayAppearanceViewModel overlayAppearance,
        CaptureBorderPreferences captureBorder, SentenceTranslationPreferences sentenceTranslation,
        ShortcutSettingsViewModel shortcuts, SpeechSettingsViewModel speech,
        AnkiConnectSettingsViewModel anki,
        IDiagnosticBundleExporter diagnosticBundleExporter, ILogger logger,
        OcrSettingsViewModel ocr,
        AssetManagementViewModel assets)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        Shortcuts = shortcuts ?? throw new ArgumentNullException(nameof(shortcuts));
        Speech = speech ?? throw new ArgumentNullException(nameof(speech));
        Anki = anki ?? throw new ArgumentNullException(nameof(anki));
        Ocr = ocr ?? throw new ArgumentNullException(nameof(ocr));
        Assets = assets ?? throw new ArgumentNullException(nameof(assets));
        var voiceItem = Assets.OptionalPackages.FirstOrDefault(p => p.PackageId == AssetPackageIds.TtsVoicevoxNemo);
        if (voiceItem is not null)
            Speech.AttachAssetPackage(voiceItem);
        var ocrItem = Assets.OptionalPackages.FirstOrDefault(p => p.PackageId == AssetPackageIds.OcrVerticalNdlocr);
        if (ocrItem is not null)
            Ocr.AttachAssetPackage(ocrItem);
        _localizer = localizer;
        _explanationPreferences = explanationLanguage;
        _captureBorder = captureBorder ?? throw new ArgumentNullException(nameof(captureBorder));
        _sentenceTranslation = sentenceTranslation ?? throw new ArgumentNullException(nameof(sentenceTranslation));
        _diagnosticBundleExporter = diagnosticBundleExporter ?? throw new ArgumentNullException(nameof(diagnosticBundleExporter));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _explanationLanguage = explanationLanguage.CustomLanguage ?? string.Empty;
        Language = language;
        Llm = llm;
        OverlayAppearance = overlayAppearance;
        _selectedTheme = ThemePreferences.Load(_settings) ?? AppThemeMode.Auto;
        _selectedLogLevel = LogConfiguration.LoadMinimumLevel(settings);
        _furiganaFontScale = NormalizeFontScale(FuriganaFontSettings.LoadFontScale(settings));
        ThemeModes = [new(AppThemeMode.Auto, string.Empty), new(AppThemeMode.Light, string.Empty), new(AppThemeMode.Dark, string.Empty)];
        RefreshThemeNames();
        _localizer.CultureChanged += OnCultureChanged;
        _explanationPreferences.EffectiveLanguageChanged += OnExplanationLanguageChanged;
    }

    public ILanguagePreferences Language { get; }
    public LlmSettingsViewModel Llm { get; }
    public OverlayAppearanceViewModel OverlayAppearance { get; }
    public ShortcutSettingsViewModel Shortcuts { get; }
    public SpeechSettingsViewModel Speech { get; }
    public AnkiConnectSettingsViewModel Anki { get; }
    public OcrSettingsViewModel Ocr { get; }
    public AssetManagementViewModel Assets { get; }

    public bool SentenceTranslationEnabled
    {
        get => _sentenceTranslation.Enabled;
        set
        {
            if (value == SentenceTranslationEnabled) return;
            try
            {
                _sentenceTranslation.Enabled = value;
                _sentenceTranslationStatusKey = ResourceKeys.SentenceTranslation_Saved;
            }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
            {
                _sentenceTranslationStatusKey = ResourceKeys.SentenceTranslation_SaveFailed;
            }
            OnPropertyChanged(nameof(SentenceTranslationEnabled));
            OnPropertyChanged(nameof(SentenceTranslationStatus));
        }
    }

    public string SentenceTranslationStatus => _sentenceTranslationStatusKey is null ? string.Empty : _localizer.Get(_sentenceTranslationStatusKey);
    public IReadOnlyList<ThemeModeChoice> ThemeModes { get; }
    public IReadOnlyList<LogLevel> LogLevels { get; } = Enum.GetValues<LogLevel>();

    [ObservableProperty]
    private AppThemeMode _selectedTheme;

    [ObservableProperty]
    private string _explanationLanguage;

    public string EffectiveExplanationLanguage => _localizer.Get(ResourceKeys.ExplanationLanguage_Current,
        _explanationPreferences.CustomLanguage ?? Language.CurrentCulture.NativeName);

    public string ExplanationLanguageStatus
        => _explanationStatusKey is null ? string.Empty : _localizer.Get(_explanationStatusKey);

    [RelayCommand]
    private void SaveExplanationLanguage()
    {
        try
        {
            if (_explanationPreferences.TrySave(ExplanationLanguage))
            {
                ExplanationLanguage = _explanationPreferences.CustomLanguage ?? string.Empty;
                _explanationStatusKey = ResourceKeys.ExplanationLanguage_Saved;
            }
            else
                _explanationStatusKey = ResourceKeys.ExplanationLanguage_Invalid;
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            _explanationStatusKey = ResourceKeys.ExplanationLanguage_SaveFailed;
        }
        OnPropertyChanged(nameof(EffectiveExplanationLanguage));
        OnPropertyChanged(nameof(ExplanationLanguageStatus));
    }

    private void OnExplanationLanguageChanged(object? sender, EventArgs e)
    {
        _explanationStatusKey = ResourceKeys.ExplanationLanguage_Saved;
        OnPropertyChanged(nameof(EffectiveExplanationLanguage));
        OnPropertyChanged(nameof(ExplanationLanguageStatus));
    }

    public double FuriganaFontScale
    {
        get => _furiganaFontScale;
        set
        {
            if (SetProperty(ref _furiganaFontScale, NormalizeFontScale(value)))
                FuriganaFontSettings.SaveFontScale(_settings, _furiganaFontScale);
        }
    }

    public bool ShowCaptureBorder
    {
        get => _captureBorder.ShowBorder;
        set
        {
            if (value == ShowCaptureBorder) return;
            try
            {
                _captureBorder.ShowBorder = value;
                _captureBorderErrorKey = null;
            }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
            {
                _captureBorderErrorKey = ResourceKeys.CaptureBorder_SaveFailed;
            }
            OnPropertyChanged(nameof(ShowCaptureBorder));
            OnPropertyChanged(nameof(CaptureBorderError));
        }
    }

    public string CaptureBorderError => _captureBorderErrorKey is null ? string.Empty : _localizer.Get(_captureBorderErrorKey);

    public LogLevel SelectedLogLevel
    {
        get => _selectedLogLevel;
        set
        {
            if (value == _selectedLogLevel || !Enum.IsDefined(value)) return;
            try
            {
                LogConfiguration.SaveMinimumLevel(_settings, value);
                _selectedLogLevel = value;
                _logLevelErrorKey = null;
            }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
            {
                _logLevelErrorKey = ResourceKeys.LogLevel_SaveFailed;
            }
            OnPropertyChanged(nameof(SelectedLogLevel));
            OnPropertyChanged(nameof(LogLevelError));
        }
    }

    public string LogLevelError => _logLevelErrorKey is null ? string.Empty : _localizer.Get(_logLevelErrorKey);

    public bool DiagnosticRecordingEnabled
    {
        get => DiagnosticRecordingSettings.IsEnabled(_settings);
        set
        {
            if (value == DiagnosticRecordingEnabled) return;
            try
            {
                DiagnosticRecordingSettings.SetEnabled(_settings, value);
                _diagnosticRecordingSaveFailed = false;
            }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
            {
                _diagnosticRecordingSaveFailed = true;
            }
            OnPropertyChanged(nameof(DiagnosticRecordingEnabled));
            OnPropertyChanged(nameof(DiagnosticRecordingError));
        }
    }

    public string DiagnosticRecordingError => _diagnosticRecordingSaveFailed
        ? _localizer.Get(ResourceKeys.DiagnosticRecording_SaveFailed) : string.Empty;

    public bool IsExportingDiagnosticBundle
    {
        get => _isExportingDiagnosticBundle;
        private set
        {
            if (!SetProperty(ref _isExportingDiagnosticBundle, value)) return;
            OnPropertyChanged(nameof(CanExportDiagnosticBundle));
        }
    }

    public bool CanExportDiagnosticBundle => !IsExportingDiagnosticBundle;

    public IReadOnlyList<DiagnosticBundleFile> CollectDiagnosticBundleFiles()
        => _diagnosticBundleExporter.Collect();

    public string BuildDiagnosticBundleContents(IReadOnlyList<DiagnosticBundleFile> files)
    {
        var lines = new List<string>();
        var logs = files.Count(file => file.EntryName.StartsWith("logs/", StringComparison.Ordinal));
        lines.Add(_localizer.Get(logs > 0 ? ResourceKeys.DiagnosticExport_LogFiles : ResourceKeys.DiagnosticExport_NoLogs,
            logs > 0 ? [logs] : []));

        (string Prefix, string ResourceKey)[] categories =
        [
            ("frame-", ResourceKeys.DiagnosticExport_Frames),
            ("ocr-", ResourceKeys.DiagnosticExport_Ocr),
            ("tokens-", ResourceKeys.DiagnosticExport_Tokens),
            ("phrase-", ResourceKeys.DiagnosticExport_Phrases),
            ("llm-req-", ResourceKeys.DiagnosticExport_LlmRequests),
            ("llm-resp-", ResourceKeys.DiagnosticExport_LlmResponses),
            ("llm-groups-", ResourceKeys.DiagnosticExport_LlmGroups),
            ("llm-words-", ResourceKeys.DiagnosticExport_LlmWords),
        ];
        foreach (var (prefix, key) in categories)
        {
            var count = files.Count(file => file.EntryName.StartsWith("diag/" + prefix, StringComparison.Ordinal));
            if (count > 0) lines.Add(_localizer.Get(key, count));
        }
        if (!files.Any(file => file.EntryName.StartsWith("diag/", StringComparison.Ordinal)))
            lines.Add(_localizer.Get(ResourceKeys.DiagnosticExport_NoDiagnostics));
        return string.Join(Environment.NewLine, lines.Select(line => "- " + line));
    }

    public async Task<bool> ExportDiagnosticBundleAsync(IReadOnlyList<DiagnosticBundleFile> files, string destinationPath)
    {
        if (IsExportingDiagnosticBundle) return false;
        IsExportingDiagnosticBundle = true;
        try
        {
            await Task.Run(() => _diagnosticBundleExporter.Create(files, destinationPath));
            return true;
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or ArgumentException
            or InvalidOperationException or NotSupportedException)
        {
            LogDiagnosticExportFailure(ex);
            return false;
        }
        finally { IsExportingDiagnosticBundle = false; }
    }

    public void LogDiagnosticExportFailure(Exception exception)
        => _logger.LogError(exception, "Failed to export the diagnostic bundle.");

    public void LogWarning(string message, params object[] args)
        => _logger.LogWarning(message, args);

    partial void OnSelectedThemeChanged(AppThemeMode value) => ThemePreferences.Save(_settings, value);

    private static double NormalizeFontScale(double value)
        => Math.Clamp(double.IsFinite(value) && value > 0 ? value : FuriganaFontSettings.DefaultFontScale,
            MinimumFuriganaFontScale, MaximumFuriganaFontScale);

    private void RefreshThemeNames()
    {
        foreach (var choice in ThemeModes)
            choice.Name = _localizer.Get(choice.Mode switch
            {
                AppThemeMode.Light => ResourceKeys.ThemeMode_Light,
                AppThemeMode.Dark => ResourceKeys.ThemeMode_Dark,
                _ => ResourceKeys.ThemeMode_Auto,
            });
    }

    private void OnCultureChanged(object? sender, EventArgs e)
    {
        RefreshThemeNames();
        OverlayAppearance.RefreshLanguage();
        Speech.RefreshLanguage();
        Anki.RefreshLanguage();
        Ocr.RefreshLanguage();
        OnPropertyChanged(nameof(EffectiveExplanationLanguage));
        OnPropertyChanged(nameof(ExplanationLanguageStatus));
        OnPropertyChanged(nameof(CaptureBorderError));
        OnPropertyChanged(nameof(LogLevelError));
        OnPropertyChanged(nameof(SentenceTranslationStatus));
        OnPropertyChanged(nameof(DiagnosticRecordingError));
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _localizer.CultureChanged -= OnCultureChanged;
        _explanationPreferences.EffectiveLanguageChanged -= OnExplanationLanguageChanged;
        Speech.Dispose();
        Anki.Dispose();
        Ocr.Dispose();
        Assets.Dispose();
        Llm.Dispose();
    }
}
