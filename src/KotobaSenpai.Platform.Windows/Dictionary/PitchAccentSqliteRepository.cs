using System.Globalization;
using System.IO;
using KotobaSenpai.Core.Assets;
using KotobaSenpai.Core.WordGrouping;
using KotobaSenpai.Core.Japanese;
using KotobaSenpai.Core.Logging;
using KotobaSenpai.Platform.Windows.Assets;
using Microsoft.Data.Sqlite;

namespace KotobaSenpai.Platform.Windows.Dictionary;

public sealed class PitchAccentSqliteRepository : IPitchAccentDictionary
{
    private const int KeysPerChunk = 400;
    private readonly Func<string?> _databasePathResolver;
    private readonly ILogger? _logger;
    private string? _lastLoggedUnavailablePath;

    public PitchAccentSqliteRepository(string databasePath, ILogger? logger = null)
        : this(() => databasePath, logger)
    {
        ArgumentNullException.ThrowIfNull(databasePath);
    }

    public PitchAccentSqliteRepository(Func<string?> databasePathResolver, ILogger? logger = null)
    {
        _databasePathResolver = databasePathResolver ?? throw new ArgumentNullException(nameof(databasePathResolver));
        _logger = logger;
    }

    public static string ResolveDatabasePath(IAssetPackageStore? store)
        => AssetPathResolution.ResolvePackageFilePath(
            explicitFilePath: null,
            store: store,
            packageId: AssetPackageIds.PitchAccentDict,
            fileName: "pitch-accent.db",
            legacyFallbackFilePath: Path.Combine(AppContext.BaseDirectory, "pitch-accent.db"))
            ?? Path.Combine(AppContext.BaseDirectory, "pitch-accent.db");

    public IReadOnlyDictionary<(string Surface, string Reading), IReadOnlyList<int>> FindByKeys(
        IReadOnlyCollection<(string Surface, string Reading)> keys)
    {
        var matches = new Dictionary<(string Surface, string Reading), IReadOnlyList<int>>();
        if (keys.Count == 0)
            return matches;
        var databasePath = _databasePathResolver();
        if (string.IsNullOrWhiteSpace(databasePath) || !File.Exists(databasePath))
        {
            Warn(databasePath, "Pitch accent index is missing at {0}.");
            return matches;
        }

        try
        {
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = databasePath,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false,
            }.ToString());
            connection.Open();
            foreach (var chunk in keys.Distinct().Chunk(KeysPerChunk))
            {
                using var command = connection.CreateCommand();
                var rows = new string[chunk.Length];
                for (var index = 0; index < chunk.Length; index++)
                {
                    var surface = $"$s{index}";
                    var reading = $"$r{index}";
                    rows[index] = $"({surface}, {reading})";
                    command.Parameters.AddWithValue(surface, chunk[index].Surface);
                    command.Parameters.AddWithValue(reading, chunk[index].Reading);
                }
                command.CommandText = $"""
                    WITH requested(surface, reading) AS (VALUES {string.Join(", ", rows)})
                    SELECT e.surface, e.reading, e.positions
                    FROM requested r JOIN entries e ON e.surface = r.surface AND e.reading = r.reading
                    """;
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    var key = (reader.GetString(0), reader.GetString(1));
                    var moraCount = PitchAccent.SplitMorae(key.Item2).Count;
                    var positions = reader.GetString(2).Split(',')
                        .Select(raw => int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var position) ? position : -1)
                        .Where(position => position >= 0 && position <= moraCount)
                        .Distinct().ToArray();
                    if (positions.Length > 0)
                        matches.Add(key, positions);
                }
            }
            Interlocked.Exchange(ref _lastLoggedUnavailablePath, null);
        }
        catch (SqliteException exception)
        {
            Warn(databasePath, "Pitch accent index query failed at {0}.", exception);
            matches.Clear();
        }
        return matches;
    }

    private void Warn(string? databasePath, string message, Exception? exception = null)
    {
        var key = databasePath ?? string.Empty;
        var previous = Interlocked.Exchange(ref _lastLoggedUnavailablePath, key);
        if (_logger is not null && !string.Equals(previous, key, StringComparison.OrdinalIgnoreCase))
            _logger.Log(LogLevel.Warning, exception, message, string.IsNullOrEmpty(key) ? "(unresolved)" : key);
    }
}
