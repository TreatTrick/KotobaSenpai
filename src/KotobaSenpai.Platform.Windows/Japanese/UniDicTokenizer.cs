using KotobaSenpai.Core.Tokenization;
using KotobaSenpai.Core.Errors;
using System.IO;
using System.Text.Json;
using KotobaSenpai.Core.Japanese;
using KotobaSenpai.Core.Localization;
using KotobaSenpai.Core.Logging;
using KotobaSenpai.Platform.Windows.Ocr;
using NMeCab;
using NMeCab.Specialized;

namespace KotobaSenpai.Platform.Windows.Japanese;

/// <summary>
/// Japanese tokenizer loading the UniDic unidic22 dictionary via LibNMeCab's <see cref="MeCabUniDic22Tagger"/>. The
/// dictionary directory is overridden with the <c>KOTOBA_UNIDIC_DIR</c> environment variable (development/testing);
/// otherwise it falls back to <c>%LocalAppData%/KotobaSenpai/UniDic/dicdir</c> (where first run installs the bundled archive). A
/// directory can be injected at compile time to support offline tests (avoiding parallel tests mutating a
/// process-level environment variable). Throws <see cref="WindowsPlatformException"/>
/// (<see cref="ErrorCodes.UniDicDictionaryMissing"/>) when the dictionary is missing; throws
/// <see cref="ErrorCodes.UniDicDictionaryInvalid"/> when present but with an invalid version/format/manifest.
/// </summary>
public sealed class UniDicTokenizer : ITokenizer, IWordPitchLookup, IDisposable
{
    private readonly ILogger _logger;
    private readonly string _dictionaryDirectory;
    private readonly bool _requireInstalledManifest;
    private readonly MeCabUniDic22Tagger _tagger;
    private readonly object _gate = new();
    private bool _disposed;

