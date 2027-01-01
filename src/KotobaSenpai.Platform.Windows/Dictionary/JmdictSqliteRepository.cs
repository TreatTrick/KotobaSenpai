using KotobaSenpai.Core.Assets;
using KotobaSenpai.Core.Logging;
using KotobaSenpai.Core.Dictionary;
using KotobaSenpai.Platform.Windows.Assets;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;

namespace KotobaSenpai.Platform.Windows.Dictionary;

/// <summary>
/// SQLite implementation of JMdict: opens the bundled .db and queries entries by written form (kanji table) or hiragana
/// reading (reading table). Each lookup opens a connection on demand (low-frequency, single items); data stays on disk
/// and is not kept in memory. Missing data or a failed query returns empty rather than crashing.
/// </summary>
public sealed class JmdictSqliteRepository : IJmdictRepository
{
    private const int BatchParameterChunkSize = 400;
    private readonly Func<string?> _dbPathResolver;
    private readonly ILogger? _logger;
    private string? _lastLoggedMissingPath;

    public JmdictSqliteRepository(string dbPath, ILogger? logger = null)
        : this(() => dbPath ?? throw new ArgumentNullException(nameof(dbPath)), logger)
    {
        ArgumentNullException.ThrowIfNull(dbPath);
    }

    public JmdictSqliteRepository(Func<string?> dbPathResolver, ILogger? logger = null)
    {
        _dbPathResolver = dbPathResolver ?? throw new ArgumentNullException(nameof(dbPathResolver));
        _logger = logger;
    }

    public static string ResolveDatabasePath(IAssetPackageStore? store)
        => AssetPathResolution.ResolvePackageFilePath(
            explicitFilePath: null,
            store: store,
            packageId: AssetPackageIds.Jmdict,
            fileName: "jmdict.db",
            legacyFallbackFilePath: Path.Combine(AppContext.BaseDirectory, "jmdict.db"))
            ?? Path.Combine(AppContext.BaseDirectory, "jmdict.db");

    public IReadOnlyList<DictionaryEntry> FindByKanji(string kanji) => Query("kanji", kanji);

    public IReadOnlyList<DictionaryEntry> FindByKana(string kana) => Query("reading", kana);

    public IReadOnlyDictionary<string, IReadOnlyList<DictionaryEntry>> FindByForms(
        IReadOnlyCollection<string> forms)
    {
        ArgumentNullException.ThrowIfNull(forms);
        var requested = forms
            .Where(form => !string.IsNullOrEmpty(form))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (requested.Length == 0 || !TryResolveExistingIndex(out var dbPath))
            return new Dictionary<string, IReadOnlyList<DictionaryEntry>>(StringComparer.Ordinal);

        try
        {
            using var connection = new SqliteConnection($"Data Source={dbPath};Pooling=False");
            connection.Open();
            var hasReadingsColumn = HasReadingsColumn(connection);
            var buckets = new Dictionary<string, List<DictionaryEntry>>(StringComparer.Ordinal);

            foreach (var chunk in requested.Chunk(BatchParameterChunkSize))
            {
                using var command = connection.CreateCommand();
                var parameters = new List<string>(chunk.Length);
                for (int i = 0; i < chunk.Length; i++)
                {
                    var name = $"@p{i}";
                    parameters.Add(name);
                    command.Parameters.AddWithValue(name, chunk[i]);
                }

                var inClause = string.Join(", ", parameters);
                var readingsSelect = hasReadingsColumn ? "e.readings" : "NULL";
                command.CommandText = $"""
                    SELECT f.form, f.matched_kanji, f.matched_kana, e.id, e.headword, e.reading, {readingsSelect}, e.senses
                    FROM (
                        SELECT form, entry_id, MAX(is_kanji) AS matched_kanji, MAX(is_kana) AS matched_kana
                        FROM (
                            SELECT form, entry_id, 1 AS is_kanji, 0 AS is_kana FROM kanji WHERE form IN ({inClause})
                            UNION ALL
                            SELECT form, entry_id, 0 AS is_kanji, 1 AS is_kana FROM reading WHERE form IN ({inClause})
                        )
                        GROUP BY form, entry_id
                    ) f
                    JOIN entries e ON e.id = f.entry_id
                    """;

                var rows = new List<BatchMatchRow>();
                using (var reader = command.ExecuteReader())
                {
                    while (reader.Read())
                    {
                        var readingsJson = reader.IsDBNull(6) ? null : reader.GetString(6);
                        rows.Add(new BatchMatchRow(
                            reader.GetString(0),
                            reader.GetInt64(1) != 0,
                            reader.GetInt64(2) != 0,
                            reader.GetInt64(3),
                            reader.GetString(4),
                            reader.IsDBNull(5) ? string.Empty : reader.GetString(5),
                            readingsJson,
                            reader.GetString(7)));
                    }
                }

                var legacyReadings = hasReadingsColumn
                    ? null
                    : LoadLegacyReadings(connection, rows.Select(row => row.EntryId).Distinct().ToArray());

                foreach (var row in rows)
                {
                    var stored = hasReadingsColumn
                        ? ParseStoredReadings(row.ReadingsJson, row.FallbackReading)
                        : GetLegacyStoredReadings(legacyReadings!, row.EntryId, row.FallbackReading);
                    var (primaryReading, allReadings) = ResolveForBatchMatch(
                        row.Form, row.MatchedKanji, row.MatchedKana, row.FallbackReading, stored);
                    var senses = JsonSerializer.Deserialize<DictionarySense[]>(row.SensesJson) ?? [];
                    var entry = new DictionaryEntry(row.Headword, primaryReading, senses, allReadings);
                    if (!buckets.TryGetValue(row.Form, out var entries))
                    {
                        entries = [];
                        buckets[row.Form] = entries;
                    }
                    entries.Add(entry);
                }
            }

            return buckets.ToDictionary(
                pair => pair.Key,
                pair => (IReadOnlyList<DictionaryEntry>)pair.Value.ToArray(),
                StringComparer.Ordinal);
        }
        catch (SqliteException)
        {
            return new Dictionary<string, IReadOnlyList<DictionaryEntry>>(StringComparer.Ordinal);
        }
    }

