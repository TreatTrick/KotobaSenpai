using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using KotobaSenpai.Core.Dictionary;
using Microsoft.Data.Sqlite;

// Build tool: jmdict-simplified JSON → the SQLite dictionary index used by KotobaSenpai.
// Usage: JmdictIndexBuilder [jsonPath] [dbOut]
//        JmdictIndexBuilder --output <dbOut>
//   When jsonPath is omitted, downloads JMdict_e.json from the latest jmdict-simplified release.
//   dbOut defaults to ./jmdict.db.
// Output schema matches JmdictSqliteRepository: the entries / kanji / reading tables.

if (args is ["--output"])
    throw new ArgumentException("Specify a database path after --output.");

var downloadToPath = args is ["--output", _];
var jsonPath = args.Length > 0 && !downloadToPath ? args[0] : null;
var dbOut = args.Length > 1 ? args[1] : "jmdict.db";

using var doc = jsonPath is null
    ? await DownloadLatestEnglishJsonAsync()
    : await ReadJsonAsync(jsonPath);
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

static async Task<JsonDocument> ReadJsonAsync(string path)
{
    using var source = File.OpenRead(path);
    return await JsonDocument.ParseAsync(source);
}

static async Task<JsonDocument> DownloadLatestEnglishJsonAsync()
{
    using var client = new HttpClient();
    client.DefaultRequestHeaders.UserAgent.ParseAdd("KotobaSenpai-JmdictIndexBuilder");

    // Parse the latest release and take jmdict-eng-*.json.zip (release assets carry a version number, not a fixed name).
    using var release = JsonDocument.Parse(
        await client.GetStringAsync("https://api.github.com/repos/scriptin/jmdict-simplified/releases/latest"));
    string? url = null;
    foreach (var asset in release.RootElement.GetProperty("assets").EnumerateArray())
    {
        var name = asset.GetProperty("name").GetString();
        if (name is not null && name.StartsWith("jmdict-eng-") && name.EndsWith(".json.zip"))
        {
            url = asset.GetProperty("browser_download_url").GetString();
            break;
        }
    }
    if (url is null)
        throw new InvalidOperationException("No English JMdict asset found in latest release.");

    Console.WriteLine($"Downloading {url} ...");
    using var zipStream = await client.GetStreamAsync(url);
    using var archive = new ZipArchive(zipStream, ZipArchiveMode.Read);
    var jsonEntry = archive.Entries.FirstOrDefault(entry => Path.GetExtension(entry.Name) == ".json")
        ?? throw new InvalidOperationException("The English JMdict archive does not contain a JSON file.");
    using var jsonStream = jsonEntry.Open();
    return await JsonDocument.ParseAsync(jsonStream);
}

sealed record StoredKanaReading(
    [property: JsonPropertyName("text")] string Text,
    [property: JsonPropertyName("appliesToKanji")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyList<string>? AppliesToKanji = null);