using KotobaSenpai.Core.Japanese;

namespace KotobaSenpai.Core.PhraseAnalysis;

/// <summary>
/// One learner-facing explanation for a canonical basic particle or basic auxiliary in one target explanation language.
/// </summary>
/// <param name="Surface">The canonical surface, copied exactly from the request.</param>
/// <param name="Pos1">The canonical UniDic <c>Pos1</c> that must accompany this surface.</param>
/// <param name="Pos">The part of speech shown in the popup.</param>
/// <param name="Meaning">The contextual meaning in the target explanation language.</param>
/// <param name="Grammar">A concise grammar explanation in the target explanation language.</param>
public sealed record BasicParticleEntry(string Surface, string Pos1, string Pos, string Meaning, string Grammar);

/// <summary>
/// The immutable canonical catalog of the 23 Japanese function words whose explanations are stable enough to be served
/// locally: 19 unmerged single-token particles (<c>Pos1 == "助詞"</c>) and 4 isolated single-token auxiliaries
/// (<c>Pos1 == "助動詞"</c>). Nuance/compound particles and multi-token merged spans never belong here, so they always
/// keep receiving a full contextual LLM explanation.
/// <para>
/// Simplified Chinese and English ship as built-in glossaries resolved in 0 ms; any other explanation language is served
/// from a glossary generated once and cached by <see cref="ParticleGlossaryService"/>.
/// </para>
/// </summary>
public static class BasicParticleCatalog
{
    /// <summary>Bumped whenever the canonical key set or its semantics change, invalidating persisted glossaries.</summary>
    public const string CatalogVersion = "v1";

    /// <summary>The exact number of canonical entries a complete glossary must contain.</summary>
    public const int EntryCount = 23;

    private const string ParticlePos1 = "助詞";
    private const string AuxiliaryPos1 = "助動詞";

