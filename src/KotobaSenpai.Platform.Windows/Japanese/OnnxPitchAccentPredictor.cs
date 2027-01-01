using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using KotobaSenpai.Core.Assets;
using KotobaSenpai.Core.Logging;
using KotobaSenpai.Core.Tokenization;
using KotobaSenpai.Core.WordGrouping;
using KotobaSenpai.Platform.Windows.Assets;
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

    private sealed record LoadedModelState(
        InferenceSession Session,
        OnnxPitchFeatureEncoder Encoder,
        double BoundaryTemperature,
        double NucleusTemperature,
        double BoundaryThreshold,
        float PhraseConfidenceThreshold,
        float CompoundConfidenceThreshold,
        float GroupCompoundConfidenceThreshold,
        string ModelDirectory);

    private readonly ILogger? _logger;
    private readonly Func<string?> _directoryResolver;
    private readonly IAssetPackageManager? _packageManager;
    private readonly object _gate = new();
    private readonly object _reloadGate = new();
    private LoadedModelState? _state;
    private volatile bool _disposed;
    private bool _runtimeFailureLogged;

    private OnnxPitchAccentPredictor(
        LoadedModelState? initialState,
        ILogger? logger,
        Func<string?> directoryResolver,
        IAssetPackageManager? packageManager = null)
    {
        _state = initialState;
        _logger = logger;
        _directoryResolver = directoryResolver;
        _packageManager = packageManager;
        if (_packageManager is not null)
            _packageManager.PackageChanged += OnPackageChanged;
    }

    public bool IsAvailable => Volatile.Read(ref _state) is not null && !_disposed;

    public float PhraseConfidenceThreshold => Volatile.Read(ref _state)?.PhraseConfidenceThreshold ?? 1.0f;

    public float CompoundConfidenceThreshold => Volatile.Read(ref _state)?.CompoundConfidenceThreshold ?? 1.0f;

    public float GroupCompoundConfidenceThreshold => Volatile.Read(ref _state)?.GroupCompoundConfidenceThreshold ?? 1.0f;

    internal double BoundaryTemperature => Volatile.Read(ref _state)?.BoundaryTemperature ?? 1.0;

    internal double NucleusTemperature => Volatile.Read(ref _state)?.NucleusTemperature ?? 1.0;

    internal double BoundaryThreshold => Volatile.Read(ref _state)?.BoundaryThreshold ?? 0.5;

    internal string? LoadedModelDirectory => Volatile.Read(ref _state)?.ModelDirectory;

    /// <summary>Opens the optional neural pitch-accent fallback model, or returns a disabled instance on failure.</summary>
    public static OnnxPitchAccentPredictor CreateOrDisabled(ILogger? logger = null, string? modelDirectory = null)
        => CreateOrDisabled(logger, () => ResolveModelDirectory(modelDirectory), packageManager: null);

    /// <summary>Opens the optional neural pitch-accent fallback model using a dynamic directory resolver.</summary>
    public static OnnxPitchAccentPredictor CreateOrDisabled(
        ILogger? logger,
        Func<string?> modelDirectoryResolver,
        IAssetPackageManager? packageManager = null)
    {
        ArgumentNullException.ThrowIfNull(modelDirectoryResolver);
        var resolvedDir = modelDirectoryResolver();
        var initialState = TryLoadState(resolvedDir, logger);
        return new OnnxPitchAccentPredictor(initialState, logger, modelDirectoryResolver, packageManager);
    }

    /// <summary>Checks the store/resolver for a directory change and reloads the model session if needed.</summary>
    public void RefreshFromStore()
    {
        if (_disposed)
            return;

        var resolvedDir = _directoryResolver();
        var currentDir = Volatile.Read(ref _state)?.ModelDirectory;
        if (string.Equals(resolvedDir, currentDir, StringComparison.OrdinalIgnoreCase))
            return;

        Reload();
    }

    /// <summary>Reloads the ONNX session from the currently resolved directory, swapping atomically under lock.</summary>
    public void Reload()
    {
        lock (_reloadGate)
        {
            if (_disposed)
                return;

            var resolvedDir = _directoryResolver();
            var nextState = TryLoadState(resolvedDir, _logger);
            LoadedModelState? previous;
            lock (_gate)
            {
                if (_disposed)
                {
                    nextState?.Session.Dispose();
                    return;
                }
                previous = _state;
                _state = nextState;
                _runtimeFailureLogged = false;
            }
            previous?.Session.Dispose();
        }
    }

    private void OnPackageChanged(object? sender, string packageId)
    {
        if (string.Equals(packageId, AssetPackageIds.PitchAccentModel, StringComparison.Ordinal))
            RefreshFromStore();
    }

    private static LoadedModelState? TryLoadState(string? resolvedDir, ILogger? logger)
    {
        if (string.IsNullOrWhiteSpace(resolvedDir))
        {
            logger?.LogInformation("Neural pitch fallback disabled: model directory is unresolved.");
            return null;
        }

        var fullDir = Path.GetFullPath(resolvedDir);
        var modelPath = Path.Combine(fullDir, ModelFileName);
        var vocabPath = Path.Combine(fullDir, VocabFileName);
        var configPath = Path.Combine(fullDir, ConfigFileName);

        if (!File.Exists(modelPath) || !File.Exists(vocabPath) || !File.Exists(configPath))
        {
            logger?.LogInformation(
                "Neural pitch fallback disabled: optional assets are absent in '{0}' (expected {1}, {2}, {3}).",
                fullDir,
                ModelFileName,
                VocabFileName,
                ConfigFileName);
            return null;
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
                fullDir,
                config.BoundaryTemperature,
                config.NucleusTemperature,
                config.PhraseConfidenceThreshold,
                config.CompoundConfidenceThreshold,
                config.GroupCompoundConfidenceThreshold);

            return new LoadedModelState(
                session,
                encoder,
                config.BoundaryTemperature,
                config.NucleusTemperature,
                config.BoundaryThreshold,
                (float)config.PhraseConfidenceThreshold,
                (float)config.CompoundConfidenceThreshold,
                (float)config.GroupCompoundConfidenceThreshold,
                fullDir);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            session?.Dispose();
            logger?.LogWarning("Neural pitch fallback disabled: failed to load optional assets from '{0}' ({1}).", fullDir, ex.Message);
            return null;
        }
    }

    public NeuralSentencePrediction? PredictSentence(IReadOnlyList<Token> tokens)
    {
        if (tokens is null || tokens.Count == 0 || _disposed)
            return null;

        var result = RunEncodedInference(tokens, MaxSentenceMorae);
        if (result is not var (state, encoded, boundaryLogits, nucleusLogits))
            return null;

        var (phrases, boundaryProbs) = OnnxPitchDecoder.DecodeSentence(
            boundaryLogits,
            nucleusLogits,
            encoded.PrevGaps,
            state.BoundaryTemperature,
            state.NucleusTemperature,
            state.BoundaryThreshold);
        return new NeuralSentencePrediction(encoded.MoraTokenIndices, phrases, boundaryProbs);
    }

    public NeuralCompoundPrediction? PredictCompound(IReadOnlyList<Token> tokens)
    {
        if (tokens is null || tokens.Count < 2 || _disposed)
            return null;

        var result = RunEncodedInference(tokens, MaxCompoundMorae);
        if (result is not var (state, _, _, nucleusLogits))
            return null;

        return OnnxPitchDecoder.DecodeForcedSinglePhrase(nucleusLogits, state.NucleusTemperature);
    }

    private (LoadedModelState State, EncodedMoraSequence Encoded, float[] BoundaryLogits, float[] NucleusLogits)? RunEncodedInference(
        IReadOnlyList<Token> tokens,
        int maxMorae)
    {
        // Retry once if Reload() swaps _state between encoding and locking _gate, ensuring
        // encoder, session, and decoder parameters always belong to the exact same model version.
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var state = Volatile.Read(ref _state);
            if (state is null || _disposed)
                return null;

            EncodedMoraSequence encoded;
            try
            {
                encoded = state.Encoder.Encode(tokens);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogRuntimeFailureOnce(ex);
                return null;
            }

            if (encoded.SequenceLength == 0 || encoded.SequenceLength > maxMorae)
                return null;

            lock (_gate)
            {
                if (_disposed || _state is null)
                    return null;
                if (!ReferenceEquals(_state, state))
                    continue;

                var raw = RunRawLogitsLocked(state.Session, encoded.FeatureIds, encoded.SequenceLength);
                if (raw is not var (boundary, nucleus))
                    return null;
                return (state, encoded, boundary, nucleus);
            }
        }

        return null;
    }

    internal EncodedMoraSequence? EncodeTokens(IReadOnlyList<Token> tokens)
        => Volatile.Read(ref _state)?.Encoder.Encode(tokens);

    internal (float[] BoundaryLogits, float[] NucleusLogits)? RunRawLogits(long[] featureIds, int sequenceLength)
    {
        if (sequenceLength <= 0 || featureIds.Length != sequenceLength * OnnxPitchFeatureEncoder.FeatureCount)
            return null;

        lock (_gate)
        {
            if (_disposed || _state is null)
                return null;

            return RunRawLogitsLocked(_state.Session, featureIds, sequenceLength);
        }
    }

    private (float[] BoundaryLogits, float[] NucleusLogits)? RunRawLogitsLocked(
        InferenceSession session,
        long[] featureIds,
        int sequenceLength)
    {
        try
        {
            var tensor = new DenseTensor<long>(featureIds, [1, sequenceLength, OnnxPitchFeatureEncoder.FeatureCount]);
            var inputs = new List<NamedOnnxValue>(1) { NamedOnnxValue.CreateFromTensor("feature_ids", tensor) };
            using var results = session.Run(inputs);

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

    public void Dispose()
    {
        if (_packageManager is not null)
            _packageManager.PackageChanged -= OnPackageChanged;

        LoadedModelState? previous;
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            previous = _state;
            _state = null;
        }
        previous?.Session.Dispose();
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

    public static string ResolveModelDirectory(string? explicitDirectory, IAssetPackageStore? store)
        => AssetPathResolution.ResolveDirectory(
            explicitDirectory,
            EnvironmentVariableName,
            store,
            AssetPackageIds.PitchAccentModel,
            HasRequiredModelFiles,
            Path.Combine(AppContext.BaseDirectory, DefaultRelativeDirectory))
            ?? Path.Combine(AppContext.BaseDirectory, DefaultRelativeDirectory);

    internal static bool HasRequiredModelFiles(string directory)
        => !string.IsNullOrWhiteSpace(directory)
            && File.Exists(Path.Combine(directory, ModelFileName))
            && File.Exists(Path.Combine(directory, VocabFileName))
            && File.Exists(Path.Combine(directory, ConfigFileName));

    private static string ResolveModelDirectory(string? explicitDirectory)
        => ResolveModelDirectory(explicitDirectory, store: null);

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
