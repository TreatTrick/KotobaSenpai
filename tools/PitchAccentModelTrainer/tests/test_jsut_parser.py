"""Tests for JSUT prosodic symbol parsing, UniDic alignment, and no-drop masking."""

from __future__ import annotations

import pytest

from pitch_trainer.jsut_parser import (
    AlignedUtterance,
    AlignmentFailure,
    align_jsut_utterance,
    parse_prosodic_hiragana,
)
from pitch_trainer.unidic import UniDicToken


def _tok(
    surface: str,
    reading: str,
    pron: str | None = None,
    pos1: str = "名詞",
    pos2: str = "普通名詞",
    a_type: str = "0",
    offset: int = 0,
) -> UniDicToken:
    return UniDicToken(
        surface=surface,
        lemma=surface,
        orth_base=surface,
        reading=reading,
        pron=reading if pron is None else pron,
        pos1=pos1,
        pos2=pos2,
        pos3="*",
        pos4="*",
        c_type="*",
        c_form="*",
        a_type=a_type,
        a_con_type="*",
        a_mod_type="*",
        start_offset=offset,
    )


def test_parse_prosodic_hiragana_extracts_phrases_pauses_and_nuclei() -> None:
    phrases = parse_prosodic_hiragana("^み[ずを#ま[れ]ーしあから_な[ら]ないのです?$")
    assert len(phrases) == 3

    assert phrases[0].morae == ["み", "ず", "を"]
    assert phrases[0].nucleus_index is None
    assert not phrases[0].has_pause_before

    assert phrases[1].morae == ["ま", "れ", "ー", "し", "あ", "か", "ら"]
    assert phrases[1].nucleus_index == 1  # れ
    assert not phrases[1].has_pause_before

    assert phrases[2].morae == ["な", "ら", "な", "い", "の", "で", "す"]
    assert phrases[2].nucleus_index == 1  # ら
    assert phrases[2].has_pause_before


@pytest.mark.parametrize(
    "bad",
    [
        "",
        "^$",
        "^#あ$",
        "^あ#$",
        "^]あ$",
        "^あ]い]う$",
        "^あ_#い$",
        "^abc$",
    ],
)
def test_parse_prosodic_hiragana_rejects_malformed_strings(bad: str) -> None:
    with pytest.raises(ValueError):
        parse_prosodic_hiragana(bad)


def test_align_handles_particles_and_long_vowels() -> None:
    tokens = [
        _tok("木曜日", "モクヨウビ", "モクヨービ", pos1="名詞", a_type="3", offset=0),
        _tok("、", "、", "、", pos1="補助記号", pos2="読点", a_type="*", offset=3),
        _tok("彼", "カレ", "カレ", pos1="代名詞", a_type="1", offset=4),
        _tok("は", "ハ", "ワ", pos1="助詞", pos2="係助詞", a_type="*", offset=5),
        _tok("部屋", "ヘヤ", "ヘヤ", pos1="名詞", a_type="2", offset=6),
        _tok("へ", "ヘ", "エ", pos1="助詞", pos2="格助詞", a_type="*", offset=8),
    ]
    result = align_jsut_utterance(
        "T1",
        "木曜日、彼は部屋へ",
        "^も[くよ]ーび_か]れわ#へ[や]え$",
        tokens,
    )
    assert isinstance(result, AlignedUtterance)
    assert result.boundary == [1, 0, 0, 0, 0, 1, 0, 0, 1, 0, 0]
    assert result.nucleus == [0, 0, 1, 0, 0, 1, 0, 0, 0, 1, 0]
    assert result.nucleus_mask == [1] * len(result.morae)


def test_align_censors_final_content_word_mora_on_no_drop_phrase() -> None:
    # Phrase ends on noun '花' with no drop -> final mora must be masked (0).
    # Phrase ending on particle 'が' with no drop -> final mora stays unmasked (1).
    tokens = [
        _tok("鼻", "ハナ", "ハナ", pos1="名詞", a_type="0", offset=0),
        _tok("が", "ガ", "ガ", pos1="助詞", pos2="格助詞", a_type="*", offset=1),
        _tok("花", "ハナ", "ハナ", pos1="名詞", a_type="2", offset=2),
    ]
    result = align_jsut_utterance("T2", "鼻が花", "^は[なが#は[な$", tokens)
    assert isinstance(result, AlignedUtterance)
    assert result.nucleus == [0, 0, 0, 0, 0]
    assert result.nucleus_mask == [1, 1, 1, 1, 0]


