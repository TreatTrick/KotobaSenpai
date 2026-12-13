using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using KotobaSenpai.Core.Logging;
using KotobaSenpai.Core.PhraseAnalysis;

namespace KotobaSenpai.Platform.Windows.Llm;

/// <summary>
/// File implementation of <see cref="IParticleGlossaryStore"/>: one versioned JSON document per explanation language under
/// <c>%LOCALAPPDATA%\KotobaSenpai\particle-glossary\</c>, named by the lowercase hex SHA-256 of the trimmed language so
/// any Unicode language name maps to a safe ASCII path. Writes go through a temporary file plus an atomic move so a crash
/// can never leave a half-written glossary. Corrupt, truncated, incomplete, or version-mismatched files are clean misses.
/// </summary>
public sealed class JsonFileParticleGlossaryStore : IParticleGlossaryStore
{
    /// <summary>The on-disk schema version; a mismatch invalidates the file.</summary>
    public const int SchemaVersion = 1;

    private static readonly JsonSerializerOptions SerializerOptions =
        new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private static readonly IReadOnlyDictionary<(string Surface, string Pos1), BasicParticleEntry> Empty =
        new Dictionary<(string Surface, string Pos1), BasicParticleEntry>();

    private readonly string _directory;
    private readonly ILogger? _logger;

    public JsonFileParticleGlossaryStore(string directory, ILogger? logger = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        _directory = directory;
        _logger = logger;
    }

    /// <summary>The per-user cache directory used by the application composition root.</summary>
    public static string DefaultDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "KotobaSenpai",
        "particle-glossary");

    /// <summary>Maps any language name to its safe file name.</summary>
    internal static string FileNameFor(string language)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(language.Trim()))).ToLowerInvariant() + ".json";

    public bool TryLoad(string language,
        out IReadOnlyDictionary<(string Surface, string Pos1), BasicParticleEntry> entries)
    {
        entries = Empty;
        if (string.IsNullOrWhiteSpace(language))
            return false;
        var trimmed = language.Trim();
        var path = Path.Combine(_directory, FileNameFor(trimmed));
        try
        {
            if (!File.Exists(path))
                return false;
            using var stream = File.OpenRead(path);
            var document = JsonSerializer.Deserialize<GlossaryDocument>(stream, SerializerOptions);
            if (document is null
                || document.SchemaVersion != SchemaVersion
                || !string.Equals(document.CatalogVersion, BasicParticleCatalog.CatalogVersion, StringComparison.Ordinal)
                || !string.Equals(document.Language?.Trim(), trimmed, StringComparison.Ordinal))
                return false;

            var loaded = new Dictionary<(string Surface, string Pos1), BasicParticleEntry>(
                BasicParticleCatalog.EntryCount);
            foreach (var entry in document.Entries ?? [])
            {
                if (entry?.Surface is null || entry.Pos1 is null
                    || entry.Pos is null || entry.Meaning is null || entry.Grammar is null)
                    return false;
                loaded[(entry.Surface, entry.Pos1)] =
                    new BasicParticleEntry(entry.Surface, entry.Pos1, entry.Pos, entry.Meaning, entry.Grammar);
            }
            // A partial file is as useless as a corrupt one; treat it as a miss so a fresh warmup can run.
            if (loaded.Count != BasicParticleCatalog.EntryCount
                || BasicParticleCatalog.Keys.Any(key => !loaded.ContainsKey(key)))
                return false;

            entries = loaded;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
            or NotSupportedException or ArgumentException)
        {
            _logger?.LogWarning("Particle glossary file could not be read: {0}", ex.Message);
            return false;
        }
    }

    public void Save(string language, IReadOnlyDictionary<(string Surface, string Pos1), BasicParticleEntry> entries)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(language);
        ArgumentNullException.ThrowIfNull(entries);
        var trimmed = language.Trim();
        Directory.CreateDirectory(_directory);
        var target = Path.Combine(_directory, FileNameFor(trimmed));
        var temporary = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var document = new GlossaryDocument(
            SchemaVersion,
            BasicParticleCatalog.CatalogVersion,
            trimmed,
            BasicParticleCatalog.Keys
                .Where(entries.ContainsKey)
                .Select(key => entries[key])
                .Select(entry => new GlossaryEntryDocument(
                    entry.Surface, entry.Pos1, entry.Pos, entry.Meaning, entry.Grammar))
                .ToArray());
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, document, SerializerOptions);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, target, overwrite: true);
        }
        catch
        {
            TryDelete(temporary);
            throw;
        }
    }

    private void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger?.LogWarning("Temporary particle glossary file could not be removed: {0}", ex.Message);
        }
    }

    /// <summary>The versioned on-disk document shape.</summary>
    private sealed record GlossaryDocument(
        int SchemaVersion,
        string CatalogVersion,
        string Language,
        IReadOnlyList<GlossaryEntryDocument>? Entries);

    /// <summary>One entry in the on-disk document.</summary>
    private sealed record GlossaryEntryDocument(
        string Surface,
        string Pos1,
        string Pos,
        string Meaning,
        string Grammar);
}
