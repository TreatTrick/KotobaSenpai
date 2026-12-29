using KotobaSenpai.Core.Japanese;
using KotobaSenpai.Core.Tokenization;
using KotobaSenpai.Core.WordGrouping;

namespace KotobaSenpai.Core.Tests.WordGrouping;

public sealed class MorphologicalPitchRulesTests
{
    [Fact]
    public void SingleTokenVolitionalAppliesM1Modification()
    {
        var tabeyou = Verb("食べよう", "タベヨウ", "2", aConType: "C1", aModType: "M1@1");
        var ikou = Verb("行こう", "イコウ", "0", aConType: "C2", aModType: "M1@1");
        var taberu = Verb("食べる", "タベル", "2", aConType: "C1", aModType: "*");

        Assert.Equal(3, MorphologicalPitchRules.ResolvePosition([tabeyou]));
        Assert.Equal(2, MorphologicalPitchRules.ResolvePosition([ikou]));
        Assert.Null(MorphologicalPitchRules.ResolvePosition([taberu]));
    }

    [Fact]
    public void IchidanAndGodanTeAndTaFormsResolveCorrectly()
    {
        var te = Particle("て", "テ", "動詞%F1,形容詞%F2@-1");
        var de = Particle("で", "デ", "動詞%F1,形容詞%F2@-1");
        var ta = Aux("た", "タ", "助動詞-タ", "動詞%F2@1,形容詞%F4@-2");
        var da = Aux("だ", "ダ", "助動詞-タ", "動詞%F2@1");

        Assert.Equal(1, MorphologicalPitchRules.ResolvePosition([Verb("食べ", "タベ", "2", aModType: "M4@1"), te]));
        Assert.Equal(1, MorphologicalPitchRules.ResolvePosition([Verb("食べ", "タベ", "2", aModType: "M4@1"), ta]));
        Assert.Equal(1, MorphologicalPitchRules.ResolvePosition([Verb("見", "ミ", "1", aModType: "M4@1"), te]));
        Assert.Equal(1, MorphologicalPitchRules.ResolvePosition([Verb("見", "ミ", "1", aModType: "M4@1"), ta]));
        Assert.Equal(2, MorphologicalPitchRules.ResolvePosition([Verb("集め", "アツメ", "3", aModType: "M4@1"), te]));
        Assert.Equal(1, MorphologicalPitchRules.ResolvePosition([Verb("書い", "カイ", "1"), te]));
        Assert.Equal(2, MorphologicalPitchRules.ResolvePosition([Verb("歩い", "アルイ", "2"), te]));
        Assert.Equal(1, MorphologicalPitchRules.ResolvePosition([Verb("飲ん", "ノン", "1"), de]));
        Assert.Equal(1, MorphologicalPitchRules.ResolvePosition([Verb("飲ん", "ノン", "1"), da]));
        Assert.Equal(0, MorphologicalPitchRules.ResolvePosition([Verb("呼ん", "ヨン", "0"), de]));
        Assert.Equal(0, MorphologicalPitchRules.ResolvePosition([Verb("呼ん", "ヨン", "0"), da]));
        Assert.Equal(0, MorphologicalPitchRules.ResolvePosition([Verb("行っ", "イッ", "0"), te]));
        Assert.Equal(0, MorphologicalPitchRules.ResolvePosition([Verb("行っ", "イッ", "0"), ta]));
    }

    [Fact]
    public void M4ShiftRespectsDevoicedVowelsAndSpecialMorae()
    {
        var te = Particle("て", "テ", "動詞%F1,形容詞%F2@-1");

        Assert.Equal(2, MorphologicalPitchRules.ResolvePosition([Verb("つけ", "ツケ", "2", aModType: "M4@1"), te]));
        Assert.Equal(3, MorphologicalPitchRules.ResolvePosition([Verb("助け", "タスケ", "3", aModType: "M4@1"), te]));
        Assert.Equal(1, MorphologicalPitchRules.ResolvePosition([Verb("ぞんじ", "ゾンジ", "3", aModType: "M4@1"), te]));
    }

