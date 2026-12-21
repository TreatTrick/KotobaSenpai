"""C#-parity tests for kana normalization and pitch-accent mora helpers."""

from __future__ import annotations

import pytest

from pitch_trainer.kana import (
    build_pattern,
    classify_script,
    format_pattern,
    is_devoiced_vowel,
    is_hiragana_reading,
    is_special_mora,
    parse_accent_position,
    split_morae,
    to_hiragana,
)


def test_to_hiragana_matches_csharp_rules() -> None:
    assert to_hiragana("") == ""
    assert to_hiragana(None) == ""
    assert to_hiragana("トウキョウ") == "とうきょう"
    assert to_hiragana("アイウエオヶヽヾ") == "あいうえおゖゝゞ"
    assert to_hiragana("漢字とーABC") == "漢字とーABC"


def test_is_hiragana_reading_matches_csharp_rules() -> None:
    assert is_hiragana_reading("とうきょう")
    assert is_hiragana_reading("らーめん")
    assert is_hiragana_reading("ぁゖゝゞ")
    assert not is_hiragana_reading("")
    assert not is_hiragana_reading(None)
    assert not is_hiragana_reading("トウキョウ")
    assert not is_hiragana_reading("あ い")
    assert not is_hiragana_reading("東京")


def test_split_morae_merges_small_kana() -> None:
    assert split_morae("") == []
    assert split_morae(None) == []
    assert split_morae("きょう") == ["きょ", "う"]
    assert split_morae("しゅっぱつ") == ["しゅ", "っ", "ぱ", "つ"]
    assert split_morae("キョウ") == ["キョ", "ウ"]
    assert split_morae("ゃあ") == ["ゃ", "あ"]


def test_parse_accent_position_handles_multi_value_and_bounds() -> None:
    assert parse_accent_position(None) is None
    assert parse_accent_position("") is None
    assert parse_accent_position("*") is None
    assert parse_accent_position("abc,-1") is None
    assert parse_accent_position("2") == 2
    assert parse_accent_position("0,2") == 0
    assert parse_accent_position("5,2", "はな") == 2
    assert parse_accent_position("5", "はな") is None


def test_build_and_format_pattern() -> None:
    assert build_pattern(0, 0) == []
    assert build_pattern(0, 1) == [True]
    assert build_pattern(1, 1) == [True]
    assert build_pattern(0, 3) == [False, True, True]
    assert build_pattern(1, 3) == [True, False, False]
    assert build_pattern(2, 4) == [False, True, False, False]
    assert build_pattern(4, 4) == [False, True, True, True]

    assert format_pattern(0, build_pattern(0, 3)) == "[0] LHH"
    assert format_pattern(1, build_pattern(1, 3)) == "[1] H↓LL"
    assert format_pattern(2, build_pattern(2, 4)) == "[2] LH↓LL"
    assert format_pattern(4, build_pattern(4, 4)) == "[4] LHHH↓"

    with pytest.raises(ValueError):
        build_pattern(4, 3)


def test_special_mora_and_devoicing() -> None:
    for m in ("っ", "ん", "ー", "ッ", "ン"):
        assert is_special_mora(m)
    assert not is_special_mora("あ")
    assert not is_special_mora(None)

    assert is_devoiced_vowel(["つ", "け", "て"], 0)
    assert is_devoiced_vowel(["た", "す", "け", "て"], 1)
    assert is_devoiced_vowel(["しゅ", "っ", "ぱ", "つ"], 0)
    assert not is_devoiced_vowel(["あ", "め"], 0)
    assert not is_devoiced_vowel(["つ", "く"], 1)


def test_classify_script() -> None:
    assert classify_script("東京") == "KANJI"
    assert classify_script("人々") == "KANJI"
    assert classify_script("あいう") == "HIRAGANA"
    assert classify_script("らーめん") == "HIRAGANA"
    assert classify_script("コーヒー") == "KATAKANA"
    assert classify_script("123") == "DIGIT"
    assert classify_script("食べる") == "MIXED"
    assert classify_script("") == "OTHER"
