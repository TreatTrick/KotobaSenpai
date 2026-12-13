using KotobaSenpai.Core.Logging;

namespace KotobaSenpai.Core.PhraseAnalysis;

/// <summary>
/// Resolves the local explanation glossary for the 23 canonical basic particles and auxiliaries in any explanation
/// language: built-in glossaries for Simplified Chinese and English, then the in-memory cache, then
/// <see cref="IParticleGlossaryStore"/> on disk. A language that is still unknown triggers at most one detached
/// background warmup per language through <see cref="IParticleGlossaryGenerator"/> and reports a miss for the current
/// request, so the first sentence keeps asking the provider for those words instead of blocking or silently falling back
/// to Chinese/English. Failures are silent (log only) and backed off until the cooldown expires or the LLM configuration
/// changes.
/// </summary>
public sealed class ParticleGlossaryService : IDisposable
{
    /// <summary>How long a failed warmup waits before it may be retried for the same configuration.</summary>
    internal static readonly TimeSpan FailureCooldown = TimeSpan.FromSeconds(60);

    private readonly IParticleGlossaryStore? _store;
    private readonly IParticleGlossaryGenerator? _generator;
    private readonly ILogger? _logger;
    private readonly Func<string?>? _configurationFingerprint;
    private readonly TimeProvider _clock;
    private readonly CancellationTokenSource _disposal = new();
    // Captured eagerly: reading .Token after Dispose() would throw ObjectDisposedException from a warmup still unwinding.
    private readonly CancellationToken _disposalToken;
    private readonly object _gate = new();
    private readonly Dictionary<string, IReadOnlyDictionary<(string Surface, string Pos1), BasicParticleEntry>> _cache =
        new(StringComparer.Ordinal);
    private readonly Dictionary<string, Task> _warmups = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (DateTimeOffset RetryAfter, string? Fingerprint)> _cooldowns =
        new(StringComparer.Ordinal);
    private bool _disposed;

    public ParticleGlossaryService(
        IParticleGlossaryStore? store = null,
        IParticleGlossaryGenerator? generator = null,
        ILogger? logger = null,
        Func<string?>? configurationFingerprint = null,
        TimeProvider? clock = null)
    {
        _store = store;
        _generator = generator;
        _logger = logger;
        _configurationFingerprint = configurationFingerprint;
        _clock = clock ?? TimeProvider.System;
        _disposalToken = _disposal.Token;
    }

    /// <summary>
    /// Returns the complete glossary for a language when it is already available, otherwise starts (or joins) one
    /// background warmup and returns <c>false</c>.
    /// </summary>
    public bool TryGetEntries(string? explanationLanguage,
        out IReadOnlyDictionary<(string Surface, string Pos1), BasicParticleEntry> entries)
        => TryGetEntries(explanationLanguage, _configurationFingerprint?.Invoke(), out entries);

    /// <summary>
    /// Returns the complete glossary for a language when it is already available, otherwise starts (or joins) one
    /// background warmup and returns <c>false</c>. <paramref name="configurationFingerprint"/> identifies the active
    /// provider configuration so a changed configuration clears the failure cooldown immediately.
    /// </summary>
    public bool TryGetEntries(string? explanationLanguage, string? configurationFingerprint,
        out IReadOnlyDictionary<(string Surface, string Pos1), BasicParticleEntry> entries)
    {
        entries = BasicParticleCatalog.Empty;
        if (string.IsNullOrWhiteSpace(explanationLanguage))
            return false;
        var language = explanationLanguage.Trim();

        if (BasicParticleCatalog.TryGetBuiltIn(language, out entries))
            return true;

        lock (_gate)
        {
            if (_cache.TryGetValue(language, out var cached))
            {
                entries = cached;
                return true;
            }
            // A warmup is already running for this language; never touch the disk or start a second request.
            if (_warmups.ContainsKey(language))
                return false;
        }

        if (TryLoadFromStore(language, out var loaded))
        {
            lock (_gate)
            {
                if (!_disposed)
                    _cache[language] = loaded;
            }
            entries = loaded;
            return true;
        }

        TryStartWarmup(language, configurationFingerprint);
        return false;
    }