    // Declared before every member that derives from it: static field initializers run in textual order.
    private static readonly Dictionary<string, Definition> Definitions = new(StringComparer.Ordinal)
    {
        ["は"] = new(ParticlePos1, "助詞・係助詞",
            "提示句子的主题（“至于……／……是”）",
            "係助詞（衔接助词），接在名词等之后提示主题，提示助词读作 wa。",
            "topic marker (\"as for ...\")",
            "Binding particle that marks the sentence topic; pronounced \"wa\"."),
        ["が"] = new(ParticlePos1, "助詞・格助詞",
            "主语标记（……が）",
            "格助詞，标记动作或状态的主体，也可标记能力、喜好的对象。",
            "subject marker",
            "Case particle marking the subject of an action or state, or the object of ability and liking verbs."),
        ["を"] = new(ParticlePos1, "助詞・格助詞",
            "宾语标记（……を）",
            "格助詞，标记他动词的直接宾语，也可标记移动经过的场所。",
            "object marker",
            "Case particle marking the direct object of a transitive verb, or the space a movement passes through."),
        ["の"] = new(ParticlePos1, "助詞・格助詞",
            "所属、修饰（……的）",
            "格助詞，连接名词与名词表示所属或修饰，也可代替名词。",
            "possessive / linking particle",
            "Case particle linking two nouns for possession or attribution; it can also stand in for a noun."),
        ["に"] = new(ParticlePos1, "助詞・格助詞",
            "时间、地点、对象（在……／给……）",
            "格助詞，标记存在的场所、时间点、动作的接受者或移动的目的地。",
            "time, place, or recipient (\"in/at/to\")",
            "Case particle marking existence location, a point in time, a recipient, or a destination."),
        ["で"] = new(ParticlePos1, "助詞・格助詞",
            "动作场所、手段、材料（在……／用……）",
            "格助詞，标记动作发生的场所、使用的手段或材料，也可表示原因。",
            "place of action, means, or material",
            "Case particle marking where an action happens, the means or material used, or a cause."),
        ["へ"] = new(ParticlePos1, "助詞・格助詞",
            "方向（向……）",
            "格助詞，标记移动的方向，读作 e。",
            "direction (\"toward ...\")",
            "Case particle marking the direction of movement; pronounced \"e\"."),
        ["と"] = new(ParticlePos1, "助詞・格助詞",
            "和、与；引用（“……”）",
            "格助詞，表示共同动作的对方、并列，或引用后续动词的内容。",
            "and / with; quotation",
            "Case particle marking a companion in a joint action, a listing, or quoted content."),
        ["も"] = new(ParticlePos1, "助詞・係助詞",
            "也、都",
            "係助詞（衔接助词），表示与前文相同或追加，也可强调数量之多。",
            "also / too",
            "Binding particle meaning \"also\" or \"even\"; it can also stress a large quantity."),
        ["や"] = new(ParticlePos1, "助詞・格助詞",
            "和、以及（列举）",
            "格助詞，并列列举名词，暗示还有未列举的项目。",
            "and (listing)",
            "Case particle listing nouns while implying that other items exist."),
        ["か"] = new(ParticlePos1, "助詞・副助詞",
            "疑问、或者",
            "副助詞・終助詞，句末表示疑问，或接在疑问词后表示不确定与选择。",
            "question / or",
            "Particle marking a question at sentence end, or uncertainty and alternatives."),
        ["ね"] = new(ParticlePos1, "助詞・終助詞",
            "确认、共鸣（……吧？）",
            "終助詞（句末助词），向听者寻求确认或共鸣。",
            "confirmation / seeking agreement",
            "Sentence-final particle asking the listener to confirm or share the speaker's feeling."),
        ["よ"] = new(ParticlePos1, "助詞・終助詞",
            "提醒、告知",
            "終助詞（句末助词），向听者强调或告知对方不知道的信息。",
            "assertion / informing",
            "Sentence-final particle emphasizing a point or telling the listener something new."),
        ["な"] = new(ParticlePos1, "助詞・終助詞",
            "感叹、自言自语（口语）",
            "終助詞（句末助词），表示感叹或自言自语式的确认；接动词终止形时也可表示禁止。",
            "emphasis / self-directed confirmation",
            "Sentence-final particle marking emotion or confirmation to oneself; after a plain verb it can also mean \"don't\"."),
        ["わ"] = new(ParticlePos1, "助詞・終助詞",
            "柔和的主张（女性语）",
            "終助詞（句末助词），柔和地陈述说话人的主张或感叹，多为女性语。",
            "soft assertion",
            "Sentence-final particle giving a soft, often feminine, assertion or feeling."),
        ["さ"] = new(ParticlePos1, "助詞・副助詞",
            "强调、理所当然",
            "副助詞・終助詞，用于强调或表示“那是当然的”语气。",
            "emphasis / obviousness",
            "Particle adding emphasis or a tone of \"that is simply how it is\"."),
        ["ぞ"] = new(ParticlePos1, "助詞・終助詞",
            "强烈主张、提醒（男性语）",
            "終助詞（句末助词），强烈主张或提醒对方，多为男性语。",
            "strong assertion",
            "Sentence-final particle giving a strong, usually masculine, assertion or warning."),
        ["ぜ"] = new(ParticlePos1, "助詞・終助詞",
            "强势主张、劝诱（男性语）",
            "終助詞（句末助词），以亲昵或强势的语气主张、劝诱，多为男性语。",
            "assertive urging",
            "Sentence-final particle with a familiar, assertive or urging tone, usually masculine."),
        ["て"] = new(ParticlePos1, "助詞・接続助詞",
            "连接（然后……／因为……）",
            "接続助詞（连接助词），接在动词连用形后连接后续动作、原因或状态，构成 te 形。",
            "connective (te-form)",
            "Conjunctive particle attaching to a verb's continuative form to link actions, causes or states."),
        ["だ"] = new(AuxiliaryPos1, "助動詞",
            "是（断定）",
            "断定助动词，构成普通体的判断句。",
            "is (plain copula)",
            "Plain-form copula asserting that something is or is not the case."),
        ["です"] = new(AuxiliaryPos1, "助動詞",
            "是（礼貌体）",
            "礼貌断定助动词，用于正式场合或对长辈、不熟的人说话。",
            "is (polite copula)",
            "Polite copula used in formal speech or toward superiors and strangers."),
        ["た"] = new(AuxiliaryPos1, "助動詞",
            "过去、完成",
            "过去助动词，接在动词连用形后表示过去或完成。",
            "past / perfect",
            "Past tense auxiliary attaching to a verb's continuative form."),
        ["ます"] = new(AuxiliaryPos1, "助動詞",
            "礼貌体",
            "礼貌助动词，接在动词连用形后表示对听者的礼貌。",
            "polite verb ending",
            "Polite auxiliary attaching to a verb's continuative form."),
    };

    /// <summary>Built-in language names resolved to Simplified Chinese explanations.</summary>
    private static readonly string[] ChineseLanguageNames =
        ["Simplified Chinese", "Chinese", "简体中文", "中文", "zh-CN", "zh-Hans"];

    /// <summary>Built-in language names resolved to English explanations.</summary>
    private static readonly string[] EnglishLanguageNames = ["English", "en", "en-US", "en-GB"];

    private static readonly IReadOnlyDictionary<(string Surface, string Pos1), BasicParticleEntry> ChineseGlossary =
        BuildGlossary(chinese: true);
    private static readonly IReadOnlyDictionary<(string Surface, string Pos1), BasicParticleEntry> EnglishGlossary =
        BuildGlossary(chinese: false);

    /// <summary>The canonical entries in catalog order; the surface is unique across particles and auxiliaries.</summary>
    public static IReadOnlyList<(string Surface, string Pos1)> Keys { get; } = Definitions
        .Select(pair => (pair.Key, pair.Value.Pos1))
        .ToArray();

    /// <summary>The empty glossary, returned from failed lookups so callers always have a value.</summary>
    internal static IReadOnlyDictionary<(string Surface, string Pos1), BasicParticleEntry> Empty { get; } =
        new Dictionary<(string Surface, string Pos1), BasicParticleEntry>();

