using KotobaSenpai.Core.Tokenization;

namespace KotobaSenpai.Core.WordGrouping;

/// <summary>One neural accent-phrase prediction aligned to extracted mora offsets.</summary>
public sealed record NeuralAccentPhrase(
    int StartMora,
    int MoraCount,
    int AccentPosition,
    float Confidence);

/// <summary>One forced single-phrase neural prediction for an isolated multi-token compound.</summary>
public sealed record NeuralCompoundPrediction(
    int AccentPosition,
    float Confidence);

/// <summary>
/// Sentence-level neural pitch prediction. <see cref="MoraTokenIndices"/> maps each extracted mora
/// <c>0..T-1</c> to its zero-based index in the caller's input token list (not a compressed kept-token index).
/// </summary>
public sealed record NeuralSentencePrediction(
    IReadOnlyList<int> MoraTokenIndices,
    IReadOnlyList<NeuralAccentPhrase> Phrases);

/// <summary>
/// Optional Layer 5 neural pitch-accent fallback port implemented by platform adapters (e.g., ONNX Runtime).
/// Implementations must be safe to call when unavailable by returning <c>null</c>.
/// </summary>
public interface INeuralPitchPredictor
{
    bool IsAvailable { get; }

    float PhraseConfidenceThreshold { get; }

    float CompoundConfidenceThreshold { get; }

    float GroupCompoundConfidenceThreshold => CompoundConfidenceThreshold;

    NeuralSentencePrediction? PredictSentence(IReadOnlyList<Token> tokens);

    NeuralCompoundPrediction? PredictCompound(IReadOnlyList<Token> tokens);
}
