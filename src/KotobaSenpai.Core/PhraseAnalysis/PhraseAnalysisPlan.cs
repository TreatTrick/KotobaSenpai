using KotobaSenpai.Core.Ocr;
using KotobaSenpai.Core.TextAnalysis;
using KotobaSenpai.Core.Tokenization;

namespace KotobaSenpai.Core.PhraseAnalysis;

/// <summary>
/// One prepared OCR layout shared by local grouping, cached preview, and provider analysis.
/// A source line can be split at a completed boundary while retaining its original character boxes.
/// </summary>
public sealed class PhraseAnalysisPlan
{
    internal PhraseAnalysisPlan(
        Guid recognitionId,
        long epoch,
        IReadOnlyList<OcrLine> lines,
        IReadOnlyList<SentenceSegment> segments,
        IReadOnlyList<AnalyzedSegment> analyzedSegments,
        IReadOnlyList<PhraseAnalysisRequest> requests,
        string explanationLanguage = "English",
        bool includeSentenceTranslation = true,
        bool isLocalDictionaryMode = false)
    {
        RecognitionId = recognitionId;
        Epoch = epoch;
        Lines = lines.ToArray();
        Segments = segments.ToArray();
        AnalyzedSegments = analyzedSegments.ToArray();
        Requests = requests.ToArray();
        ExplanationLanguage = explanationLanguage;
        IncludeSentenceTranslation = includeSentenceTranslation;
        IsLocalDictionaryMode = isLocalDictionaryMode;
    }

    public IReadOnlyList<OcrLine> Lines { get; }
    public IReadOnlyList<SentenceSegment> Segments { get; }
    public IReadOnlyList<AnalyzedSegment> AnalyzedSegments { get; }
    public bool IsLocalDictionaryMode { get; }
    internal Guid RecognitionId { get; }
    internal long Epoch { get; }
    internal IReadOnlyList<PhraseAnalysisRequest> Requests { get; }
    internal string ExplanationLanguage { get; }
    internal bool IncludeSentenceTranslation { get; }
}