    /// <summary>Exposes the in-flight warmup for a language so tests can await deterministic completion.</summary>
    internal Task? PendingWarmup(string? explanationLanguage)
    {
        if (string.IsNullOrWhiteSpace(explanationLanguage))
            return null;
        lock (_gate)
            return _warmups.GetValueOrDefault(explanationLanguage.Trim());
    }

    /// <summary>Returns whether a glossary for the language is already cached in memory or built in.</summary>
    internal bool IsCached(string? explanationLanguage)
    {
        if (string.IsNullOrWhiteSpace(explanationLanguage))
            return false;
        var language = explanationLanguage.Trim();
        if (BasicParticleCatalog.IsBuiltInLanguage(language))
            return true;
        lock (_gate)
            return _cache.ContainsKey(language);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
        }
        _disposal.Cancel();
        _disposal.Dispose();
    }

    private bool TryLoadFromStore(string language,
        out IReadOnlyDictionary<(string Surface, string Pos1), BasicParticleEntry> entries)
    {
        entries = BasicParticleCatalog.Empty;
        if (_store is null)
            return false;
        try
        {
            if (!_store.TryLoad(language, out var loaded)
                || BasicParticleCatalog.Validate(loaded) is not { } validated)
                return false;
            entries = validated;
            return true;
        }
        // The store port promises a clean miss instead of throwing; this guard keeps even a faulty adapter silent so a
        // glossary lookup can never interrupt reading.
        catch (Exception ex)
        {
            _logger?.LogWarning("Particle glossary could not be read for '{0}': {1}", language, ex.Message);
            return false;
        }
    }

    private void TryStartWarmup(string language, string? configurationFingerprint)
    {
        TaskCompletionSource completion;
        lock (_gate)
        {
            if (_disposed || _generator is null || _warmups.ContainsKey(language))
                return;
            // Another thread may have finished a warmup while this one was reading the store; never redo that work.
            if (_cache.ContainsKey(language))
                return;
            if (_cooldowns.TryGetValue(language, out var cooldown))
            {
                // A changed provider configuration is worth retrying immediately; otherwise respect the cooldown.
                if (string.Equals(cooldown.Fingerprint, configurationFingerprint, StringComparison.Ordinal)
                    && _clock.GetUtcNow() < cooldown.RetryAfter)
                    return;
                _cooldowns.Remove(language);
            }
            completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _warmups[language] = completion.Task;
        }
        _ = RunWarmupAsync(language, configurationFingerprint, completion);
    }

    private async Task RunWarmupAsync(string language, string? configurationFingerprint, TaskCompletionSource completion)
    {
        IReadOnlyDictionary<(string Surface, string Pos1), BasicParticleEntry>? validated = null;
        try
        {
            var generated = await _generator!.GenerateAsync(language, _disposalToken).ConfigureAwait(false);
            validated = BasicParticleCatalog.Validate(generated);
            if (validated is null && generated is not null)
                _logger?.LogWarning("Particle glossary for '{0}' was incomplete or invalid; ignoring it.", language);
        }
        catch (OperationCanceledException)
        {
            // Shutdown or a superseded warmup: stay silent and let a later recognition retry.
        }
        catch (Exception ex)
        {
            _logger?.LogWarning("Particle glossary warmup failed for '{0}': {1}", language, ex.Message);
        }
        finally
        {
            var persist = false;
            lock (_gate)
            {
                _warmups.Remove(language);
                // Shutting down leaves neither a cache entry nor a cooldown behind for the next process.
                if (!_disposed && validated is not null)
                {
                    _cache[language] = validated;
                    _cooldowns.Remove(language);
                    persist = true;
                }
                else if (!_disposed)
                {
                    _cooldowns[language] = (_clock.GetUtcNow() + FailureCooldown, configurationFingerprint);
                }
            }
            if (persist)
                SaveQuietly(language, validated!);
            completion.TrySetResult();
        }
    }

    private void SaveQuietly(string language,
        IReadOnlyDictionary<(string Surface, string Pos1), BasicParticleEntry> entries)
    {
        if (_store is null)
            return;
        try
        {
            _store.Save(language, entries);
        }
        catch (Exception ex)
        {
            // The in-memory cache already serves this language; a failed write only costs a future warmup.
            _logger?.LogWarning("Particle glossary could not be saved for '{0}': {1}", language, ex.Message);
        }
    }
}
