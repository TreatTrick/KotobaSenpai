using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using KotobaSenpai.Core.Logging;
using KotobaSenpai.Core.Tokenization;
using KotobaSenpai.Core.WordGrouping;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace KotobaSenpai.Platform.Windows.Japanese;

/// <summary>
/// Optional Layer 5 CPU ONNX Runtime adapter implementing <see cref="INeuralPitchPredictor"/>.
/// Resolves assets from constructor override -> <c>KOTOBA_PITCH_MODEL_DIR</c> -> <c>AppContext.BaseDirectory/Models/pitch-accent</c>.
/// Missing, corrupt, or invalid assets log once and degrade cleanly to a disabled predictor without throwing.
/// </summary>
public sealed class OnnxPitchAccentPredictor : INeuralPitchPredictor, IDisposable
{
    internal const string ModelFileName = "pitch-accent.onnx";
    internal const string VocabFileName = "vocab.json";
    internal const string ConfigFileName = "model_config.json";
    internal const string EnvironmentVariableName = "KOTOBA_PITCH_MODEL_DIR";
    internal static readonly string DefaultRelativeDirectory = Path.Combine("Models", "pitch-accent");

    private const int MaxSentenceMorae = 512;
    private const int MaxCompoundMorae = 64;
    // Legacy v1 model_config.json bundles omit group_compound_confidence_threshold; use the calibrated 85%-precision point.
    private const double DefaultLegacyGroupCompoundConfidenceThreshold = 0.50;

    private readonly InferenceSession? _session;
    private readonly OnnxPitchFeatureEncoder? _encoder;
    private readonly ILogger? _logger;
    private readonly double _boundaryTemperature;
    private readonly double _nucleusTemperature;
    private readonly double _boundaryThreshold;
    private readonly object _gate = new();
    private volatile bool _disposed;
    private bool _runtimeFailureLogged;

    private OnnxPitchAccentPredictor(
        InferenceSession? session,
        OnnxPitchFeatureEncoder? encoder,
        ILogger? logger,
        double boundaryTemperature,
        double nucleusTemperature,
        double boundaryThreshold,
        float phraseConfidenceThreshold,
        float compoundConfidenceThreshold,
        float groupCompoundConfidenceThreshold)
    {
        _session = session;
        _encoder = encoder;
        _logger = logger;
        _boundaryTemperature = boundaryTemperature;
        _nucleusTemperature = nucleusTemperature;
        _boundaryThreshold = boundaryThreshold;
        PhraseConfidenceThreshold = phraseConfidenceThreshold;
        CompoundConfidenceThreshold = compoundConfidenceThreshold;
        GroupCompoundConfidenceThreshold = groupCompoundConfidenceThreshold;
    }

    public bool IsAvailable => _session is not null && _encoder is not null && !_disposed;

    public float PhraseConfidenceThreshold { get; }

    public float CompoundConfidenceThreshold { get; }

    public float GroupCompoundConfidenceThreshold { get; }

    internal double BoundaryTemperature => _boundaryTemperature;

    internal double NucleusTemperature => _nucleusTemperature;

    internal double BoundaryThreshold => _boundaryThreshold;

    /// <summary>Opens the optional neural pitch-accent fallback model, or returns a disabled instance on failure.</summary>
    public static OnnxPitchAccentPredictor CreateOrDisabled(ILogger? logger = null, string? modelDirectory = null)
    {
        var resolvedDir = ResolveModelDirectory(modelDirectory);
        var modelPath = Path.Combine(resolvedDir, ModelFileName);
        var vocabPath = Path.Combine(resolvedDir, VocabFileName);
        var configPath = Path.Combine(resolvedDir, ConfigFileName);

        if (!File.Exists(modelPath) || !File.Exists(vocabPath) || !File.Exists(configPath))
        {
            logger?.LogInformation(
                "Neural pitch fallback disabled: optional assets are absent in '{0}' (expected {1}, {2}, {3}).",
                resolvedDir,
                ModelFileName,
                VocabFileName,
                ConfigFileName);
            return CreateDisabled(logger);
        }

        InferenceSession? session = null;
        try
        {
            var config = LoadAndValidateConfig(configPath);
            VerifySha256(modelPath, config.OnnxSha256, ModelFileName);
            VerifySha256(vocabPath, config.VocabSha256, VocabFileName);

            var encoder = OnnxPitchFeatureEncoder.LoadFromFile(vocabPath);
            var options = new SessionOptions
            {
                GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
                IntraOpNumThreads = 1,
                InterOpNumThreads = 1,
            };
            session = new InferenceSession(modelPath, options);

            logger?.LogInformation(
                "Neural pitch fallback enabled from '{0}' (T_b={1:F4}, T_n={2:F4}, phrase_th={3:F2}, comp_th={4:F2}, group_th={5:F2}).",
                resolvedDir,
                config.BoundaryTemperature,
                config.NucleusTemperature,
                config.PhraseConfidenceThreshold,
                config.CompoundConfidenceThreshold,
                config.GroupCompoundConfidenceThreshold);

            return new OnnxPitchAccentPredictor(
                session,
                encoder,
                logger,
                config.BoundaryTemperature,
                config.NucleusTemperature,
                config.BoundaryThreshold,
                (float)config.PhraseConfidenceThreshold,
                (float)config.CompoundConfidenceThreshold,
                (float)config.GroupCompoundConfidenceThreshold);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            session?.Dispose();
            logger?.LogWarning("Neural pitch fallback disabled: failed to load optional assets from '{0}' ({1}).", resolvedDir, ex.Message);
            return CreateDisabled(logger);
        }
    }

