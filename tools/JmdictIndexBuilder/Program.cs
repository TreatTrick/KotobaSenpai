using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using KotobaSenpai.Core.Dictionary;
using Microsoft.Data.Sqlite;

// Build tool: jmdict-simplified JSON/ZIP -> the SQLite dictionary index used by KotobaSenpai.
// Usage: JmdictIndexBuilder [jsonOrZipPath] [dbOut]
//        JmdictIndexBuilder --output <dbOut> [--source <jsonOrZipPath>]
//   When no source path is provided, downloads the pinned jmdict-simplified release archive and verifies SHA-256.
//   dbOut defaults to ./jmdict.db.
// Output schema matches JmdictSqliteRepository: the entries / kanji / reading tables.

const string PinnedReleaseTag = "3.6.2+20261221203755";
const string PinnedAssetName = "jmdict-eng-3.6.2+20261221203755.json.zip";
const string PinnedSourceUrl = "https://github.com/scriptin/jmdict-simplified/releases/download/3.6.2%2B20261221203755/jmdict-eng-3.6.2%2B20261221203755.json.zip";
const string PinnedArchiveSha256 = "7BFAB59B86B0CC4A7EE3A81A137A10ADDD60119046BA916EC1EB34CE55F2C842";

string? jsonPath = null;
string dbOut = "jmdict.db";
if (args is ["--output", var outputOnly])
{
    dbOut = outputOnly;
}
else if (args is ["--output", var outputFirst, "--source", var sourceSecond])
{
    dbOut = outputFirst;
    jsonPath = sourceSecond;
}
else if (args is ["--source", var sourceFirst, "--output", var outputSecond])
{
    jsonPath = sourceFirst;
    dbOut = outputSecond;
}
else if (args.Length > 0 && args[0].StartsWith("--", StringComparison.Ordinal))
{
    throw new ArgumentException("Usage: JmdictIndexBuilder --output <dbOut> [--source <jsonOrZipPath>] | [jsonOrZipPath] [dbOut]");
}
else
{
    if (args.Length > 0)
        jsonPath = args[0];
    if (args.Length > 1)
        dbOut = args[1];
}

using var doc = jsonPath is null
    ? await DownloadPinnedEnglishJsonAsync(PinnedSourceUrl, PinnedArchiveSha256, PinnedReleaseTag, PinnedAssetName)
    : await ReadSourceJsonAsync(jsonPath);
var root = doc.RootElement;
var words = root.TryGetProperty("words", out var w) ? w : root;

if (File.Exists(dbOut))
    File.Delete(dbOut);

using var conn = new SqliteConnection($"Data Source={dbOut}");
conn.Open();
CreateSchema(conn);

using var tx = conn.BeginTransaction();
var entryCmd = conn.CreateCommand();
entryCmd.CommandText = "INSERT INTO entries(id, headword, reading, readings, senses) VALUES (@id, @headword, @reading, @readings, @senses)";
var kanjiCmd = conn.CreateCommand();
kanjiCmd.CommandText = "INSERT INTO kanji(form, entry_id) VALUES (@form, @id)";
var readingCmd = conn.CreateCommand();
readingCmd.CommandText = "INSERT INTO reading(form, entry_id) VALUES (@form, @id)";

