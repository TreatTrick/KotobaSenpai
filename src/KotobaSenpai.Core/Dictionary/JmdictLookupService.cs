using KotobaSenpai.Core.Japanese;

namespace KotobaSenpai.Core.Dictionary;

/// <summary>
/// Performs batched dictionary lookups by candidate forms via <see cref="LookupForms"/>, checking each form
/// directly and falling back to its hiragana-normalized representation. Returns matching entries keyed by the
/// original requested form.
/// </summary>
public sealed class JmdictLookupService : IBatchDictionaryLookup
{
    private readonly IJmdictRepository _repository;

    public JmdictLookupService(IJmdictRepository repository)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
    }

    public IReadOnlyDictionary<string, IReadOnlyList<DictionaryEntry>> LookupForms(
        IReadOnlyCollection<string> forms)
    {
        ArgumentNullException.ThrowIfNull(forms);

        var requested = forms
            .Where(form => !string.IsNullOrEmpty(form))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (requested.Length == 0)
            return new Dictionary<string, IReadOnlyList<DictionaryEntry>>(StringComparer.Ordinal);

        var queryForms = requested
            .SelectMany(form => new[] { form, Kana.ToHiragana(form) })
            .Where(form => !string.IsNullOrEmpty(form))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var raw = _repository.FindByForms(queryForms);
        var result = new Dictionary<string, IReadOnlyList<DictionaryEntry>>(StringComparer.Ordinal);
        foreach (var form in requested)
        {
            if (raw.TryGetValue(form, out var entries) && entries.Count > 0)
            {
                result[form] = entries;
                continue;
            }

            var normalized = Kana.ToHiragana(form);
            if (raw.TryGetValue(normalized, out entries) && entries.Count > 0)
                result[form] = entries;
        }
        return result;
    }
}
