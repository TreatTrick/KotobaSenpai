using KotobaSenpai.Core.Diagnostics;
using KotobaSenpai.Core.Llm;
using KotobaSenpai.Core.Ocr;
using KotobaSenpai.Core.PhraseAnalysis;
using KotobaSenpai.Core.Settings;
using KotobaSenpai.Core.TargetWindow;
using KotobaSenpai.Core.WordGrouping;

namespace KotobaSenpai.Core.Workflow;

/// <summary>Optional diagnostic, preference, tracking, and pitch collaborators for <see cref="WordOverlayApplicationService"/>.</summary>
public sealed record WordOverlayWorkflowOptions(
    IDiagnosticReporter? Diagnostics = null,
    ISettingsService? Settings = null,
    ITargetWindowTracker? Tracker = null,
    IExplanationLanguagePreferences? ExplanationLanguage = null,
    SentenceTranslationPreferences? SentenceTranslation = null,
    WordPitchResolver? PitchResolver = null,
    IOcrLineAuthenticityFilter? LineAuthenticityFilter = null,
    OcrOrientationPreferences? OcrOrientation = null,
    LlmAnalysisPreferences? LlmPreferences = null);