    [Fact]
    public void MultiLayerVerbAuxiliaryChainsResolveCorrectly()
    {
        var taberuStem = Verb("食べ", "タベ", "2", aModType: "M4@1");
        var ikuRenyo = Verb("行き", "イキ", "0");
        var ikuMizen = Verb("行か", "イカ", "0");
        var ikuSokuon = Verb("行っ", "イッ", "0");

        var masu = Aux("ます", "マス", "助動詞-マス", "動詞%F4@1");
        var mase = Aux("ませ", "マセ", "助動詞-マス", "動詞%F4@1");
        var n = Aux("ん", "ン", "助動詞-ヌ", "動詞%F4@0");
        var deshi = Aux("でし", "デシ", "助動詞-デス", "形容詞%F2@-1,動詞%F2@0,名詞%F2@1");
        var ta = Aux("た", "タ", "助動詞-タ", "動詞%F2@1,形容詞%F4@-2");
        var tara = Aux("たら", "タラ", "助動詞-タ", "動詞%F2@1,形容詞%F4@-2", aModType: "M2@1");
        var nai = Aux("ない", "ナイ", "助動詞-ナイ", "動詞%F3@0");
        var nakat = Aux("なかっ", "ナカッ", "助動詞-ナイ", "動詞%F3@0", aModType: "M2@2");
        var tai = Aux("たい", "タイ", "助動詞-タイ", "動詞%F4@1");
        var rareru = Aux("られる", "ラレル", "助動詞-レル", "動詞%F3@2");
        var rare = Aux("られ", "ラレ", "助動詞-レル", "動詞%F3@2", aModType: "M4@1");
        var sase = Aux("させ", "サセ", "下一段-サ行", "動詞%F3@2", aModType: "M4@1");
        var tari = Particle("たり", "タリ", "動詞%F6@1,-1,形容詞%F2@-2");

        Assert.Equal(3, MorphologicalPitchRules.ResolvePosition([taberuStem, masu]));
        Assert.Equal(3, MorphologicalPitchRules.ResolvePosition([ikuRenyo, masu]));
        Assert.Equal(4, MorphologicalPitchRules.ResolvePosition([taberuStem, mase, n]));
        Assert.Equal(4, MorphologicalPitchRules.ResolvePosition([taberuStem, mase, n, deshi, ta]));
        Assert.Equal(2, MorphologicalPitchRules.ResolvePosition([taberuStem, nai]));
        Assert.Equal(0, MorphologicalPitchRules.ResolvePosition([ikuMizen, nai]));
        Assert.Equal(2, MorphologicalPitchRules.ResolvePosition([taberuStem, nakat, ta]));
        Assert.Equal(3, MorphologicalPitchRules.ResolvePosition([ikuMizen, nakat, ta]));
        Assert.Equal(3, MorphologicalPitchRules.ResolvePosition([taberuStem, tai]));
        Assert.Equal(4, MorphologicalPitchRules.ResolvePosition([taberuStem, rareru]));
        Assert.Equal(6, MorphologicalPitchRules.ResolvePosition([taberuStem, sase, rareru]));
        Assert.Equal(5, MorphologicalPitchRules.ResolvePosition([taberuStem, sase, rare, ta]));
        Assert.Equal(3, MorphologicalPitchRules.ResolvePosition([ikuSokuon, tara]));
        Assert.Equal(1, MorphologicalPitchRules.ResolvePosition([taberuStem, tara]));
        Assert.Equal(3, MorphologicalPitchRules.ResolvePosition([ikuSokuon, tari]));
        Assert.Equal(1, MorphologicalPitchRules.ResolvePosition([taberuStem, tari]));
    }

    [Fact]
    public void IAdjectiveConjugationChainsResolveCorrectly()
    {
        var ta = Aux("た", "タ", "助動詞-タ", "動詞%F2@1,形容詞%F4@-2");
        var te = Particle("て", "テ", "動詞%F1,形容詞%F2@-1");
        var desu = Aux("です", "デス", "助動詞-デス", "形容詞%F2@-1,動詞%F2@0,名詞%F2@1");

        Assert.Equal(2, MorphologicalPitchRules.ResolvePosition([Adj("高かっ", "タカカッ", "2", aModType: "M2@2"), ta]));
        Assert.Equal(2, MorphologicalPitchRules.ResolvePosition([Adj("赤かっ", "アカカッ", "0", aModType: "M2@2"), ta]));
        Assert.Equal(4, MorphologicalPitchRules.ResolvePosition([Adj("面白かっ", "オモシロカッ", "4", aModType: "M2@2"), ta]));
        Assert.Equal(2, MorphologicalPitchRules.ResolvePosition([Adj("高く", "タカク", "2"), te]));
        Assert.Equal(2, MorphologicalPitchRules.ResolvePosition([Adj("赤く", "アカク", "0"), te]));
        Assert.Equal(2, MorphologicalPitchRules.ResolvePosition([Adj("高い", "タカイ", "2"), desu]));
        Assert.Equal(2, MorphologicalPitchRules.ResolvePosition([Adj("赤い", "アカイ", "0"), desu]));
    }

