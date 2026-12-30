using KotobaSenpai.Core.WordGrouping;

namespace KotobaSenpai.Platform.Windows.Japanese;

/// <summary>
/// Exact double-precision C# port of <c>tools/PitchAccentModelTrainer/pitch_trainer/decoder.py</c>.
/// Guarantees at most one accent drop per Tokyo accent phrase and respects hard <c>prev_gap</c> boundaries.
/// </summary>
internal static class OnnxPitchDecoder
{
    private const double MinTemperature = 1e-4;
    private const double ProbabilityEpsilon = 1e-12;

    internal static double Sigmoid(double x)
    {
        if (x >= 0.0)
        {
            var z = Math.Exp(-x);
            return 1.0 / (1.0 + z);
        }
        var expX = Math.Exp(x);
        return expX / (1.0 + expX);
    }

    internal static double[] Softmax(double[] scores)
    {
        if (scores.Length == 0)
            return [];

        var maxScore = scores[0];
        for (var i = 1; i < scores.Length; i++)
        {
            if (scores[i] > maxScore)
                maxScore = scores[i];
        }

        var exps = new double[scores.Length];
        var sum = 0.0;
        for (var i = 0; i < scores.Length; i++)
        {
            var e = Math.Exp(scores[i] - maxScore);
            exps[i] = e;
            sum += e;
        }

        if (sum <= 0.0 || !double.IsFinite(sum))
        {
            var uniform = 1.0 / scores.Length;
            Array.Fill(exps, uniform);
            return exps;
        }

        for (var i = 0; i < exps.Length; i++)
            exps[i] /= sum;
        return exps;
    }

    internal static IReadOnlyList<NeuralAccentPhrase> DecodeAccentPhrases(
        ReadOnlySpan<float> boundaryLogits,
        ReadOnlySpan<float> nucleusLogits,
        IReadOnlyList<bool> prevGaps,
        double boundaryTemperature,
        double nucleusTemperature,
        double boundaryThreshold)
        => DecodeSentence(
            boundaryLogits,
            nucleusLogits,
            prevGaps,
            boundaryTemperature,
            nucleusTemperature,
            boundaryThreshold).Phrases;

    internal static (IReadOnlyList<NeuralAccentPhrase> Phrases, float[] BoundaryProbabilities) DecodeSentence(
        ReadOnlySpan<float> boundaryLogits,
        ReadOnlySpan<float> nucleusLogits,
        IReadOnlyList<bool> prevGaps,
        double boundaryTemperature,
        double nucleusTemperature,
        double boundaryThreshold)
    {
        var seqLen = boundaryLogits.Length;
        if (seqLen == 0)
            return ([], []);

        if (nucleusLogits.Length != seqLen || prevGaps.Count != seqLen)
            throw new ArgumentException($"Length mismatch: boundary={seqLen}, nucleus={nucleusLogits.Length}, prevGaps={prevGaps.Count}.");

        var invTb = 1.0 / Math.Max(boundaryTemperature, MinTemperature);
        var boundaryProbs = new double[seqLen];
        var exportedBoundaryProbs = new float[seqLen];
        for (var t = 0; t < seqLen; t++)
        {
            var prob = Sigmoid(boundaryLogits[t] * invTb);
            boundaryProbs[t] = prob;
            exportedBoundaryProbs[t] = prevGaps[t] ? 1.0f : (float)prob;
        }

        var starts = new List<int> { 0 };
        for (var t = 1; t < seqLen; t++)
        {
            if (prevGaps[t] || boundaryProbs[t] >= boundaryThreshold)
                starts.Add(t);
        }

        var phrases = new NeuralAccentPhrase[starts.Count];
        for (var idx = 0; idx < starts.Count; idx++)
        {
            var start = starts[idx];
            var end = idx + 1 < starts.Count ? starts[idx + 1] : seqLen;
            var length = end - start;
            var (accentPos, nucleusConfidence) = ScorePhrase(nucleusLogits, start, length, nucleusTemperature);
            var boundaryConfidence = PhraseBoundaryConfidence(boundaryProbs, prevGaps, start, end, seqLen);
            phrases[idx] = new NeuralAccentPhrase(
                start,
                length,
                accentPos,
                (float)(nucleusConfidence * boundaryConfidence));
        }
        return (phrases, exportedBoundaryProbs);
    }

    internal static NeuralCompoundPrediction DecodeForcedSinglePhrase(
        ReadOnlySpan<float> nucleusLogits,
        double nucleusTemperature)
    {
        if (nucleusLogits.Length == 0)
            throw new ArgumentException("Cannot decode an empty mora sequence.", nameof(nucleusLogits));

        var (accentPos, nucleusConfidence) = ScorePhrase(nucleusLogits, 0, nucleusLogits.Length, nucleusTemperature);
        return new NeuralCompoundPrediction(accentPos, (float)nucleusConfidence);
    }

    private static (int AccentPosition, double Confidence) ScorePhrase(
        ReadOnlySpan<float> nucleusLogits,
        int start,
        int length,
        double nucleusTemperature)
    {
        var invT = 1.0 / Math.Max(nucleusTemperature, MinTemperature);
        // Class 0 represents heiban (no pitch drop) with fixed anchor logit 0.0.
        var scores = new double[length + 1];
        scores[0] = 0.0;
        for (var i = 0; i < length; i++)
            scores[i + 1] = nucleusLogits[start + i] * invT;

        var probs = Softmax(scores);
        var bestPos = 0;
        var bestProb = probs[0];
        for (var pos = 1; pos < probs.Length; pos++)
        {
            if (probs[pos] > bestProb)
            {
                bestPos = pos;
                bestProb = probs[pos];
            }
        }
        return (bestPos, bestProb);
    }

    private static double PhraseBoundaryConfidence(
        double[] boundaryProbs,
        IReadOnlyList<bool> prevGaps,
        int start,
        int end,
        int seqLen)
    {
        var logSum = 0.0;
        var count = 0;

        if (start > 0 && !prevGaps[start])
        {
            logSum += Math.Log(Math.Max(boundaryProbs[start], ProbabilityEpsilon));
            count++;
        }
        for (var t = start + 1; t < end; t++)
        {
            if (!prevGaps[t])
            {
                logSum += Math.Log(Math.Max(1.0 - boundaryProbs[t], ProbabilityEpsilon));
                count++;
            }
        }
        if (end < seqLen && !prevGaps[end])
        {
            logSum += Math.Log(Math.Max(boundaryProbs[end], ProbabilityEpsilon));
            count++;
        }

        return count == 0 ? 1.0 : Math.Exp(logSum / count);
    }
}