    private bool TryResolveExistingIndex(out string dbPath)
    {
        var resolved = _dbPathResolver();
        if (!string.IsNullOrWhiteSpace(resolved) && File.Exists(resolved))
        {
            dbPath = resolved;
            Interlocked.Exchange(ref _lastLoggedMissingPath, null);
            return true;
        }

        var missingKey = resolved ?? string.Empty;
        var previous = Interlocked.Exchange(ref _lastLoggedMissingPath, missingKey);
        if (_logger is not null && !string.Equals(previous, missingKey, StringComparison.OrdinalIgnoreCase))
        {
            _logger.LogWarning(
                "JMdict index is missing at {0}. Dictionary lookups will return no results until it is available.",
                string.IsNullOrEmpty(missingKey) ? "(unresolved)" : missingKey);
        }

        dbPath = string.Empty;
        return false;
    }

    private IReadOnlyList<DictionaryEntry> Query(string table, string form)
    {
        if (string.IsNullOrEmpty(form) || !TryResolveExistingIndex(out var dbPath))
            return Array.Empty<DictionaryEntry>();

        try
        {
            // Pooling=False: open/close per query, avoiding long-held handles on the .db file.
            using var connection = new SqliteConnection($"Data Source={dbPath};Pooling=False");
            connection.Open();
            var hasReadingsColumn = HasReadingsColumn(connection);
            var readingsSelect = hasReadingsColumn ? "e.readings" : "NULL";
            using var command = connection.CreateCommand();
            // table comes only from the internal constants "kanji"/"reading", not user input.
            command.CommandText = $"""
                SELECT e.id, e.headword, e.reading, {readingsSelect}, e.senses
                FROM entries e
                JOIN {table} t ON t.entry_id = e.id
                WHERE t.form = @form
                """;
            command.Parameters.AddWithValue("@form", form);

            var rows = new List<SingleMatchRow>();
            var seenIds = new HashSet<long>();
            using (var reader = command.ExecuteReader())
            {
                while (reader.Read())
                {
                    var entryId = reader.GetInt64(0);
                    if (!seenIds.Add(entryId))
                        continue;

                    var readingsJson = reader.IsDBNull(3) ? null : reader.GetString(3);
                    rows.Add(new SingleMatchRow(
                        entryId,
                        reader.GetString(1),
                        reader.IsDBNull(2) ? string.Empty : reader.GetString(2),
                        readingsJson,
                        reader.GetString(4)));
                }
            }

            if (rows.Count == 0)
                return Array.Empty<DictionaryEntry>();

            var legacyReadings = hasReadingsColumn
                ? null
                : LoadLegacyReadings(connection, rows.Select(row => row.EntryId).ToArray());

            var isKanjiQuery = string.Equals(table, "kanji", StringComparison.Ordinal);
            var result = new List<DictionaryEntry>(rows.Count);
            foreach (var row in rows)
            {
                var stored = hasReadingsColumn
                    ? ParseStoredReadings(row.ReadingsJson, row.FallbackReading)
                    : GetLegacyStoredReadings(legacyReadings!, row.EntryId, row.FallbackReading);
                var (primaryReading, allReadings) = isKanjiQuery
                    ? ResolveForKanji(form, row.FallbackReading, stored)
                    : ResolveForKana(form, row.FallbackReading, stored);
                var senses = JsonSerializer.Deserialize<DictionarySense[]>(row.SensesJson) ?? [];
                result.Add(new DictionaryEntry(row.Headword, primaryReading, senses, allReadings));
            }
            return result;
        }
        catch (SqliteException)
        {
            return Array.Empty<DictionaryEntry>();
        }
    }

