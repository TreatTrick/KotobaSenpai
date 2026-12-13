namespace KotobaSenpai.Core.PhraseAnalysis;

/// <summary>
/// Port: generates all <see cref="BasicParticleCatalog.EntryCount"/> canonical particle/auxiliary explanations in one
/// target explanation language via the configured LLM provider. Implementations return <c>null</c> instead of throwing
/// when no key is configured or the provider fails, so a warmup can never interrupt reading.
/// </summary>
public interface IParticleGlossaryGenerator
{
    /// <summary>
    /// Returns explanations keyed by canonical <c>(Surface, Pos1)</c>, or <c>null</c> when the provider is unavailable,
    /// rejected the request, or returned an unusable payload.
    /// </summary>
    Task<IReadOnlyDictionary<(string Surface, string Pos1), BasicParticleEntry>?> GenerateAsync(
        string explanationLanguage,
        CancellationToken cancellationToken = default);
}
