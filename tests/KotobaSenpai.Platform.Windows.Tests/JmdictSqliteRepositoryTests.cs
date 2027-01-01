using System.Diagnostics;
using System.IO;
using KotobaSenpai.Platform.Windows.Dictionary;
using Microsoft.Data.Sqlite;
using KotobaSenpai.Core.Logging;

namespace KotobaSenpai.Platform.Windows.Tests;

public sealed class JmdictSqliteRepositoryTests
{
    [Fact]
    public void Finds_entry_by_kanji_and_reading()
    {
        var db = CreateDb();
        try
        {
            var repo = new JmdictSqliteRepository(db);

            var byKanji = repo.FindByKanji("受ける");
            var byKana = repo.FindByKana("うける");

            var entry = Assert.Single(byKanji);
            Assert.Single(byKana);
            Assert.Equal("受ける", entry.Headword);
            Assert.Equal("to receive", entry.Senses[0].Glosses[0]);
        }
        finally
        {
            File.Delete(db);
        }
    }

    [Fact]
    public void Missing_form_returns_empty()
    {
        var db = CreateDb();
        try
        {
            var repo = new JmdictSqliteRepository(db);
            Assert.Empty(repo.FindByKanji("存在しない"));
            Assert.Empty(repo.FindByKana("ぞんざい"));
        }
        finally
        {
            File.Delete(db);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Missing_db_returns_empty_and_logs_once(bool batchFirst)
    {
        var path = Path.Combine(Path.GetTempPath(), "nope-" + Guid.NewGuid().ToString("N") + ".db");
        var logger = new RecordingLogger();
        var repo = new JmdictSqliteRepository(path, logger);

        if (batchFirst)
            Assert.Empty(repo.FindByForms(["受ける"]));
        Assert.Empty(repo.FindByKanji("受ける"));
        Assert.Empty(repo.FindByKana("うける"));
        Assert.Empty(repo.FindByForms(["受ける"]));

        var warning = Assert.Single(logger.Warnings);
        Assert.Contains("JMdict index is missing", warning);
        Assert.Contains(path, warning);
    }

    [Fact]
    public void Finds_multiple_forms_in_one_batch_and_deduplicates_indexes()
    {
        var db = CreateDb();
        try
        {
            AddDuplicateReadingIndex(db);
            var repo = new JmdictSqliteRepository(db);

            var result = repo.FindByForms(["受ける", "うける", "存在しない"]);

            Assert.Equal(2, result.Count);
            Assert.Single(result["受ける"]);
            Assert.Single(result["うける"]);
            Assert.Equal("受ける", result["うける"][0].Headword);
            Assert.DoesNotContain("存在しない", result.Keys);
        }
        finally
        {
            File.Delete(db);
        }
    }

    [Fact]
    public void Batch_query_chunks_large_form_sets()
    {
        var db = CreateDb();
        try
        {
            var forms = Enumerable.Range(0, 405)
                .Select(i => $"不存在{i}")
                .Append("受ける")
                .ToArray();
            var repo = new JmdictSqliteRepository(db);

            var result = repo.FindByForms(forms);

            Assert.Single(result);
            Assert.Single(result["受ける"]);
        }
        finally
        {
            File.Delete(db);
        }
    }

    [Fact]
    public void Preserves_secondary_readings_appliesToKanji_and_promotes_matched_kana_in_new_schema()
    {
        var db = CreateMultiReadingDb(includeReadingsColumn: true);
        try
        {
            var repo = new JmdictSqliteRepository(db);

            var ashita = Assert.Single(repo.FindByKanji("明日"));
            Assert.Equal("あした", ashita.Reading);
            Assert.Equal(["あした", "あす", "みょうにち"], ashita.Readings);

            var asu = Assert.Single(repo.FindByKana("あす"));
            Assert.Equal("あす", asu.Reading);
            Assert.Equal(["あす", "あした", "みょうにち"], asu.Readings);

            var iiTenki = Assert.Single(repo.FindByKanji("いい天気"));
            Assert.Equal("いいてんき", iiTenki.Reading);
            Assert.Equal(["いいてんき"], iiTenki.Readings);

            var yoiTenki = Assert.Single(repo.FindByKanji("良い天気"));
            Assert.Equal("よいてんき", yoiTenki.Reading);
            Assert.Equal(["よいてんき", "いいてんき"], yoiTenki.Readings);

            var batch = repo.FindByForms(["明日", "あす", "いい天気", "良い天気"]);
            Assert.Equal("あした", batch["明日"][0].Reading);
            Assert.Equal(["あした", "あす", "みょうにち"], batch["明日"][0].Readings);
            Assert.Equal("あす", batch["あす"][0].Reading);
            Assert.Equal(["あす", "あした", "みょうにち"], batch["あす"][0].Readings);
            Assert.Equal("いいてんき", batch["いい天気"][0].Reading);
            Assert.Equal(["いいてんき"], batch["いい天気"][0].Readings);
            Assert.Equal(["よいてんき", "いいてんき"], batch["良い天気"][0].Readings);
        }
        finally
        {
            File.Delete(db);
        }
    }

    [Fact]
    public void Recovers_secondary_readings_from_reading_table_for_legacy_schema()
    {
        var db = CreateMultiReadingDb(includeReadingsColumn: false);
        try
        {
            var repo = new JmdictSqliteRepository(db);

            var ashita = Assert.Single(repo.FindByKanji("明日"));
            Assert.Equal("あした", ashita.Reading);
            Assert.Equal(["あした", "あす", "みょうにち"], ashita.Readings);

            var asu = Assert.Single(repo.FindByKana("あす"));
            Assert.Equal("あす", asu.Reading);
            Assert.Equal(["あす", "あした", "みょうにち"], asu.Readings);

            var batch = repo.FindByForms(["明日", "あす"]);
            Assert.Equal(["あした", "あす", "みょうにち"], batch["明日"][0].Readings);
            Assert.Equal("あす", batch["あす"][0].Reading);
            Assert.Equal(["あす", "あした", "みょうにち"], batch["あす"][0].Readings);
        }
        finally
        {
            File.Delete(db);
        }
    }

    [Fact]
    public void Builder_round_trips_multiple_readings_and_appliesToKanji_restrictions()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "jmdict-builder-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var jsonPath = Path.Combine(tempDir, "fixture.json");
            var dbPath = Path.Combine(tempDir, "out.db");
            File.WriteAllText(jsonPath, """
                {
                  "words": [
                    {
                      "kanji": [{ "text": "明日" }, { "text": "明日" }],
                      "kana": [
                        { "text": "あした", "appliesToKanji": ["*"] },
                        { "text": "あす", "appliesToKanji": ["*"] },
                        { "text": "みょうにち", "appliesToKanji": ["*"] }
                      ],
                      "sense": [{ "partOfSpeech": ["n"], "gloss": [{ "text": "tomorrow" }] }]
                    },
                    {
                      "kanji": [{ "text": "良い天気" }, { "text": "いい天気" }],
                      "kana": [
                        { "text": "よいてんき", "appliesToKanji": ["良い天気"] },
                        { "text": "いいてんき", "appliesToKanji": ["良い天気", "いい天気"] }
                      ],
                      "sense": [{ "partOfSpeech": ["exp"], "gloss": [{ "text": "good weather" }] }]
                    }
                  ]
                }
                """);

            var repoRoot = FindRepositoryRoot();
            var builderProj = Path.Combine(repoRoot, "tools", "JmdictIndexBuilder", "JmdictIndexBuilder.csproj");
            var startInfo = new ProcessStartInfo("dotnet")
            {
                WorkingDirectory = repoRoot,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            startInfo.ArgumentList.Add("run");
            startInfo.ArgumentList.Add("--project");
            startInfo.ArgumentList.Add(builderProj);
            startInfo.ArgumentList.Add("--configuration");
            startInfo.ArgumentList.Add("Release");
            startInfo.ArgumentList.Add("--");
            startInfo.ArgumentList.Add(jsonPath);
            startInfo.ArgumentList.Add(dbPath);

            using var process = Process.Start(startInfo)!;
            var stdout = process.StandardOutput.ReadToEnd();
            var stderr = process.StandardError.ReadToEnd();
            Assert.True(process.WaitForExit(120_000), $"JmdictIndexBuilder timed out.\n{stdout}\n{stderr}");
            Assert.True(process.ExitCode == 0, $"JmdictIndexBuilder failed with exit code {process.ExitCode}.\n{stdout}\n{stderr}");

            var repo = new JmdictSqliteRepository(dbPath);
            var ashita = Assert.Single(repo.FindByKanji("明日"));
            Assert.Equal(["あした", "あす", "みょうにち"], ashita.Readings);

            var asu = Assert.Single(repo.FindByKana("あす"));
            Assert.Equal("あす", asu.Reading);
            Assert.Equal(["あす", "あした", "みょうにち"], asu.Readings);

            var iiTenki = Assert.Single(repo.FindByKanji("いい天気"));
            Assert.Equal("いいてんき", iiTenki.Reading);
            Assert.Equal(["いいてんき"], iiTenki.Readings);

            var yoiTenki = Assert.Single(repo.FindByKanji("良い天気"));
            Assert.Equal(["よいてんき", "いいてんき"], yoiTenki.Readings);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    private static string FindRepositoryRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "KotobaSenpai.slnx")))
                return dir.FullName;
        }
        throw new InvalidOperationException("Repository root not found.");
    }

    private static string CreateMultiReadingDb(bool includeReadingsColumn)
    {
        var path = Path.Combine(Path.GetTempPath(), "jmdict-multi-test-" + Guid.NewGuid().ToString("N") + ".db");
        using var conn = new SqliteConnection($"Data Source={path};Pooling=False");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = includeReadingsColumn
            ? """
              CREATE TABLE entries (id INTEGER PRIMARY KEY, headword TEXT NOT NULL, reading TEXT, readings TEXT NOT NULL, senses TEXT NOT NULL);
              CREATE TABLE kanji (form TEXT NOT NULL, entry_id INTEGER NOT NULL);
              CREATE TABLE reading (form TEXT NOT NULL, entry_id INTEGER NOT NULL);
              CREATE INDEX idx_kanji_form ON kanji(form);
              CREATE INDEX idx_reading_form ON reading(form);
              CREATE INDEX idx_reading_entry_id ON reading(entry_id);
              INSERT INTO entries VALUES (1, '明日', 'あした', '[{"text":"あした"},{"text":"あす"},{"text":"みょうにち"}]', '[{"Pos":["名詞"],"Glosses":["tomorrow"]}]');
              INSERT INTO kanji VALUES ('明日', 1);
              INSERT INTO reading VALUES ('あした', 1);
              INSERT INTO reading VALUES ('あす', 1);
              INSERT INTO reading VALUES ('みょうにち', 1);
              INSERT INTO entries VALUES (2, '良い天気', 'よいてんき', '[{"text":"よいてんき","appliesToKanji":["良い天気"]},{"text":"いいてんき","appliesToKanji":["良い天気","いい天気"]}]', '[{"Pos":["表現"],"Glosses":["good weather"]}]');
              INSERT INTO kanji VALUES ('良い天気', 2);
              INSERT INTO kanji VALUES ('いい天気', 2);
              INSERT INTO reading VALUES ('よいてんき', 2);
              INSERT INTO reading VALUES ('いいてんき', 2);
              """
            : """
              CREATE TABLE entries (id INTEGER PRIMARY KEY, headword TEXT NOT NULL, reading TEXT, senses TEXT NOT NULL);
              CREATE TABLE kanji (form TEXT NOT NULL, entry_id INTEGER NOT NULL);
              CREATE TABLE reading (form TEXT NOT NULL, entry_id INTEGER NOT NULL);
              CREATE INDEX idx_kanji_form ON kanji(form);
              CREATE INDEX idx_reading_form ON reading(form);
              INSERT INTO entries VALUES (1, '明日', 'あした', '[{"Pos":["名詞"],"Glosses":["tomorrow"]}]');
              INSERT INTO kanji VALUES ('明日', 1);
              INSERT INTO reading VALUES ('あした', 1);
              INSERT INTO reading VALUES ('あす', 1);
              INSERT INTO reading VALUES ('みょうにち', 1);
              """;
        cmd.ExecuteNonQuery();
        return path;
    }

    /// <summary>Builds a temp database with the same schema as JmdictIndexBuilder (entries/kanji/reading + indexes).</summary>
    private static string CreateDb()
    {
        var path = Path.Combine(Path.GetTempPath(), "jmdict-test-" + Guid.NewGuid().ToString("N") + ".db");
        using var conn = new SqliteConnection($"Data Source={path};Pooling=False");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE entries (id INTEGER PRIMARY KEY, headword TEXT NOT NULL, reading TEXT, senses TEXT NOT NULL);
            CREATE TABLE kanji (form TEXT NOT NULL, entry_id INTEGER NOT NULL);
            CREATE TABLE reading (form TEXT NOT NULL, entry_id INTEGER NOT NULL);
            CREATE INDEX idx_kanji_form ON kanji(form);
            CREATE INDEX idx_reading_form ON reading(form);
            INSERT INTO entries VALUES (1, '受ける', 'うける', '[{"Pos":["動詞"],"Glosses":["to receive"]}]');
            INSERT INTO kanji VALUES ('受ける', 1);
            INSERT INTO reading VALUES ('うける', 1);
            """;
        cmd.ExecuteNonQuery();
        return path;
    }

    private sealed class RecordingLogger : ILogger
    {
        public List<string> Warnings { get; } = [];

        public void Log(LogLevel level, Exception? exception, string message, params object[] args)
        {
            if (level == LogLevel.Warning)
                Warnings.Add(string.Format(System.Globalization.CultureInfo.InvariantCulture, message, args));
        }
    }

    private static void AddDuplicateReadingIndex(string path)
    {
        using var conn = new SqliteConnection($"Data Source={path};Pooling=False");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "INSERT INTO reading VALUES ('受ける', 1)";
        cmd.ExecuteNonQuery();
    }
}
