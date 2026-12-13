using System.Text;
using System.Text.Json;
using KotobaSenpai.Core.PhraseAnalysis;
using KotobaSenpai.Platform.Windows.Llm;

namespace KotobaSenpai.Platform.Windows.Tests;

public sealed class JsonFileParticleGlossaryStoreTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(), "kotoba-particle-glossary-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public void A_saved_glossary_survives_a_new_store_instance()
    {
        var entries = Complete("bonjour");
        new JsonFileParticleGlossaryStore(_directory).Save("Korean", entries);

        var reopened = new JsonFileParticleGlossaryStore(_directory);
        Assert.True(reopened.TryLoad("Korean", out var loaded));
        Assert.Equal(BasicParticleCatalog.EntryCount, loaded.Count);
        Assert.Equal("bonjour", loaded[("は", "助詞")].Meaning);
    }

    [Fact]
    public void The_file_name_is_a_lowercase_sha256_of_the_trimmed_language()
    {
        var store = new JsonFileParticleGlossaryStore(_directory);
        store.Save("  Français (formal)/v1  ", Complete("bonjour"));

        var files = Directory.GetFiles(_directory);
        var file = Assert.Single(files);
        var name = Path.GetFileNameWithoutExtension(file);
        Assert.Matches("^[0-9a-f]{64}$", name);
        Assert.Equal(JsonFileParticleGlossaryStore.FileNameFor("Français (formal)/v1"), Path.GetFileName(file));
        Assert.Empty(Directory.GetFiles(_directory, "*.tmp"));
    }

    [Fact]
    public void The_document_records_the_schema_and_catalog_version()
    {
        new JsonFileParticleGlossaryStore(_directory).Save("Korean", Complete("bonjour"));

        using var document = JsonDocument.Parse(File.ReadAllText(Directory.GetFiles(_directory).Single()));
        var root = document.RootElement;
        Assert.Equal(JsonFileParticleGlossaryStore.SchemaVersion, root.GetProperty("schemaVersion").GetInt32());
        Assert.Equal(BasicParticleCatalog.CatalogVersion, root.GetProperty("catalogVersion").GetString());
        Assert.Equal("Korean", root.GetProperty("language").GetString());
        Assert.Equal(BasicParticleCatalog.EntryCount, root.GetProperty("entries").GetArrayLength());
        var first = root.GetProperty("entries")[0];
        Assert.False(string.IsNullOrWhiteSpace(first.GetProperty("surface").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(first.GetProperty("pos1").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(first.GetProperty("pos").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(first.GetProperty("meaning").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(first.GetProperty("grammar").GetString()));
    }

    [Theory]
    [InlineData("not json at all")]
    [InlineData("{\"schemaVersion\":1,")]
    [InlineData("")]
    public void A_corrupt_file_is_a_clean_miss(string content)
    {
        var store = new JsonFileParticleGlossaryStore(_directory);
        Directory.CreateDirectory(_directory);
        File.WriteAllText(Path.Combine(_directory, JsonFileParticleGlossaryStore.FileNameFor("Korean")), content,
            Encoding.UTF8);

        Assert.False(store.TryLoad("Korean", out var entries));
        Assert.Empty(entries);

        // A fresh warmup can still persist over the corrupt file.
        store.Save("Korean", Complete("bonjour"));
        Assert.True(store.TryLoad("Korean", out _));
    }

    [Fact]
    public void A_version_mismatched_file_is_a_clean_miss()
    {
        var store = new JsonFileParticleGlossaryStore(_directory);
        WriteCompleteDocument("Korean", language: "Korean", catalogVersion: "v0");

        Assert.False(store.TryLoad("Korean", out _));
    }

    [Fact]
    public void An_incomplete_file_is_a_clean_miss()
    {
        var store = new JsonFileParticleGlossaryStore(_directory);
        Directory.CreateDirectory(_directory);
        var document = JsonSerializer.Serialize(new
        {
            schemaVersion = JsonFileParticleGlossaryStore.SchemaVersion,
            catalogVersion = BasicParticleCatalog.CatalogVersion,
            language = "Korean",
            entries = new[]
            {
                new { surface = "は", pos1 = "助詞", pos = "pos", meaning = "meaning", grammar = "grammar" },
            },
        });
        File.WriteAllText(Path.Combine(_directory, JsonFileParticleGlossaryStore.FileNameFor("Korean")), document,
            Encoding.UTF8);

        Assert.False(store.TryLoad("Korean", out _));
    }

    [Fact]
    public void A_file_for_another_language_is_a_clean_miss()
    {
        var store = new JsonFileParticleGlossaryStore(_directory);
        WriteCompleteDocument("Korean", language: "French", catalogVersion: BasicParticleCatalog.CatalogVersion);

        Assert.False(store.TryLoad("Korean", out _));
    }

    [Fact]
    public void An_unknown_language_is_a_miss_without_creating_the_directory()
    {
        var store = new JsonFileParticleGlossaryStore(_directory);

        Assert.False(store.TryLoad("Korean", out var entries));
        Assert.Empty(entries);
        Assert.False(Directory.Exists(_directory));
    }

    private static IReadOnlyDictionary<(string Surface, string Pos1), BasicParticleEntry> Complete(string meaning)
        => BasicParticleCatalog.Keys.ToDictionary(
            key => key,
            key => new BasicParticleEntry(key.Surface, key.Pos1, "pos", meaning, "grammar"));

    /// <summary>Writes a structurally complete document under the given language's file name.</summary>
    private void WriteCompleteDocument(string fileNameLanguage, string language, string catalogVersion)
    {
        Directory.CreateDirectory(_directory);
        var entries = BasicParticleCatalog.Keys
            .Select(key => new
            {
                surface = key.Surface,
                pos1 = key.Pos1,
                pos = "pos",
                meaning = "meaning",
                grammar = "grammar",
            })
            .ToArray();
        var document = JsonSerializer.Serialize(new
        {
            schemaVersion = JsonFileParticleGlossaryStore.SchemaVersion,
            catalogVersion,
            language,
            entries,
        });
        File.WriteAllText(
            Path.Combine(_directory, JsonFileParticleGlossaryStore.FileNameFor(fileNameLanguage)), document,
            Encoding.UTF8);
    }
}