    [Fact]
    public void ProductiveSuffixesCompoundsAndPrefixesResolveCorrectly()
    {
        var ta = Aux("た", "タ", "助動詞-タ", "動詞%F2@1,形容詞%F4@-2");
        var ronri = Noun("論理", "ロンリ", "1", "C1");
        var teki = Suffix("的", "テキ", "形状詞的", "*", "C4");
        var butsuri = Noun("物理", "ブツリ", "1", "C1");
        var gaku = Suffix("学", "ガク", "名詞的", "*", "C3");
        var taberuStem = Verb("食べ", "タベ", "2", aModType: "M4@1");
        var yasui = Suffix("やすい", "ヤスイ", "形容詞的", "2", "C1");
        var sugiru = Verb("すぎる", "スギル", "2", aConType: "C1");
        var sugi = Verb("すぎ", "スギ", "2", aConType: "C1", aModType: "M4@1");
        var oPrefix = Prefix("お", "オ", "P2");
        var sushi = Noun("寿司", "スシ", "1,2", "C3");

        Assert.Equal(0, MorphologicalPitchRules.ResolvePosition([ronri, teki]));
        Assert.Equal(3, MorphologicalPitchRules.ResolvePosition([butsuri, gaku]));
        Assert.Equal(4, MorphologicalPitchRules.ResolvePosition([taberuStem, yasui]));
        Assert.Equal(4, MorphologicalPitchRules.ResolvePosition([taberuStem, sugiru]));
        Assert.Equal(3, MorphologicalPitchRules.ResolvePosition([taberuStem, sugi, ta]));
        Assert.Equal(2, MorphologicalPitchRules.ResolvePosition([oPrefix, sushi]));
    }

    [Fact]
    public void FailsClosedOnMissingMetadataUnsupportedRulesOrPostParticleCompounds()
    {
        var te = Particle("て", "テ", "動詞%F1,形容詞%F2@-1");
        var iru = Verb("いる", "イル", "0", aConType: "C4");

        // Missing base accent
        Assert.Null(MorphologicalPitchRules.ResolvePosition([Verb("食べ", "タベ", "*"), te]));
        // Missing function rule
        Assert.Null(MorphologicalPitchRules.ResolvePosition([Verb("食べ", "タベ", "2", aModType: "M4@1"), Particle("て", "テ", "*")]));
        // Unsupported prefix rule (P4)
        Assert.Null(MorphologicalPitchRules.ResolvePosition([Prefix("両", "リョウ", "P4"), Noun("側", "ガワ", "0", "C2")]));
        // Unsupported modification rule
        Assert.Null(MorphologicalPitchRules.ResolvePosition([Verb("食べ", "タベ", "2", aModType: "M9@1")]));
        // Compound C-rule must not apply after a particle/auxiliary like て + いる
        Assert.Null(MorphologicalPitchRules.ResolvePosition([Verb("見", "ミ", "1", aModType: "M4@1"), te, iru]));
    }

    [Fact]
    public void PhonologicalHelpersIdentifySpecialMoraeAndDevoicedVowels()
    {
        Assert.True(PitchAccent.IsSpecialMora("っ"));
        Assert.True(PitchAccent.IsSpecialMora("ん"));
        Assert.True(PitchAccent.IsSpecialMora("ー"));
        Assert.False(PitchAccent.IsSpecialMora("た"));

        Assert.True(PitchAccent.IsDevoicedVowel(["つ", "け"], 0));
        Assert.True(PitchAccent.IsDevoicedVowel(["た", "す", "け"], 1));
        Assert.False(PitchAccent.IsDevoicedVowel(["あ", "つ", "め"], 1));
        Assert.False(PitchAccent.IsDevoicedVowel(["た", "べ"], 0));
    }

    [Fact]
    public void ResolveAttachedFunctionPositionReusesFunctionRulesAndFailsClosed()
    {
        var ga = Particle("が", "ガ", "名詞%F1,動詞%F1");
        var made = Particle("まで", "マデ", "名詞%F2@1,動詞%F2@1");
        var ni = Particle("に", "ニ", "名詞%F1,動詞%F1");
        var missing = Particle("ね", "ネ", "*");

        Assert.Equal(2, MorphologicalPitchRules.ResolveAttachedFunctionPosition(["は", "な"], 2, "名詞", [ga]));
        Assert.Equal(0, MorphologicalPitchRules.ResolveAttachedFunctionPosition(["は", "な"], 0, "名詞", [ga]));
        Assert.Equal(5, MorphologicalPitchRules.ResolveAttachedFunctionPosition(["と", "う", "きょ", "う"], 0, "名詞", [made, ni]));
        Assert.Equal(1, MorphologicalPitchRules.ResolveAttachedFunctionPosition(["きょ", "う", "と"], 1, "名詞", [made]));
        Assert.Null(MorphologicalPitchRules.ResolveAttachedFunctionPosition(["は", "な"], 2, "名詞", [missing]));
        Assert.Null(MorphologicalPitchRules.ResolveAttachedFunctionPosition([], 0, "名詞", [ga]));
    }