    private static bool HasReadingsColumn(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA table_info(entries)";
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (string.Equals(reader.GetString(1), "readings", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static Dictionary<long, List<StoredKanaReading>> LoadLegacyReadings(
        SqliteConnection connection,
        IReadOnlyCollection<long> entryIds)
    {
        var result = new Dictionary<long, List<StoredKanaReading>>();
        if (entryIds.Count == 0)
            return result;

        foreach (var chunk in entryIds.Chunk(BatchParameterChunkSize))
        {
            using var command = connection.CreateCommand();
            var parameters = new List<string>(chunk.Length);
            for (var i = 0; i < chunk.Length; i++)
            {
                var name = $"@id{i}";
                parameters.Add(name);
                command.Parameters.AddWithValue(name, chunk[i]);
            }

            command.CommandText = $"""
                SELECT entry_id, form
                FROM reading
                WHERE entry_id IN ({string.Join(", ", parameters)})
                ORDER BY rowid
                """;
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var entryId = reader.GetInt64(0);
                var reading = reader.GetString(1);
                if (string.IsNullOrEmpty(reading))
                    continue;
                if (!result.TryGetValue(entryId, out var list))
                {
                    list = [];
                    result[entryId] = list;
                }
                list.Add(new StoredKanaReading(reading));
            }
        }

        return result;
    }

    private static IReadOnlyList<StoredKanaReading> GetLegacyStoredReadings(
        IReadOnlyDictionary<long, List<StoredKanaReading>> legacyReadings,
        long entryId,
        string fallbackReading)
    {
        if (legacyReadings.TryGetValue(entryId, out var list) && list.Count > 0)
            return list;
        return string.IsNullOrEmpty(fallbackReading) ? [] : [new StoredKanaReading(fallbackReading)];
    }

    private static IReadOnlyList<StoredKanaReading> ParseStoredReadings(string? readingsJson, string fallbackReading)
    {
        if (!string.IsNullOrWhiteSpace(readingsJson))
        {
            try
            {
                var parsed = JsonSerializer.Deserialize<StoredKanaReading[]>(readingsJson);
                if (parsed is { Length: > 0 })
                    return parsed;
            }
            catch (JsonException)
            {
            }
        }

        return string.IsNullOrEmpty(fallbackReading) ? [] : [new StoredKanaReading(fallbackReading)];
    }

    private static (string Primary, IReadOnlyList<string> Readings) ResolveForBatchMatch(
        string form,
        bool matchedKanji,
        bool matchedKana,
        string fallbackReading,
        IReadOnlyList<StoredKanaReading> stored)
    {
        if (matchedKanji && !matchedKana)
            return ResolveForKanji(form, fallbackReading, stored);
        if (matchedKana && !matchedKanji)
            return ResolveForKana(form, fallbackReading, stored);

        var (primary, applicable) = ResolveForKanji(form, fallbackReading, stored);
        if (applicable.Contains(form, StringComparer.Ordinal))
            return (form, Promote(form, applicable));
        return (primary, applicable);
    }

    private static (string Primary, IReadOnlyList<string> Readings) ResolveForKanji(
        string kanjiForm,
        string fallbackReading,
        IReadOnlyList<StoredKanaReading> stored)
    {
        var applicable = ExtractDistinctReadings(
            stored.Where(item => item.AppliesToKanji is null
                || item.AppliesToKanji.Contains(kanjiForm, StringComparer.Ordinal)));

        if (applicable.Count == 0)
            applicable = ExtractDistinctReadings(stored);
        if (applicable.Count == 0 && !string.IsNullOrEmpty(fallbackReading))
            applicable = [fallbackReading];

        return (applicable.Count > 0 ? applicable[0] : fallbackReading, applicable);
    }

    private static (string Primary, IReadOnlyList<string> Readings) ResolveForKana(
        string matchedKana,
        string fallbackReading,
        IReadOnlyList<StoredKanaReading> stored)
    {
        var all = ExtractDistinctReadings(stored);
        if (all.Count == 0 && !string.IsNullOrEmpty(fallbackReading))
            all = [fallbackReading];

        return (matchedKana, Promote(matchedKana, all));
    }

    private static List<string> ExtractDistinctReadings(IEnumerable<StoredKanaReading> items)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in items)
        {
            if (!string.IsNullOrEmpty(item.Text) && seen.Add(item.Text))
                result.Add(item.Text);
        }
        return result;
    }

    private static IReadOnlyList<string> Promote(string primary, IReadOnlyList<string> readings)
    {
        var result = new List<string>(readings.Count + 1);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        if (!string.IsNullOrEmpty(primary) && seen.Add(primary))
            result.Add(primary);
        foreach (var reading in readings)
        {
            if (!string.IsNullOrEmpty(reading) && seen.Add(reading))
                result.Add(reading);
        }
        return result;
    }

    private sealed record StoredKanaReading(
        [property: JsonPropertyName("text")] string Text,
        [property: JsonPropertyName("appliesToKanji")] IReadOnlyList<string>? AppliesToKanji = null);

    private sealed record SingleMatchRow(
        long EntryId,
        string Headword,
        string FallbackReading,
        string? ReadingsJson,
        string SensesJson);

    private sealed record BatchMatchRow(
        string Form,
        bool MatchedKanji,
        bool MatchedKana,
        long EntryId,
        string Headword,
        string FallbackReading,
        string? ReadingsJson,
        string SensesJson);
}
