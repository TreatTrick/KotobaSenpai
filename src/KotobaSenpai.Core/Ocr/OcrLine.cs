namespace KotobaSenpai.Core.Ocr;

/// <summary>One line of OCR recognition result: characters in reading order and their character boxes.</summary>
public sealed record OcrLine
{
    public OcrLine(IReadOnlyList<OcrWord> words)
    {
        ArgumentNullException.ThrowIfNull(words);
        Words = words.ToArray();
    }

    public IReadOnlyList<OcrWord> Words { get; }

    /// <summary>Character text concatenated in reading order, used as tokenizer input.</summary>
    public string Text => string.Concat(Words.Select(word => word.Text));

    /// <summary>Mean recognition confidence across characters in this line (0 when empty).</summary>
    public float MeanConfidence => Words.Count == 0 ? 0f : Words.Average(word => word.Confidence);

    /// <summary>Minimum recognition confidence across characters in this line (0 when empty).</summary>
    public float MinConfidence => Words.Count == 0 ? 0f : Words.Min(word => word.Confidence);

    /// <summary>Maximum recognition confidence across characters in this line (0 when empty).</summary>
    public float MaxConfidence => Words.Count == 0 ? 0f : Words.Max(word => word.Confidence);
}