    [Fact]
    public void NaAdjectiveFallsBackToNounFunctionRuleWhilePreferringExplicitShapeAdjectiveRule()
    {
        var shizuka = new Token("静か", "静か", "静か", "シズカ", "シズカ", "シズカ",
            new("形状詞", "一般", "", ""), "*", "*", "1", 0, "C1", "*");
        var kirei = new Token("綺麗", "綺麗", "綺麗", "キレイ", "キレイ", "キレイ",
            new("形状詞", "一般", "", ""), "*", "*", "1", 0, "C1", "*");
        var ni = new Token("に", "だ", "だ", "ニ", "ダ", "ニ",
            new("助動詞", "*", "", ""), "助動詞-ダ", "連用形-ニ", "*", 2, "名詞%F1", "*");
        var da = new Token("だ", "だ", "だ", "ダ", "ダ", "ダ",
            new("助動詞", "*", "", ""), "助動詞-ダ", "終止形-一般", "*", 2, "名詞%F1", "*");
        var na = new Token("な", "だ", "だ", "ナ", "ダ", "ナ",
            new("助動詞", "*", "", ""), "助動詞-ダ", "連体形-一般", "*", 2, "名詞%F1", "*");
        var de = new Token("で", "だ", "だ", "デ", "ダ", "デ",
            new("助動詞", "*", "", ""), "助動詞-ダ", "連用形-一般", "*", 2, "名詞%F1", "*");
        var desu = Aux("です", "デス", "助動詞-デス", "形容詞%F2@-1,動詞%F2@0,名詞%F2@1");
        var explicitRule = new Token("に", "だ", "だ", "ニ", "ダ", "ニ",
            new("助動詞", "*", "", ""), "助動詞-ダ", "連用形-ニ", "*", 2, "名詞%F1,形状詞%F5", "*");
        var unsupported = new Token("ね", "ね", "ね", "ネ", "ネ", "ネ",
            new("助詞", "終助詞", "", ""), "*", "*", "*", 2, "動詞%F1", "*");

        Assert.Equal(1, MorphologicalPitchRules.ResolvePosition([shizuka, ni]));
        Assert.Equal(1, MorphologicalPitchRules.ResolvePosition([kirei, ni]));
        Assert.Equal(1, MorphologicalPitchRules.ResolvePosition([shizuka, da]));
        Assert.Equal(1, MorphologicalPitchRules.ResolvePosition([shizuka, na]));
        Assert.Equal(1, MorphologicalPitchRules.ResolvePosition([shizuka, de]));
        Assert.Equal(1, MorphologicalPitchRules.ResolvePosition([shizuka, desu]));
        Assert.Equal(0, MorphologicalPitchRules.ResolvePosition([shizuka, explicitRule]));
        Assert.Null(MorphologicalPitchRules.ResolvePosition([shizuka, unsupported]));
        Assert.Equal("名詞", MorphologicalPitchRules.MapHostCategory([shizuka, ni]));
    }

    [Fact]
    public void ResolveAttachedPrefixPositionReusesPrefixRulesAndFailsClosed()
    {
        var goP1 = Prefix("ご", "ゴ", "P1");
        var oP2 = Prefix("お", "オ", "P2");
        var maP6 = Prefix("ま", "マ", "P6");
        var hanP13 = new Token("反", "反", "反", "ハン", "ハン", "ハン",
            new("接頭辞", "*", "", ""), "*", "*", "1", 0, "P13", "*");
        var hanP13Missing = Prefix("反", "ハン", "P13");
        var oP14 = Prefix("お", "オ", "P14");
        var ryouP4 = Prefix("両", "リョウ", "P4");

        // P1: odaka(2 on 2 morae) -> 0; nakadaka(1 on 3 morae) -> 1 + 1 = 2.
        Assert.Equal(0, MorphologicalPitchRules.ResolveAttachedPrefixPosition(goP1, ["ご"], ["か", "ぞ", "く"], 0));
        Assert.Equal(2, MorphologicalPitchRules.ResolveAttachedPrefixPosition(goP1, ["ご"], ["か", "ぞ", "く"], 1));
        Assert.Equal(0, MorphologicalPitchRules.ResolveAttachedPrefixPosition(goP1, ["ご"], ["す", "し"], 2));

        // P2 / P14: heiban -> 0; accented (including odaka) -> n1 + m2.
        Assert.Equal(3, MorphologicalPitchRules.ResolveAttachedPrefixPosition(oP2, ["お"], ["す", "し"], 2));
        Assert.Equal(0, MorphologicalPitchRules.ResolveAttachedPrefixPosition(oP2, ["お"], ["な", "ま", "え"], 0));
        Assert.Equal(3, MorphologicalPitchRules.ResolveAttachedPrefixPosition(oP14, ["お"], ["す", "し"], 2));

        // P6: always heiban.
        Assert.Equal(0, MorphologicalPitchRules.ResolveAttachedPrefixPosition(maP6, ["ま"], ["あ", "か"], 1));

        // P13: uses prefix lexical accent; fails closed when missing.
        Assert.Equal(1, MorphologicalPitchRules.ResolveAttachedPrefixPosition(hanP13, ["は", "ん"], ["しゃ", "か", "い"], 1));
        Assert.Null(MorphologicalPitchRules.ResolveAttachedPrefixPosition(hanP13Missing, ["は", "ん"], ["しゃ", "か", "い"], 1));

        // Unsupported prefix rule fails closed.
        Assert.Null(MorphologicalPitchRules.ResolveAttachedPrefixPosition(ryouP4, ["りょ", "う"], ["が", "わ"], 0));
    }

