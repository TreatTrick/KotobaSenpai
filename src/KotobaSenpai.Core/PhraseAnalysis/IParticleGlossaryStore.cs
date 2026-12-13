namespace KotobaSenpai.Core.PhraseAnalysis;

/// <summary>
/// Port: persists one complete custom-language glossary so it survives application restarts. Implementations own their
/// file format and must treat any unreadable, corrupt, incomplete, or version-mismatched content as a clean cache miss.
/// </summary>
public interface IParticleGlossaryStore
{
    /// <summary>Loads a persisted glossary for <paramref name="language"/>; returns <c>false</c> on any miss.</summary>
    bool TryLoad(string language,
        out IReadOnlyDictionary<(string Surface, string Pos1), BasicParticleEntry> entries);

    /// <summary>Persists a validated complete glossary for <paramref name="language"/>.</summary>
    void Save(string language,
        IReadOnlyDictionary<(string Surface, string Pos1), BasicParticleEntry> entries);
}