    public NeuralSentencePrediction? PredictSentence(IReadOnlyList<Token> tokens)
    {
        if (tokens is null || tokens.Count == 0 || !IsAvailable)
            return null;

        EncodedMoraSequence encoded;
        try
        {
            encoded = _encoder!.Encode(tokens);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogRuntimeFailureOnce(ex);
            return null;
        }

        if (encoded.SequenceLength == 0 || encoded.SequenceLength > MaxSentenceMorae)
            return null;

        var raw = RunRawLogits(encoded.FeatureIds, encoded.SequenceLength);
        if (raw is not var (boundaryLogits, nucleusLogits))
            return null;

        var (phrases, boundaryProbs) = OnnxPitchDecoder.DecodeSentence(
            boundaryLogits,
            nucleusLogits,
            encoded.PrevGaps,
            _boundaryTemperature,
            _nucleusTemperature,
            _boundaryThreshold);
        return new NeuralSentencePrediction(encoded.MoraTokenIndices, phrases, boundaryProbs);
    }

    public NeuralCompoundPrediction? PredictCompound(IReadOnlyList<Token> tokens)
    {
        if (tokens is null || tokens.Count < 2 || !IsAvailable)
            return null;

        EncodedMoraSequence encoded;
        try
        {
            encoded = _encoder!.Encode(tokens);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogRuntimeFailureOnce(ex);
            return null;
        }

        if (encoded.SequenceLength == 0 || encoded.SequenceLength > MaxCompoundMorae)
            return null;

        var raw = RunRawLogits(encoded.FeatureIds, encoded.SequenceLength);
        if (raw is not var (_, nucleusLogits))
            return null;

        return OnnxPitchDecoder.DecodeForcedSinglePhrase(nucleusLogits, _nucleusTemperature);
    }

    internal EncodedMoraSequence? EncodeTokens(IReadOnlyList<Token> tokens)
        => _encoder?.Encode(tokens);

    internal (float[] BoundaryLogits, float[] NucleusLogits)? RunRawLogits(long[] featureIds, int sequenceLength)
    {
        if (sequenceLength <= 0 || featureIds.Length != sequenceLength * OnnxPitchFeatureEncoder.FeatureCount)
            return null;

        lock (_gate)
        {
            if (_disposed || _session is null)
                return null;

            try
            {
                var tensor = new DenseTensor<long>(featureIds, [1, sequenceLength, OnnxPitchFeatureEncoder.FeatureCount]);
                var inputs = new List<NamedOnnxValue>(1) { NamedOnnxValue.CreateFromTensor("feature_ids", tensor) };
                using var results = _session.Run(inputs);

                float[]? boundary = null;
                float[]? nucleus = null;
                foreach (var result in results)
                {
                    if (string.Equals(result.Name, "boundary_logits", StringComparison.Ordinal))
                        boundary = result.AsTensor<float>().ToArray();
                    else if (string.Equals(result.Name, "nucleus_logits", StringComparison.Ordinal))
                        nucleus = result.AsTensor<float>().ToArray();
                }

                if (boundary is null || nucleus is null || boundary.Length != sequenceLength || nucleus.Length != sequenceLength)
                    return null;

                return (boundary, nucleus);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogRuntimeFailureOnce(ex);
                return null;
            }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            _session?.Dispose();
        }
    }

    private void LogRuntimeFailureOnce(Exception ex)
    {
        lock (_gate)
        {
            if (_runtimeFailureLogged)
                return;
            _runtimeFailureLogged = true;
        }
        _logger?.LogWarning("Neural pitch fallback inference failed: {0}", ex.Message);
    }

    private static OnnxPitchAccentPredictor CreateDisabled(ILogger? logger)
        => new(null, null, logger, 1.0, 1.0, 0.5, 1.0f, 1.0f, 1.0f);

    private static string ResolveModelDirectory(string? explicitDirectory)
    {
        if (!string.IsNullOrWhiteSpace(explicitDirectory))
            return Path.GetFullPath(explicitDirectory);

        var env = Environment.GetEnvironmentVariable(EnvironmentVariableName);
        if (!string.IsNullOrWhiteSpace(env))
            return Path.GetFullPath(env);

        return Path.Combine(AppContext.BaseDirectory, DefaultRelativeDirectory);
    }