    [Fact]
    public void ResolveAttachedAffixAndFunctionPositionChainsSuffixesAndParticlesWithCategoryTransition()
    {
        var chanC3 = Suffix("ちゃん", "チャン", "名詞的", "*", "C3");
        var kunC4 = Suffix("君", "クン", "名詞的", "*", "C4");
        var tekiC4 = Suffix("的", "テキ", "形状詞的", "*", "C4");
        var unsupportedSuffix = Suffix("様", "サマ", "名詞的", "*", "*");
        var mo = Particle("も", "モ", "動詞%F2@-1,形容詞%F4@-2,名詞%F1");
        var da = Aux("だ", "ダ", "助動詞-ダ", "名詞%F1");
        var ni = Aux("に", "ニ", "助動詞-ダ", "名詞%F1");

        // 美咲(3 morae)[0] + ちゃん(C3 -> 3) + も(F1 -> 3)
        Assert.Equal(3, MorphologicalPitchRules.ResolveAttachedAffixAndFunctionPosition(["み", "さ", "き"], 0, "名詞", [chanC3, mo]));
        // 太郎(3 morae)[1] + 君(C4 -> 0) + だ(F1 -> 0)
        Assert.Equal(0, MorphologicalPitchRules.ResolveAttachedAffixAndFunctionPosition(["た", "ろ", "う"], 1, "名詞", [kunC4, da]));
        // 映画(3 morae)[1] + 的(C4, 形状詞的 -> 0, category=形状詞) + に(名詞%F1 fallback -> 0)
        Assert.Equal(0, MorphologicalPitchRules.ResolveAttachedAffixAndFunctionPosition(["え", "い", "が"], 1, "名詞", [tekiC4, ni]));

        // Suffix after a function word must fail closed.
        Assert.Null(MorphologicalPitchRules.ResolveAttachedAffixAndFunctionPosition(["た", "ろ", "う"], 1, "名詞", [mo, kunC4]));
        // Suffix missing C-rule must fail closed.
        Assert.Null(MorphologicalPitchRules.ResolveAttachedAffixAndFunctionPosition(["ひ", "め"], 1, "名詞", [unsupportedSuffix]));
    }