int id = 0;
foreach (var word in words.EnumerateArray())
{
    var kanjiList = TextList(word, "kanji").Distinct(StringComparer.Ordinal).ToList();
    var kanaList = ReadKanaList(word);
    var senses = ReadSenses(word);
    if ((kanjiList.Count == 0 && kanaList.Count == 0) || senses.Count == 0)
        continue;

    id++;
    var headword = kanjiList.FirstOrDefault() ?? kanaList[0].Text;
    var reading = kanaList.FirstOrDefault()?.Text ?? "";

    entryCmd.Parameters.Clear();
    entryCmd.Parameters.AddWithValue("@id", id);
    entryCmd.Parameters.AddWithValue("@headword", headword);
    entryCmd.Parameters.AddWithValue("@reading", reading);
    entryCmd.Parameters.AddWithValue("@readings", JsonSerializer.Serialize(kanaList));
    entryCmd.Parameters.AddWithValue("@senses", JsonSerializer.Serialize(senses));
    entryCmd.ExecuteNonQuery();

    foreach (var k in kanjiList)
    {
        kanjiCmd.Parameters.Clear();
        kanjiCmd.Parameters.AddWithValue("@form", k);
        kanjiCmd.Parameters.AddWithValue("@id", id);
        kanjiCmd.ExecuteNonQuery();
    }
    foreach (var kana in kanaList)
    {
        readingCmd.Parameters.Clear();
        readingCmd.Parameters.AddWithValue("@form", kana.Text);
        readingCmd.Parameters.AddWithValue("@id", id);
        readingCmd.ExecuteNonQuery();
    }
}
tx.Commit();

Console.WriteLine($"Built {dbOut}: {id} entries.");

static List<string> TextList(JsonElement word, string prop)
{
    if (!word.TryGetProperty(prop, out var arr) || arr.ValueKind != JsonValueKind.Array)
        return [];
    var list = new List<string>();
    foreach (var item in arr.EnumerateArray())
        if (item.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String && !string.IsNullOrEmpty(t.GetString()))
            list.Add(t.GetString()!);
    return list;
}

static List<StoredKanaReading> ReadKanaList(JsonElement word)
{
    if (!word.TryGetProperty("kana", out var arr) || arr.ValueKind != JsonValueKind.Array)
        return [];

    var result = new List<StoredKanaReading>();
    var indexByText = new Dictionary<string, int>(StringComparer.Ordinal);
    foreach (var item in arr.EnumerateArray())
    {
        if (!item.TryGetProperty("text", out var textElement) || textElement.ValueKind != JsonValueKind.String)
            continue;
        var text = textElement.GetString();
        if (string.IsNullOrEmpty(text))
            continue;

        var appliesToKanji = ReadAppliesToKanji(item);
        if (indexByText.TryGetValue(text, out var existingIndex))
        {
            var existing = result[existingIndex];
            result[existingIndex] = existing with
            {
                AppliesToKanji = MergeAppliesToKanji(existing.AppliesToKanji, appliesToKanji),
            };
            continue;
        }

        indexByText[text] = result.Count;
        result.Add(new StoredKanaReading(text, appliesToKanji));
    }

    return result;

    static IReadOnlyList<string>? ReadAppliesToKanji(JsonElement item)
    {
        if (!item.TryGetProperty("appliesToKanji", out var applies) || applies.ValueKind != JsonValueKind.Array)
            return null;

        var forms = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var element in applies.EnumerateArray())
        {
            if (element.ValueKind != JsonValueKind.String)
                continue;
            var form = element.GetString();
            if (string.Equals(form, "*", StringComparison.Ordinal))
                return null;
            if (!string.IsNullOrEmpty(form) && seen.Add(form))
                forms.Add(form);
        }

        return forms;
    }

    static IReadOnlyList<string>? MergeAppliesToKanji(
        IReadOnlyList<string>? first,
        IReadOnlyList<string>? second)
    {
        if (first is null || second is null)
            return null;

        var merged = new List<string>(first.Count + second.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var form in first)
            if (seen.Add(form))
                merged.Add(form);
        foreach (var form in second)
            if (seen.Add(form))
                merged.Add(form);
        return merged;
    }
}