    private sealed record ModelConfigPayload(
        string OnnxSha256,
        string VocabSha256,
        double BoundaryTemperature,
        double NucleusTemperature,
        double BoundaryThreshold,
        double PhraseConfidenceThreshold,
        double CompoundConfidenceThreshold,
        double GroupCompoundConfidenceThreshold);

    private static ModelConfigPayload LoadAndValidateConfig(string configPath)
    {
        using var stream = File.OpenRead(configPath);
        using var doc = JsonDocument.Parse(stream);
        var root = doc.RootElement;

        if (!root.TryGetProperty("schema_version", out var versionEl)
            || versionEl.GetInt32() != OnnxPitchFeatureEncoder.SchemaVersion)
        {
            throw new InvalidDataException($"Unsupported schema_version in '{ConfigFileName}'.");
        }

        var modelFile = root.GetProperty("model_file").GetString();
        var vocabFile = root.GetProperty("vocab_file").GetString();
        if (!string.Equals(modelFile, ModelFileName, StringComparison.Ordinal) || ContainsPathSeparator(modelFile))
            throw new InvalidDataException($"Invalid model_file '{modelFile}' in '{ConfigFileName}'.");
        if (!string.Equals(vocabFile, VocabFileName, StringComparison.Ordinal) || ContainsPathSeparator(vocabFile))
            throw new InvalidDataException($"Invalid vocab_file '{vocabFile}' in '{ConfigFileName}'.");

        var onnxSha = root.GetProperty("onnx_sha256").GetString();
        var vocabSha = root.GetProperty("vocab_sha256").GetString();
        if (string.IsNullOrWhiteSpace(onnxSha) || string.IsNullOrWhiteSpace(vocabSha))
            throw new InvalidDataException($"Missing SHA-256 digests in '{ConfigFileName}'.");

        var boundaryTemp = root.GetProperty("boundary_temperature").GetDouble();
        var nucleusTemp = root.GetProperty("nucleus_temperature").GetDouble();
        var boundaryThreshold = root.GetProperty("boundary_threshold").GetDouble();
        var phraseThreshold = root.GetProperty("phrase_confidence_threshold").GetDouble();
        var compoundThreshold = root.GetProperty("compound_confidence_threshold").GetDouble();
        var groupCompoundThreshold = root.TryGetProperty("group_compound_confidence_threshold", out var groupThresholdEl)
            ? groupThresholdEl.GetDouble()
            : Math.Min(compoundThreshold, DefaultLegacyGroupCompoundConfidenceThreshold);

        if (!double.IsFinite(boundaryTemp) || boundaryTemp <= 0.0)
            throw new InvalidDataException($"Invalid boundary_temperature: {boundaryTemp}.");
        if (!double.IsFinite(nucleusTemp) || nucleusTemp <= 0.0)
            throw new InvalidDataException($"Invalid nucleus_temperature: {nucleusTemp}.");
        if (!double.IsFinite(boundaryThreshold) || boundaryThreshold <= 0.0 || boundaryThreshold >= 1.0)
            throw new InvalidDataException($"Invalid boundary_threshold: {boundaryThreshold}.");
        if (!double.IsFinite(phraseThreshold) || phraseThreshold <= 0.0 || phraseThreshold > 1.0)
            throw new InvalidDataException($"Invalid phrase_confidence_threshold: {phraseThreshold}.");
        if (!double.IsFinite(compoundThreshold) || compoundThreshold <= 0.0 || compoundThreshold > 1.0)
            throw new InvalidDataException($"Invalid compound_confidence_threshold: {compoundThreshold}.");
        if (!double.IsFinite(groupCompoundThreshold) || groupCompoundThreshold <= 0.0 || groupCompoundThreshold > 1.0)
            throw new InvalidDataException($"Invalid group_compound_confidence_threshold: {groupCompoundThreshold}.");

        return new ModelConfigPayload(
            onnxSha,
            vocabSha,
            boundaryTemp,
            nucleusTemp,
            boundaryThreshold,
            phraseThreshold,
            compoundThreshold,
            groupCompoundThreshold);
    }

    private static bool ContainsPathSeparator(string? fileName)
        => string.IsNullOrEmpty(fileName)
            || fileName.IndexOfAny(['/', '\\', ':']) >= 0
            || fileName.Contains("..", StringComparison.Ordinal);

    private static void VerifySha256(string filePath, string expectedHex, string label)
    {
        using var stream = File.OpenRead(filePath);
        var actualHex = Convert.ToHexString(SHA256.HashData(stream));
        if (!string.Equals(actualHex, expectedHex, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                $"{label} SHA-256 mismatch (got {actualHex}, expected {expectedHex}).");
        }
    }
}
