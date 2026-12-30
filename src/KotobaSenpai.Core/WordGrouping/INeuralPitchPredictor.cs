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
/// When present, <see cref="BoundaryProbabilities"/> has the same length as <see cref="MoraTokenIndices"/> and stores
/// the calibrated probability of an accentual-phrase boundary before mora <c>t</c> in <c>[0, 1]</c>, clamped to
/// <c>1.0f</c> on hard <c>prev_gap</c> boundaries.
/// </summary>
public sealed record NeuralSentencePrediction(
    IReadOnlyList<int> MoraTokenIndices,
    IReadOnlyList<NeuralAccentPhrase> Phrases,
    IReadOnlyList<float>? BoundaryProbabilities = null);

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

    float NominalCompoundMergeConfidenceThreshold => 0.85f;

    NeuralSentencePrediction? PredictSentence(IReadOnlyList<Token> tokens);

    NeuralCompoundPrediction? PredictCompound(IReadOnlyList<Token> tokens);
}
