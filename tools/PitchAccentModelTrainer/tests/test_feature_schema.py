"""Tests for the frozen 19-feature categorical mora schema."""

from __future__ import annotations

import json
from pathlib import Path

from pitch_trainer.feature_schema import (
    FEATURE_NAMES,
    SCHEMA_VERSION,
    extract_mora_features,
    write_feature_schema,
)
from pitch_trainer.unidic import UniDicToken


def test_feature_schema_has_exact_19_features_and_serializes(tmp_path: Path) -> None:
    assert len(FEATURE_NAMES) == 19
    schema_path = tmp_path / "feature_schema.json"
    write_feature_schema(schema_path)

    loaded = json.loads(schema_path.read_text(encoding="utf-8"))
    assert loaded["schema_version"] == SCHEMA_VERSION
    assert loaded["feature_count"] == 19
    assert loaded["features"] == list(FEATURE_NAMES)


def test_extract_mora_features_normalizes_clamps_and_tracks_gaps() -> None:
    tokens = [
        UniDicToken("一", "一", "一", "イチ", "イチ", "名詞", "数詞", "", "", "", "", "2", "*", "*", 0),
        UniDicToken("、", "、", "、", "、", "、", "補助記号", "読点", "*", "*", "*", "*", "*", "*", "*", 1),
        UniDicToken(
            "スマートフォンゲーム",
            "スマートフォンゲーム",
            "スマートフォンゲーム",
            "スマートフォンゲーム",
            "スマートフォンゲーム",
            "名詞",
            "普通名詞",
            "一般",
            "*",
            "*",
            "*",
            "9,0",
            "C1",
            "*",
            2,
        ),
        UniDicToken("は", "は", "は", "ハ", "ワ", "助詞", "係助詞", "*", "*", "*", "*", "*", "名詞%F1", "*", 14),  # gap at 13
    ]

    features, token_indices = extract_mora_features(tokens)
    # スマートフォンゲーム has 9 morae because ふぉ merges into one mora.
    assert len(features) == 2 + 9 + 1
    assert len(token_indices) == len(features)

    for row in features:
        assert tuple(row.keys()) == FEATURE_NAMES

    # First token: い(0), ち(1) with a_type=2 -> is_a_type_nucleus 0, 1; empty strings -> '*'.
    assert features[0]["mora"] == "い"
    assert features[0]["pos3"] == "*"
    assert features[0]["c_type"] == "*"
    assert features[0]["mora_pos_in_token"] == "FIRST"
    assert features[0]["is_a_type_nucleus"] == "0"
    assert features[0]["prev_gap"] == "1"

    assert features[1]["mora"] == "ち"
    assert features[1]["mora_pos_in_token"] == "LAST"
    assert features[1]["is_a_type_nucleus"] == "1"
    assert features[1]["prev_gap"] == "0"

    # Long token after skipped punctuation: prev_gap='1', token_mora_len='8+', index clamp='7+'.
    long_start = features[2]
    assert long_start["prev_gap"] == "1"
    assert long_start["token_mora_len"] == "8+"
    assert long_start["mora_index_from_start"] == "0"
    assert long_start["mora_index_from_end"] == "7+"
    assert long_start["script_type"] == "KATAKANA"
    assert long_start["a_type_primary"] == "9"
    assert long_start["a_type_raw"] == "9,0"

    long_end = features[10]
    assert long_end["mora_index_from_start"] == "7+"
    assert long_end["mora_index_from_end"] == "0"
    assert long_end["mora_pos_in_token"] == "LAST"

    # Last token after UTF-16 offset gap (12 != 14).
    wa = features[11]
    assert wa["mora"] == "は"
    assert wa["mora_pos_in_token"] == "SINGLE"
    assert wa["is_a_type_nucleus"] == "*"
    assert wa["prev_gap"] == "1"


def test_unknown_pure_kana_token_falls_back_to_surface_reading() -> None:
    tokens = [
        UniDicToken("ミデアムレア", "ミデアムレア", "ミデアムレア", "", "", "名詞", "普通名詞", "*", "*", "*", "*", "*", "*", "*", 0, is_unknown=True),
        UniDicToken("に", "に", "に", "ニ", "ニ", "助詞", "格助詞", "*", "*", "*", "*", "*", "名詞%F1", "*", 6),
    ]
    features, token_indices = extract_mora_features(tokens)
    assert [row["mora"] for row in features] == ["み", "で", "あ", "む", "れ", "あ", "に"]
    assert token_indices == [0, 0, 0, 0, 0, 0, 1]
    assert features[0]["script_type"] == "KATAKANA"
    assert features[0]["a_type_primary"] == "*"
    assert features[6]["prev_gap"] == "0"