    [Fact]
    public void MapsTeDeDesuDaAndNuHostCategoriesTransitionsDattaAndFlattensOdakaNo()
    {
        var tabe = Verb("食べ", "タベ", "2", aModType: "M4@1");
        var te = Particle("て", "テ", "動詞%F1,形容詞%F2@-1");
        var nom = Verb("飲ん", "ノン", "1");
        var de = Particle("で", "デ", "動詞%F1,形容詞%F2@-1");
        var takaku = Adj("高く", "タカク", "2");
        var takai = Adj("高い", "タカイ", "2");
        var desu = Aux("です", "デス", "助動詞-デス", "形容詞%F2@-1,動詞%F2@0,名詞%F2@1");
        var mase = Aux("ませ", "マセ", "助動詞-マス", "動詞%F4@1");
        var n = Aux("ん", "ン", "助動詞-ヌ", "動詞%F4@0");
        var dat = new Token("だっ", "だ", "だ", "ダッ", "ダ", "ダッ",
            new("助動詞", "*", "", ""), "助動詞-ダ", "連用形-促音便", "*", 0, "名詞%F1", "M2@1");
        var ta = Aux("た", "タ", "助動詞-タ", "動詞%F2@1,形容詞%F4@-2");
        var yo = new Token("よ", "よ", "よ", "ヨ", "ヨ", "ヨ",
            new("助詞", "終助詞", "", ""), "*", "*", "*", 0, "名詞%F1,動詞%F2@0,形容詞%F2@-1", "*");
        var noCase = new Token("の", "の", "の", "ノ", "ノ", "ノ",
            new("助詞", "格助詞", "", ""), "*", "*", "*", 0, "名詞%F1", "*");
        var noFinal = new Token("の", "の", "の", "ノ", "ノ", "ノ",
            new("助詞", "終助詞", "", ""), "*", "*", "*", 0, "名詞%F1", "*");
        var ga = new Token("が", "が", "が", "ガ", "ガ", "ガ",
            new("助詞", "格助詞", "", ""), "*", "*", "*", 0, "名詞%F1", "*");

        Assert.Equal("動詞", MorphologicalPitchRules.MapHostCategory([tabe, te]));
        Assert.Equal("動詞", MorphologicalPitchRules.MapHostCategory([nom, de]));
        Assert.Equal("形容詞", MorphologicalPitchRules.MapHostCategory([takaku, te]));
        Assert.Equal("形容詞", MorphologicalPitchRules.MapHostCategory([takai, desu]));
        Assert.Equal("動詞", MorphologicalPitchRules.MapHostCategory([tabe, mase, n]));

        // だっ transitions category to 動詞 so た (動詞%F2@1) chains cleanly.
        Assert.Equal(5, MorphologicalPitchRules.ResolveAttachedFunctionPosition(["が", "く", "せ", "い"], 0, "名詞", [dat, ta, yo]));
        Assert.Equal(1, MorphologicalPitchRules.ResolveAttachedFunctionPosition(["し", "ず", "か"], 1, "形状詞", [dat, ta, yo]));

        // Odaka noun + case particle の flattens to 0 for 2+ mora non-special final mora nouns.
        Assert.Equal(0, MorphologicalPitchRules.ResolveAttachedFunctionPosition(["は", "な"], 2, "名詞", [noCase]));
        Assert.Equal(0, MorphologicalPitchRules.ResolveAttachedFunctionPosition(["お", "と", "こ"], 3, "名詞", [noCase]));

        // Non-flattening cases: 1-mora noun, atamadaka/nakadaka, non-の particle, non-case の.
        Assert.Equal(1, MorphologicalPitchRules.ResolveAttachedFunctionPosition(["め"], 1, "名詞", [noCase]));
        Assert.Equal(1, MorphologicalPitchRules.ResolveAttachedFunctionPosition(["あ", "め"], 1, "名詞", [noCase]));
        Assert.Equal(2, MorphologicalPitchRules.ResolveAttachedFunctionPosition(["こ", "こ", "ろ"], 2, "名詞", [noCase]));
        Assert.Equal(2, MorphologicalPitchRules.ResolveAttachedFunctionPosition(["は", "な"], 2, "名詞", [ga]));
        Assert.Equal(2, MorphologicalPitchRules.ResolveAttachedFunctionPosition(["は", "な"], 2, "名詞", [noFinal]));
    }