def test_align_fails_closed_on_mora_or_pron_mismatch() -> None:
    tokens_count_mismatch = [_tok("花", "ハナ", "ハナ", offset=0)]
    res1 = align_jsut_utterance("F1", "花", "^は[なが$", tokens_count_mismatch)
    assert isinstance(res1, AlignmentFailure)
    assert res1.reason == "mora_count_mismatch"

    tokens_pron_mismatch = [_tok("今日", "キョウ", "キョー", offset=0)]
    # Same mora count here (2 vs 2) should succeed; mismatch count fails closed.
    res_ok = align_jsut_utterance("OK1", "今日", "^きょ]ー$", tokens_pron_mismatch)
    assert isinstance(res_ok, AlignedUtterance)

    tokens_bad_pron = [_tok("テスト", "テスト", "テス", offset=0)]
    res2 = align_jsut_utterance("F2", "テスト", "^て[すと$", tokens_bad_pron)
    assert isinstance(res2, AlignmentFailure)
    assert res2.reason == "pron_reading_mora_mismatch"

    tokens_value_mismatch = [_tok("頭", "アタマ", "アタマ", offset=0)]
    res3 = align_jsut_utterance("F3", "頭", "^こ[うべ$", tokens_value_mismatch)
    assert isinstance(res3, AlignmentFailure)
    assert res3.reason == "mora_value_mismatch"


def test_parse_prosodic_hiragana_allows_mid_sentence_question_marker() -> None:
    phrases = parse_prosodic_hiragana("^あ[る]いて#い[く]の?_そ[れと]も$")
    assert len(phrases) == 3
    assert phrases[1].morae == ["い", "く", "の"]
    assert phrases[1].nucleus_index == 1
    assert phrases[2].has_pause_before

    with pytest.raises(ValueError):
        parse_prosodic_hiragana("^あ?い$")


def test_align_accepts_rendaku_iu_nani_gemination_and_variant_fallback() -> None:
    from pitch_trainer.jsut_parser import apply_reading_variants

    # Rendaku: 木曜日 (ひ <-> び).
    mokuyo_tokens = [
        _tok("木曜", "モクヨウ", "モクヨー", offset=0),
        _tok("日", "ヒ", "ヒ", offset=2),
    ]
    res_rendaku = align_jsut_utterance("R1", "木曜日", "^も[くよ]ーび$", mokuyo_tokens)
    assert isinstance(res_rendaku, AlignedUtterance)

    # Spoken という <-> とゆー.
    toiu_tokens = [
        _tok("と", "ト", "ト", pos1="助詞", offset=0),
        _tok("いう", "イウ", "イウ", pos1="動詞", offset=1),
    ]
    res_iu = align_jsut_utterance("R2", "という", "^と[ゆー$", toiu_tokens)
    assert isinstance(res_iu, AlignedUtterance)

    # Spoken 何 (なん <-> なに).
    nanika_tokens = [
        _tok("何", "ナン", "ナン", pos1="代名詞", offset=0),
        _tok("か", "カ", "カ", pos1="助詞", offset=1),
    ]
    res_nani = align_jsut_utterance("R3", "何か", "^な]にか$", nanika_tokens)
    assert isinstance(res_nani, AlignedUtterance)

    # Gemination at token boundary: 一本 (いち + ほん -> いっぽん).
    ippon_tokens = [
        _tok("一", "イチ", "イチ", pos1="名詞", offset=0),
        _tok("本", "ホン", "ポン", pos1="接尾辞", offset=1),
    ]
    res_gem = align_jsut_utterance("R4", "一本", "^い]っぽん$", ippon_tokens)
    assert isinstance(res_gem, AlignedUtterance)

    # UniDic variant fallback: 私(ワタクシ) -> わたし.
    orig = [_tok("私", "ワタクシ", "ワタクシ", pos1="代名詞", a_type="0", offset=0)]
    variants = {("私", "ワタクシ"): _tok("わたし", "ワタシ", "ワタシ", pos1="代名詞", a_type="0", offset=0)}
    replaced, changed = apply_reading_variants(orig, variants)
    assert changed
    res_var = align_jsut_utterance("R5", "私", "^わ[たし$", replaced)
    assert isinstance(res_var, AlignedUtterance)
    assert res_var.tokens[0]["reading"] == "わたし"
