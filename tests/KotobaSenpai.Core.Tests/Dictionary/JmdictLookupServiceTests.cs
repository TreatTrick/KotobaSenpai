using KotobaSenpai.Core.Dictionary;

namespace KotobaSenpai.Core.Tests.Dictionary;

public sealed class JmdictLookupServiceTests
{
    [Fact]
    public void Lookup_forms_returns_kanji_match_keyed_by_original_form()
    {
        var repo = new FakeRepo();
        repo.AddKanji("受ける", Entry("受ける", "うける", "to receive"));
        var service = new JmdictLookupService(repo);

        var result = service.LookupForms(["受ける"]);

        var entry = Assert.Single(result["受ける"]);
        Assert.Equal("受ける", entry.Headword);
    }

    [Fact]
    public void Lookup_forms_returns_empty_for_missing_or_blank_inputs()
    {
        var service = new JmdictLookupService(new FakeRepo());

        Assert.Empty(service.LookupForms(["存在しない"]));
        Assert.Empty(service.LookupForms([]));
        Assert.Empty(service.LookupForms([""]));
    }

    [Fact]
    public void Lookup_forms_preserves_multiple_senses()
    {
        var repo = new FakeRepo();
        repo.AddKanji("受ける", new DictionaryEntry("受ける", "うける",
            [new DictionarySense(["動詞"], ["to receive"]), new DictionarySense(["動詞"], ["to undergo"])]));
        var service = new JmdictLookupService(repo);

        var result = service.LookupForms(["受ける"]);

        var entry = Assert.Single(result["受ける"]);
        Assert.Equal(2, entry.Senses.Count);
        Assert.Equal("to receive", entry.Senses[0].Glosses[0]);
    }

    [Fact]
    public void Lookup_forms_uses_batch_query_and_maps_hiragana_fallback_to_original_key()
    {
        var repo = new FakeRepo { ThrowOnSingleLookup = true };
        repo.AddKana("でも", Entry("でも", "でも", "but"));
        var service = new JmdictLookupService(repo);

        var result = service.LookupForms(["デモ"]);

        var entry = Assert.Single(result["デモ"]);
        Assert.Equal("でも", entry.Headword);
    }

    private static DictionaryEntry Entry(string headword, string reading, string gloss)
        => new(headword, reading, [new DictionarySense(["動詞"], [gloss])]);

    private sealed class FakeRepo : IJmdictRepository
    {
        private readonly Dictionary<string, List<DictionaryEntry>> _kan = new();
        private readonly Dictionary<string, List<DictionaryEntry>> _kana = new();

        public bool ThrowOnSingleLookup { get; init; }

        public void AddKanji(string key, params DictionaryEntry[] entries) => _kan[key] = entries.ToList();
        public void AddKana(string key, params DictionaryEntry[] entries) => _kana[key] = entries.ToList();

        public IReadOnlyList<DictionaryEntry> FindByKanji(string kanji)
            => ThrowOnSingleLookup
                ? throw new InvalidOperationException("single-form lookup used")
                : _kan.TryGetValue(kanji, out var v) ? v : [];

        public IReadOnlyList<DictionaryEntry> FindByKana(string kana)
            => ThrowOnSingleLookup
                ? throw new InvalidOperationException("single-form lookup used")
                : _kana.TryGetValue(kana, out var v) ? v : [];

        public IReadOnlyDictionary<string, IReadOnlyList<DictionaryEntry>> FindByForms(
            IReadOnlyCollection<string> forms)
        {
            var result = new Dictionary<string, IReadOnlyList<DictionaryEntry>>(StringComparer.Ordinal);
            foreach (var form in forms.Distinct(StringComparer.Ordinal))
            {
                var entries = new List<DictionaryEntry>();
                if (_kan.TryGetValue(form, out var kanji))
                    entries.AddRange(kanji);
                if (_kana.TryGetValue(form, out var kana))
                    entries.AddRange(kana.Where(entry => !entries.Contains(entry)));
                if (entries.Count > 0)
                    result[form] = entries;
            }
            return result;
        }
    }
}