    [Fact]
    public void AuxiliaryChainCategoryTransitionsResolveStandardTokyoPitch()
    {
        var ika = Verb("行か", "イカ", "0", aConType: "C2");
        var iki = Verb("行き", "イキ", "0", aConType: "C2");
        var tabe = Verb("食べ", "タベ", "2", aModType: "M4@1");
        var gakusei = Noun("学生", "ガクセイ", "0", "C2");
        var genki = Noun("元気", "ゲンキ", "1", "C1");
        var shizuka = new Token("静か", "静か", "静か", "シズカ", "シズカ", "シズカ",
            new("形状詞", "一般", "", ""), "*", "*", "1", 0, "C1", "*");
        var kirei = new Token("きれい", "綺麗", "綺麗", "キレイ", "キレイ", "キレイ",
            new("形状詞", "一般", "", ""), "*", "*", "1", 0, "C1", "*");

        var nai = Aux("ない", "ナイ", "助動詞-ナイ", "動詞%F3@0");
        var naku = Aux("なく", "ナク", "助動詞-ナイ", "動詞%F3@0");
        var nakat = Aux("なかっ", "ナカッ", "助動詞-ナイ", "動詞%F3@0", aModType: "M2@2");
        var tai = Aux("たい", "タイ", "助動詞-タイ", "動詞%F4@1");
        var taku = Aux("たく", "タク", "助動詞-タイ", "動詞%F4@1");
        var takat = Aux("たかっ", "タカッ", "助動詞-タイ", "動詞%F4@1", aModType: "M2@2");
        var rare = Aux("られ", "ラレ", "助動詞-レル", "動詞%F3@2", aModType: "M4@1");
        var desu = Aux("です", "デス", "助動詞-デス", "形容詞%F2@-1,動詞%F2@0,名詞%F2@1");
        var deshi = Aux("でし", "デシ", "助動詞-デス", "形容詞%F2@-1,動詞%F2@0,名詞%F2@1");
        var da = new Token("だ", "だ", "だ", "ダ", "ダ", "ダ",
            new("助動詞", "*", "", ""), "助動詞-ダ", "終止形-一般", "*", 0, "名詞%F1", "*");
        var darou = new Token("だろう", "だ", "だ", "ダロウ", "ダ", "ダロウ",
            new("助動詞", "*", "", ""), "助動詞-ダ", "意志推量形", "*", 0, "名詞%F1", "M1@1");
        var ta = Aux("た", "タ", "助動詞-タ", "動詞%F2@1,形容詞%F4@-2");
        var tara = Aux("たら", "タラ", "助動詞-タ", "動詞%F2@1,形容詞%F4@-2", aModType: "M2@1");
        var te = Particle("て", "テ", "動詞%F1,形容詞%F2@-1");
        var de = Particle("で", "デ", "動詞%F1,形容詞%F2@-1");
        var mo = new Token("も", "も", "も", "モ", "モ", "モ",
            new("助詞", "係助詞", "", ""), "*", "*", "*", 0, "動詞%F2@-1,形容詞%F4@-2,名詞%F1", "*");
        var kara = Particle("から", "カラ", "動詞%F2@0,形容詞%F2@-1");
        var yo = new Token("よ", "よ", "よ", "ヨ", "ヨ", "ヨ",
            new("助詞", "終助詞", "", ""), "*", "*", "*", 0, "名詞%F1,動詞%F2@0,形容詞%F2@-1", "*");

        // 助動詞-ナイ transitions heiban chains to 形容詞 while accented stems keep 動詞.
        Assert.Equal(3, MorphologicalPitchRules.ResolvePosition([ika, nai, desu]));
        Assert.Equal(2, MorphologicalPitchRules.ResolvePosition([tabe, nai, desu]));
        Assert.Equal(3, MorphologicalPitchRules.ResolvePosition([ika, naku, te]));
        Assert.Equal(2, MorphologicalPitchRules.ResolvePosition([tabe, naku, te]));
        Assert.Equal(3, MorphologicalPitchRules.ResolvePosition([ika, naku, te, mo]));
        Assert.Equal(2, MorphologicalPitchRules.ResolvePosition([tabe, naku, te, mo]));
        Assert.Equal(3, MorphologicalPitchRules.ResolvePosition([ika, nakat, ta]));
        Assert.Equal(2, MorphologicalPitchRules.ResolvePosition([tabe, nakat, ta]));
        Assert.Equal(2, MorphologicalPitchRules.ResolvePosition([tabe, nakat, tara]));
        Assert.Equal(3, MorphologicalPitchRules.ResolvePosition([ika, nai, kara]));
        Assert.Equal(3, MorphologicalPitchRules.ResolvePosition([ika, nai, yo]));
        Assert.Equal(3, MorphologicalPitchRules.ResolvePosition([ika, nai, de]));

        // 助動詞-タイ always transitions to 形容詞.
        Assert.Equal(3, MorphologicalPitchRules.ResolvePosition([tabe, tai, desu]));
        Assert.Equal(3, MorphologicalPitchRules.ResolvePosition([tabe, taku, te]));
        Assert.Equal(3, MorphologicalPitchRules.ResolvePosition([iki, taku, te]));
        Assert.Equal(3, MorphologicalPitchRules.ResolvePosition([tabe, takat, ta]));
        Assert.Equal(3, MorphologicalPitchRules.ResolvePosition([iki, takat, ta]));
        Assert.Equal(3, MorphologicalPitchRules.ResolvePosition([tabe, taku, te, mo]));

        // 助動詞-デス transitions to 動詞 so た / から chain cleanly after nouns and na-adjectives.
        Assert.Equal(5, MorphologicalPitchRules.ResolvePosition([gakusei, deshi, ta]));
        Assert.Equal(5, MorphologicalPitchRules.ResolvePosition([gakusei, deshi, ta, yo]));
        Assert.Equal(5, MorphologicalPitchRules.ResolvePosition([gakusei, desu, kara]));
        Assert.Equal(1, MorphologicalPitchRules.ResolvePosition([shizuka, deshi, ta]));
        Assert.Equal(1, MorphologicalPitchRules.ResolvePosition([shizuka, deshi, ta, yo]));
        Assert.Equal(1, MorphologicalPitchRules.ResolvePosition([kirei, deshi, ta]));
        Assert.Equal(1, MorphologicalPitchRules.ResolvePosition([genki, deshi, ta]));

        // 助動詞-ダ transitions だろう to 動詞 while keeping 終止形 だ on 名詞.
        Assert.Equal(6, MorphologicalPitchRules.ResolvePosition([gakusei, darou, kara]));
        Assert.Equal(0, MorphologicalPitchRules.ResolvePosition([gakusei, da, yo]));

        // Multi-layer 助動詞-レル -> 助動詞-ナイ chains.
        Assert.Equal(4, MorphologicalPitchRules.ResolvePosition([tabe, rare, nakat, ta]));
        Assert.Equal(5, MorphologicalPitchRules.ResolvePosition([ika, rare, nai, desu]));
        Assert.Equal(4, MorphologicalPitchRules.ResolvePosition([tabe, rare, nai, desu]));
    }

