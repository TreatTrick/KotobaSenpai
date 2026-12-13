using KotobaSenpai.Core.Ocr;

namespace KotobaSenpai.Core.Workflow;

/// <summary>Filters OCR lines using local linguistic and spatial authenticity signals before grouping or LLM calls.</summary>
public interface IOcrLineAuthenticityFilter
{
    IReadOnlyList<OcrLine> Filter(IReadOnlyList<OcrLine> lines);
}