static List<DictionarySense> ReadSenses(JsonElement word)
{
    if (!word.TryGetProperty("sense", out var senses) || senses.ValueKind != JsonValueKind.Array)
        return [];
    var result = new List<DictionarySense>();
    foreach (var s in senses.EnumerateArray())
    {
        var pos = StringList(s, "partOfSpeech");
        var glosses = GlossTexts(s);
        if (glosses.Count == 0)
            continue;
        result.Add(new DictionarySense(pos, glosses));
    }
    return result;

    static List<string> StringList(JsonElement sense, string prop)
    {
        if (!sense.TryGetProperty(prop, out var arr) || arr.ValueKind != JsonValueKind.Array)
            return [];
        var list = new List<string>();
        foreach (var item in arr.EnumerateArray())
            if (item.ValueKind == JsonValueKind.String)
                list.Add(item.GetString()!);
        return list;
    }

    // The gloss field in jmdict-simplified is "gloss" (singular), each element being a {"lang","text",...} object.
    static List<string> GlossTexts(JsonElement sense)
    {
        if (!sense.TryGetProperty("gloss", out var arr) || arr.ValueKind != JsonValueKind.Array)
            return [];
        var list = new List<string>();
        foreach (var g in arr.EnumerateArray())
            if (g.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String && !string.IsNullOrEmpty(t.GetString()))
                list.Add(t.GetString()!);
        return list;
    }
}

static void CreateSchema(SqliteConnection conn)
{
    using var cmd = conn.CreateCommand();
    cmd.CommandText = """
        CREATE TABLE entries (
            id INTEGER PRIMARY KEY,
            headword TEXT NOT NULL,
            reading TEXT,
            readings TEXT NOT NULL,
            senses TEXT NOT NULL
        );
        CREATE TABLE kanji (
            form TEXT NOT NULL,
            entry_id INTEGER NOT NULL
        );
        CREATE TABLE reading (
            form TEXT NOT NULL,
            entry_id INTEGER NOT NULL
        );
        CREATE INDEX idx_kanji_form ON kanji(form);
        CREATE INDEX idx_reading_form ON reading(form);
        CREATE INDEX idx_reading_entry_id ON reading(entry_id);
        """;
    cmd.ExecuteNonQuery();
}

static async Task<JsonDocument> ReadSourceJsonAsync(string path)
{
    if (string.Equals(Path.GetExtension(path), ".zip", StringComparison.OrdinalIgnoreCase))
    {
        using var zipStream = File.OpenRead(path);
        using var archive = new ZipArchive(zipStream, ZipArchiveMode.Read);
        var jsonEntry = archive.Entries.FirstOrDefault(entry => string.Equals(Path.GetExtension(entry.Name), ".json", StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException("The JMdict archive does not contain a JSON file.");
        using var jsonStream = jsonEntry.Open();
        return await JsonDocument.ParseAsync(jsonStream);
    }

    using var source = File.OpenRead(path);
    return await JsonDocument.ParseAsync(source);
}

static async Task<JsonDocument> DownloadPinnedEnglishJsonAsync(string url, string expectedSha256, string releaseTag, string assetName)
{
    using var client = new HttpClient();
    client.DefaultRequestHeaders.UserAgent.ParseAdd("KotobaSenpai-JmdictIndexBuilder");

    Console.WriteLine($"Downloading pinned JMdict {releaseTag} ({assetName})...");
    var bytes = await client.GetByteArrayAsync(url);
    var actualSha256 = Convert.ToHexString(SHA256.HashData(bytes));
    if (!string.Equals(actualSha256, expectedSha256, StringComparison.OrdinalIgnoreCase))
    {
        throw new InvalidDataException(
            $"Pinned JMdict archive SHA-256 mismatch for {releaseTag}/{assetName} (got {actualSha256}, expected {expectedSha256}).");
    }

    using var zipStream = new MemoryStream(bytes, writable: false);
    using var archive = new ZipArchive(zipStream, ZipArchiveMode.Read);
    var jsonEntry = archive.Entries.FirstOrDefault(entry => string.Equals(Path.GetExtension(entry.Name), ".json", StringComparison.OrdinalIgnoreCase))
        ?? throw new InvalidOperationException("The pinned English JMdict archive does not contain a JSON file.");
    using var jsonStream = jsonEntry.Open();
    return await JsonDocument.ParseAsync(jsonStream);
}

sealed record StoredKanaReading(
    [property: JsonPropertyName("text")] string Text,
    [property: JsonPropertyName("appliesToKanji")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyList<string>? AppliesToKanji = null);