    [Fact]
    public void F6AndHeibanC1RulesFollowUniDicSemanticsAndFailClosedOnOutOfRange()
    {
        var tari = Particle("たり", "タリ", "動詞%F6@1,-1,形容詞%F2@-2");
        var sura = Particle("すら", "スラ", "名詞%F2@1,動詞%F2@0,形容詞%F6@0,-2");
        var heibanC1 = Suffix("さん", "サン", "名詞的", "0", "C1");
        var missingC1 = Suffix("さん", "サン", "名詞的", "*", "C1");

        // F6@l1,l2 uses n1 + l2 (not raw m1) when host is accented:
        // 見[1](n1=1) + たり -> 1 + (-1) = 0; 守っ[2](n1=3) + たり -> 3 - 1 = 2; 横たわっ[4](n1=5) + たり -> 5 - 1 = 4.
        Assert.Equal(0, MorphologicalPitchRules.ResolvePosition([Verb("見", "ミ", "1", aModType: "M4@1"), tari]));
        Assert.Equal(2, MorphologicalPitchRules.ResolvePosition([Verb("守っ", "マモッ", "2"), tari]));
        Assert.Equal(4, MorphologicalPitchRules.ResolvePosition([Verb("横たわっ", "ヨコタワッ", "4"), tari]));

        // 高い[2](n1=3) + すら -> 3 - 2 = 1; 赤い[0](n1=3) + すら -> 3 + 0 = 3.
        Assert.Equal(1, MorphologicalPitchRules.ResolvePosition([Adj("高い", "タカイ", "2"), sura]));
        Assert.Equal(3, MorphologicalPitchRules.ResolvePosition([Adj("赤い", "アカイ", "0"), sura]));

        // F6 target going negative must fail closed.
        Assert.Null(MorphologicalPitchRules.ResolvePosition([Adj("い", "イ", "1"), sura]));

        // Heiban C1 suffix (aType = 0) flattens to 0 while missing aType (*) still fails closed.
        Assert.Equal(0, MorphologicalPitchRules.ResolvePosition([Noun("山田", "ヤマダ", "0", "C1"), heibanC1]));
        Assert.Null(MorphologicalPitchRules.ResolvePosition([Noun("山田", "ヤマダ", "0", "C1"), missingC1]));
    }

    private static Token Verb(string surface, string reading, string aType, string aConType = "C1", string aModType = "*")
        => new(surface, surface, surface, reading, reading, reading,
            new("動詞", "一般", "", ""), "下一段", "連用形", aType, 0, aConType, aModType);

    private static Token Adj(string surface, string reading, string aType, string aConType = "C1", string aModType = "*")
        => new(surface, surface, surface, reading, reading, reading,
            new("形容詞", "一般", "", ""), "形容詞", "連用形", aType, 0, aConType, aModType);

    private static Token Noun(string surface, string reading, string aType, string aConType)
        => new(surface, surface, surface, reading, reading, reading,
            new("名詞", "普通名詞", "", ""), "*", "*", aType, 0, aConType, "*");

    private static Token Aux(string surface, string reading, string cType, string aConType, string aModType = "*")
        => new(surface, surface, surface, reading, reading, reading,
            new("助動詞", "*", "", ""), cType, "終止形", "*", 0, aConType, aModType);

    private static Token Particle(string surface, string reading, string aConType)
        => new(surface, surface, surface, reading, reading, reading,
            new("助詞", "接続助詞", "", ""), "*", "*", "*", 0, aConType, "*");

    private static Token Suffix(string surface, string reading, string pos2, string aType, string aConType)
        => new(surface, surface, surface, reading, reading, reading,
            new("接尾辞", pos2, "", ""), "*", "*", aType, 0, aConType, "*");

    private static Token Prefix(string surface, string reading, string aConType)
        => new(surface, surface, surface, reading, reading, reading,
            new("接頭辞", "*", "", ""), "*", "*", "*", 0, aConType, "*");
}