    /// <summary>
    /// Returns whether a local span is a canonical basic particle or isolated basic auxiliary: exactly one UniDic token,
    /// no kanji, and a surface/POS pair contained in the catalog. Multi-token merged spans and nuance/compound particles
    /// always return <c>false</c>.
    /// </summary>
    public static bool IsBasicFunctionalWord(string? surface, string? pos1, int tokenCount)
        => tokenCount == 1
            && !string.IsNullOrEmpty(surface)
            && !JapaneseText.ContainsKanji(surface)
            && !string.IsNullOrEmpty(pos1)
            && Definitions.TryGetValue(surface, out var definition)
            && string.Equals(definition.Pos1, pos1, StringComparison.Ordinal);

    /// <summary>Returns the catalog's UniDic <c>Pos1</c> for a canonical surface.</summary>
    public static bool TryGetCanonicalPos1(string? surface, out string pos1)
    {
        if (!string.IsNullOrEmpty(surface) && Definitions.TryGetValue(surface, out var definition))
        {
            pos1 = definition.Pos1;
            return true;
        }
        pos1 = string.Empty;
        return false;
    }

    /// <summary>Returns whether this explanation language has a built-in glossary (no disk or network I/O needed).</summary>
    public static bool IsBuiltInLanguage(string? explanationLanguage) => Classify(explanationLanguage) != LanguageKind.None;

    /// <summary>Returns the complete built-in glossary for a built-in language, or <c>false</c> for any other language.</summary>
    public static bool TryGetBuiltIn(string? explanationLanguage,
        out IReadOnlyDictionary<(string Surface, string Pos1), BasicParticleEntry> entries)
    {
        switch (Classify(explanationLanguage))
        {
            case LanguageKind.Chinese:
                entries = ChineseGlossary;
                return true;
            case LanguageKind.English:
                entries = EnglishGlossary;
                return true;
            default:
                entries = Empty;
                return false;
        }
    }

    /// <summary>Looks up the explanation for a surface in a generated or built-in glossary.</summary>
    public static bool TryResolve(
        IReadOnlyDictionary<(string Surface, string Pos1), BasicParticleEntry>? glossary,
        string? surface,
        out BasicParticleEntry entry)
    {
        entry = null!;
        return glossary is not null
            && !string.IsNullOrEmpty(surface)
            && Definitions.TryGetValue(surface, out var definition)
            && glossary.TryGetValue((surface, definition.Pos1), out entry!);
    }

    /// <summary>
    /// Returns a normalized copy of a generated glossary only when all 23 canonical keys are present with non-blank
    /// <c>Pos</c>, <c>Meaning</c>, and <c>Grammar</c> strings inside the <see cref="ParsedWordMeaning"/> length limits;
    /// otherwise <c>null</c>, so partial or malformed generations are never cached or persisted.
    /// </summary>
    internal static IReadOnlyDictionary<(string Surface, string Pos1), BasicParticleEntry>? Validate(
        IReadOnlyDictionary<(string Surface, string Pos1), BasicParticleEntry>? generated)
    {
        if (generated is null || generated.Count != EntryCount)
            return null;

        var validated = new Dictionary<(string Surface, string Pos1), BasicParticleEntry>(EntryCount);
        foreach (var key in Keys)
        {
            if (!generated.TryGetValue(key, out var entry)
                || !IsAcceptable(entry.Pos, ParsedWordMeaning.MaxPosLength)
                || !IsAcceptable(entry.Meaning, ParsedWordMeaning.MaxMeaningLength)
                || !IsAcceptable(entry.Grammar, ParsedWordMeaning.MaxGrammarLength))
                return null;
            validated[key] = entry with { Surface = key.Surface, Pos1 = key.Pos1 };
        }
        return validated;
    }

    private static bool IsAcceptable(string? value, int maxLength)
        => !string.IsNullOrWhiteSpace(value) && value.Length <= maxLength;

    private static IReadOnlyDictionary<(string Surface, string Pos1), BasicParticleEntry> BuildGlossary(bool chinese)
        => Definitions.ToDictionary(pair => (pair.Key, pair.Value.Pos1), pair => new BasicParticleEntry(
            pair.Key, pair.Value.Pos1, pair.Value.Pos,
            chinese ? pair.Value.ChineseMeaning : pair.Value.EnglishMeaning,
            chinese ? pair.Value.ChineseGrammar : pair.Value.EnglishGrammar));

    private static LanguageKind Classify(string? explanationLanguage)
    {
        if (string.IsNullOrWhiteSpace(explanationLanguage))
            return LanguageKind.None;
        var normalized = explanationLanguage.Trim();
        if (ChineseLanguageNames.Any(name => string.Equals(normalized, name, StringComparison.OrdinalIgnoreCase)))
            return LanguageKind.Chinese;
        if (EnglishLanguageNames.Any(name => string.Equals(normalized, name, StringComparison.OrdinalIgnoreCase)))
            return LanguageKind.English;
        return LanguageKind.None;
    }

    private enum LanguageKind
    {
        None,
        Chinese,
        English,
    }

    private sealed record Definition(
        string Pos1,
        string Pos,
        string ChineseMeaning,
        string ChineseGrammar,
        string EnglishMeaning,
        string EnglishGrammar);
}