    /// <summary>
    /// When <paramref name="dictionaryDirectory"/> is empty, resolves via the <c>KOTOBA_UNIDIC_DIR</c> environment variable
    /// → default cache directory. Only the default cache directory requires an installed manifest (written by the
    /// installer); env-var/injected directories may lack the project manifest but must pass version/format validation.
    /// </summary>
    public UniDicTokenizer(ILogger logger, string? dictionaryDirectory = null)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _dictionaryDirectory = dictionaryDirectory ?? ResolveDictionaryDirectory();
        _requireInstalledManifest = dictionaryDirectory is null
            && string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("KOTOBA_UNIDIC_DIR"));
        _tagger = CreateTagger();
    }

    /// <inheritdoc />
    public IReadOnlyList<Token> Tokenize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return Array.Empty<Token>();

        // Parse and node projection run under the same sync guard, so concurrent calls on the singleton adapter don't pollute each other's results.
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            try
            {
                var nodes = _tagger.Parse(text).ToArray();
                var result = new List<Token>(nodes.Length);
                foreach (var node in nodes)
                {
                    if (node.Stat == MeCabNodeStat.Bos || node.Stat == MeCabNodeStat.Eos)
                        continue;
                    if (string.IsNullOrEmpty(node.Surface))
                        continue;

                    result.Add(new Token(
                        node.Surface,
                        node.Lemma,
                        node.OrthBase,
                        node.Kana,
                        node.KanaBase,
                        node.Pron,
                        new PartsOfSpeech(node.Pos1, node.Pos2, node.Pos3, node.Pos4),
                        node.CType,
                        node.CForm,
                        node.AType,
                        /* UTF-16 code-unit start: preserves leading spaces/newlines before the word, instead of summing prior surface lengths. */
                        node.BPos + (node.RLength - node.Length),
                        node.AConType,
                        node.AModType,
                        isUnknown: node.Stat == MeCabNodeStat.Unk));
                }
                return result;
            }
            catch (WindowsPlatformException)
            {
                throw; // Dictionary missing/invalid: rethrow per the existing error contract; the upper layer surfaces UniDicDictionaryMissing/Invalid.
            }
            catch (Exception ex)
            {
                // OCR text is untrusted input and may contain characters native MeCab parsing cannot handle (lone surrogates/control
                // chars, etc.), causing ParseToLattice to go out of bounds. Defensive: skip the line, don't let one bad line
                // tank the whole recognition pass.
                _logger.Log(LogLevel.Warning, ex, "UniDicTokenizer: MeCab failed to parse line ({0} chars; skipping line)", text.Length);
                _logger.Log(LogLevel.Trace, null, "UniDicTokenizer: skipped line text '{0}'", Truncate(text));
                return Array.Empty<Token>();
            }
        }
    }

    public IReadOnlyList<int> FindWordPitch(Token source, string reading)
    {
        var positions = new List<int>();
        foreach (var candidate in FindWordPitchCandidates(source, reading))
        {
            foreach (var position in candidate.Positions)
            {
                if (!positions.Contains(position))
                    positions.Add(position);
            }
        }
        return positions.AsReadOnly();
    }

    public IReadOnlyList<WordPitchCandidate> FindWordPitchCandidates(Token source, string reading)
    {
        ArgumentNullException.ThrowIfNull(source);
        var normalizedReading = Kana.ToHiragana(reading);
        if (normalizedReading.Length == 0)
            return [];

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var lattice = _tagger.ParseToLattice(source.Surface, new MeCabParam());
            var candidates = CollectWordPitchCandidates(lattice, source, normalizedReading, requireExactConjugationType: true);
            if (candidates.Count == 0
                && source.PartsOfSpeech.Pos1 is "動詞" or "形容詞" or "助動詞"
                && HasUniDicField(source.ConjugationForm))
            {
                // Allow cross-paradigm inflecting homographs (e.g. 行っ: 五段-カ行 vs 五段-ワア行) with the same Pos1 and CForm.
                candidates = CollectWordPitchCandidates(lattice, source, normalizedReading, requireExactConjugationType: false);
            }
            if (candidates.Count == 0
                && source.PartsOfSpeech.Pos1 == "接尾辞"
                && source.PartsOfSpeech.Pos2 == "名詞的")
            {
                // Allow overridden nominal suffixes (e.g. 子: シ -> こ, 人: ジン -> ひと, 日: ニチ -> ひ) to recover their 名詞 entry.
                candidates = CollectWordPitchCandidates(lattice, source, normalizedReading, requireExactConjugationType: false, requiredPos1: "名詞");
            }
            return candidates.AsReadOnly();
        }
    }

    private static List<WordPitchCandidate> CollectWordPitchCandidates(
        MeCabLattice<MeCabUniDic22Node> lattice,
        Token source,
        string normalizedReading,
        bool requireExactConjugationType,
        string? requiredPos1 = null)
    {
        var candidates = new List<WordPitchCandidate>();
        var targetPos1 = requiredPos1 ?? source.PartsOfSpeech.Pos1;
        var seen = new HashSet<(string Positions, string AType, string AConType, string AModType, string CType, string CForm)>();
        for (var node = lattice.BeginNodeList[0]; node is not null; node = node.BNext)
        {
            if (node.Stat != MeCabNodeStat.Nor || node.Surface != source.Surface
                || Kana.ToHiragana(node.Kana) != normalizedReading
                || node.Pos1 != targetPos1
                || (requireExactConjugationType && node.CType != source.ConjugationType)
                || node.CForm != source.ConjugationForm)
                continue;

            var aType = node.AType ?? string.Empty;
            var aConType = node.AConType ?? string.Empty;
            var aModType = node.AModType ?? string.Empty;
            var cType = node.CType ?? string.Empty;
            var cForm = node.CForm ?? string.Empty;

            var positions = new List<int>();
            foreach (var variant in aType.Split(','))
            {
                if (PitchAccent.ParsePosition(variant, normalizedReading) is { } position
                    && !positions.Contains(position))
                    positions.Add(position);
            }

            var hasMorphologicalField = HasUniDicField(aConType) || HasUniDicField(aModType);
            if (positions.Count == 0 && !hasMorphologicalField)
                continue;

            var key = (string.Join(',', positions), aType, aConType, aModType, cType, cForm);
            if (!seen.Add(key))
                continue;

            candidates.Add(new WordPitchCandidate(
                positions.AsReadOnly(),
                aType,
                aConType,
                aModType,
                cType,
                cForm,
                HasMorphologicalMetadata: true,
                PartsOfSpeech: new PartsOfSpeech(node.Pos1, node.Pos2, node.Pos3, node.Pos4)));
        }
        return candidates;
    }

    private static bool HasUniDicField(string? value)
        => !string.IsNullOrWhiteSpace(value) && value.Trim() != "*";

    /// <summary>Truncates log text so a whole block of OCR garbage isn't written to the log.</summary>
    private static string Truncate(string text) => text.Length <= 200 ? text : text[..200] + "…";

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _tagger.Dispose();
            _disposed = true;
        }
    }

    private MeCabUniDic22Tagger CreateTagger()
    {
        _logger.LogInformation("UniDicTokenizer: loading dictionary from '{0}'", _dictionaryDirectory);
        ValidateDictionary(_dictionaryDirectory, _requireInstalledManifest);
        try
        {
            var tagger = MeCabUniDic22Tagger.Create(_dictionaryDirectory);
            _logger.LogInformation("UniDicTokenizer: dictionary loaded from '{0}'", _dictionaryDirectory);
            return tagger;
        }
        catch (WindowsPlatformException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new WindowsPlatformException(
                ErrorCodes.UniDicDictionaryInvalid,
                $"Failed to load UniDic dictionary at '{_dictionaryDirectory}'.",
                ex);
        }
    }

    public static void ValidateDictionary(string dictionaryDirectory, bool requireInstalledManifest = true)
    {
        var missing = UniDicAssets.RequiredRuntimeFiles
            .Where(f => !File.Exists(Path.Combine(dictionaryDirectory, f)))
            .ToArray();
        if (missing.Length > 0)
            throw new WindowsPlatformException(
                ErrorCodes.UniDicDictionaryMissing,
                $"UniDic dictionary missing required runtime files at '{dictionaryDirectory}': {string.Join(", ", missing)}");

        // The archive has no version file (see UniDicDictionaryInstaller); the version is pinned by SHA-256, so only the dicrc format is checked here.
        var dicrcOk = File.Exists(Path.Combine(dictionaryDirectory, UniDicAssets.DicrcFileName))
            && File.ReadAllText(Path.Combine(dictionaryDirectory, UniDicAssets.DicrcFileName))
                .Contains(UniDicAssets.Format, StringComparison.Ordinal);
        if (!dicrcOk)
            throw new WindowsPlatformException(
                ErrorCodes.UniDicDictionaryInvalid,
                $"UniDic dictionary format mismatch at '{dictionaryDirectory}'.");

        if (requireInstalledManifest)
        {
            var manifestPath = Path.Combine(dictionaryDirectory, UniDicAssets.ManifestFileName);
            if (!File.Exists(manifestPath) || !ManifestMatches(manifestPath))
                throw new WindowsPlatformException(
                    ErrorCodes.UniDicDictionaryInvalid,
                    $"UniDic dictionary installed manifest missing or invalid at '{dictionaryDirectory}'.");
        }
    }

    private static bool ManifestMatches(string manifestPath)
    {
        try
        {
            var manifest = JsonSerializer.Deserialize<UniDicManifest>(File.ReadAllText(manifestPath));
            return manifest is not null
                && manifest.Version == UniDicAssets.Version
                && manifest.Sha256 == UniDicAssets.Sha256
                && manifest.Format == UniDicAssets.Format;
        }
        catch (JsonException)
        {
            return false;
        }
        catch (IOException)
        {
            return false;
        }
    }

    private static string ResolveDictionaryDirectory()
    {
        var overrideDir = Environment.GetEnvironmentVariable("KOTOBA_UNIDIC_DIR");
        if (!string.IsNullOrWhiteSpace(overrideDir))
            return Path.GetFullPath(overrideDir);
        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "KotobaSenpai", "UniDic", "dicdir");
    }
}
