namespace KotobaSenpai.Core.Tokenization;

/// <summary>UniDic lattice candidate metadata for a surface and corrected reading.</summary>
public sealed record WordPitchCandidate(
    IReadOnlyList<int> Positions,
    string AType,
    string AConType,
    string AModType,
    string ConjugationType,
    string ConjugationForm,
    bool HasMorphologicalMetadata = true,
    PartsOfSpeech? PartsOfSpeech = null);

/// <summary>Looks up lexical pitch variants and morphological metadata for an exact surface and corrected reading.</summary>
public interface IWordPitchLookup
{
    IReadOnlyList<int> FindWordPitch(Token source, string reading);

    IReadOnlyList<WordPitchCandidate> FindWordPitchCandidates(Token source, string reading)
    {
        var positions = FindWordPitch(source, reading);
        return positions.Count == 0
            ? []
            : [new WordPitchCandidate(
                positions,
                string.Join(',', positions),
                string.Empty,
                string.Empty,
                source.ConjugationType,
                source.ConjugationForm,
                HasMorphologicalMetadata: false)];
    }
}

/// <summary>UniDic pitch variants for a single word, independent of its phrase's pitch.</summary>
public sealed record WordPitchReference(string Surface, string Reading, IReadOnlyList<int> Positions);
