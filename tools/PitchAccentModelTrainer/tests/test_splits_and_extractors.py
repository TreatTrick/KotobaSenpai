"""Tests for deterministic zero-leakage splits, Kanjium extraction, and NScripter cleaning."""

from __future__ import annotations

import sqlite3
from pathlib import Path

from pitch_trainer.build_dataset import (
    assert_zero_jsut_leakage,
    collect_exclusion_keys,
    split_jsut_utterances,
)
from pitch_trainer.galgame_extractor import clean_nscripter_line, extract_galgame_pool
from pitch_trainer.jsut_parser import AlignedUtterance
from pitch_trainer.kanjium_extractor import extract_kanjium_compounds
from pitch_trainer.unidic import UniDicToken


def _make_utt(utt_id: str, text: str) -> AlignedUtterance:
    return AlignedUtterance(
        utt_id=utt_id,
        text=text,
        normalized_text=text.replace(" ", ""),
        symbol_str="^あ$",
        morae=["あ"],
        features=[{}],
        mora_token_indices=[0],
        tokens=[{"surface": "東京", "reading": "とうきょう"}, {"surface": "駅", "reading": "えき"}],
        boundary=[1],
        nucleus=[0],
        nucleus_mask=[1],
        phrases=[],
    )


def test_jsut_splits_are_deterministic_and_zero_leakage() -> None:
    utts = [_make_utt(f"U{i:03d}", f"テスト文{i}") for i in range(40)]
    # Add a duplicate text with whitespace variation; must stay inside the same split.
    utts.append(_make_utt("U_DUP", "テスト文 5"))

    splits_a = split_jsut_utterances(utts, seed=42)
    splits_b = split_jsut_utterances(utts, seed=42)
    assert_zero_jsut_leakage(splits_a)
    for name in ("train", "val", "test", "golden_calibration"):
        assert [u.utt_id for u in splits_a[name]] == [u.utt_id for u in splits_b[name]]

    import pytest

    leaking = dict(splits_a)
    leaking["val"] = list(splits_a["val"]) + [splits_a["train"][0]]
    with pytest.raises(AssertionError, match="Data leakage"):
        assert_zero_jsut_leakage(leaking)


def test_corrupted_cached_files_fail_sha256_verification(tmp_path: Path) -> None:
    import pytest

    from pitch_trainer.galgame_extractor import fetch_narcissu_scripts
    from pitch_trainer.jsut_parser import fetch_jsut_label_files

    jsut_dir = tmp_path / "jsut"
    jsut_dir.mkdir()
    (jsut_dir / "basic5000.yaml").write_text("corrupted", encoding="utf-8")
    (jsut_dir / "hiragana.yaml").write_text("corrupted", encoding="utf-8")
    with pytest.raises(ValueError, match="SHA-256 mismatch"):
        fetch_jsut_label_files(jsut_dir)

    gal_dir = tmp_path / "gal"
    gal_dir.mkdir()
    (gal_dir / "0.utf").write_text("corrupted", encoding="utf-8")
    (gal_dir / "1.utf").write_text("corrupted", encoding="utf-8")
    with pytest.raises(ValueError, match="SHA-256 mismatch"):
        fetch_narcissu_scripts(gal_dir)


def test_kanjium_extractor_filters_single_tokens_mismatches_and_leakage(tmp_path: Path) -> None:
    db_path = tmp_path / "pitch.db"
    conn = sqlite3.connect(str(db_path))
    conn.execute("CREATE TABLE entries (surface TEXT, reading TEXT, positions TEXT)")
    conn.executemany(
        "INSERT INTO entries VALUES (?, ?, ?)",
        [
            ("花", "はな", "2"),  # single token -> skip
            ("東京駅", "とうきょうえき", "5"),  # multi-token, matches held-out test -> skip leakage
            ("日本橋", "にほんはし", "3"),  # multi-token, valid -> keep
            ("誤読語", "ごどく", "1"),  # reading mismatch -> skip
            ("中・点", "なかてん", "1"),  # contains skipped punctuation -> skip
        ],
    )
    conn.commit()
    conn.close()

    class FakeTokenizer:
        def tokenize(self, text: str) -> list[UniDicToken]:
            mapping = {
                "花": [UniDicToken("花", "花", "花", "ハナ", "ハナ", "名詞", "普通名詞", "*", "*", "*", "*", "2", "*", "*", 0)],
                "東京駅": [
                    UniDicToken("東京", "東京", "東京", "トウキョウ", "トーキョー", "名詞", "固有名詞", "*", "*", "*", "*", "0", "*", "*", 0),
                    UniDicToken("駅", "駅", "駅", "エキ", "エキ", "名詞", "普通名詞", "*", "*", "*", "*", "1", "*", "*", 2),
                ],
                "日本橋": [
                    UniDicToken("日本", "日本", "日本", "ニホン", "ニホン", "名詞", "固有名詞", "*", "*", "*", "*", "2", "*", "*", 0),
                    UniDicToken("橋", "橋", "橋", "ハシ", "バシ", "名詞", "普通名詞", "*", "*", "*", "*", "2", "*", "*", 2),
                ],
                "誤読語": [
                    UniDicToken("誤読", "誤読", "誤読", "ゴドク", "ゴドク", "名詞", "普通名詞", "*", "*", "*", "*", "0", "*", "*", 0),
                    UniDicToken("語", "語", "語", "ゴ", "ゴ", "名詞", "接尾辞", "*", "*", "*", "*", "1", "*", "*", 2),
                ],
                "中・点": [
                    UniDicToken("中", "中", "中", "ナカ", "ナカ", "名詞", "普通名詞", "*", "*", "*", "*", "1", "*", "*", 0),
                    UniDicToken("・", "・", "・", "*", "*", "補助記号", "一般", "*", "*", "*", "*", "*", "*", "*", 1),
                    UniDicToken("点", "点", "点", "テン", "テン", "名詞", "普通名詞", "*", "*", "*", "*", "0", "*", "*", 2),
                ],
            }
            return mapping[text]

    held_out = [_make_utt("H1", "東京駅へ行く")]
    excl_sr, excl_sig = collect_exclusion_keys(held_out)

    samples, stats = extract_kanjium_compounds(db_path, FakeTokenizer(), excl_sr, excl_sig)  # type: ignore[arg-type]
    assert stats["kept"] == 1
    assert stats["skipped_single_token"] == 1
    assert stats["skipped_leakage"] == 1
    assert stats["skipped_reading_mismatch"] == 2
    assert samples[0].surface == "日本橋"
    assert samples[0].accent_position == 3
    assert samples[0].boundary == [1, 0, 0, 0, 0]
    assert samples[0].nucleus == [0, 0, 1, 0, 0]


def test_nscripter_line_cleaner_strips_markup_and_deduplicates(tmp_path: Path) -> None:
    assert clean_nscripter_line("numalias sys_vol_voice,333\t;ボイスボリューム") == []
    assert clean_nscripter_line(";日本語のコメント行です。") == []
    assert clean_nscripter_line("bg \"img01.png\",1") == []
    assert clean_nscripter_line("^~c7~わたしはそれに乗り込むと…^@^最上階のボタンを押す。\\") == [
        "わたしはそれに乗り込むと…最上階のボタンを押す。"
    ]
    assert clean_nscripter_line("短い") == []

    script = tmp_path / "0.utf"
    script.write_text(
        "\n".join(
            [
                "^~c7~今日はいい天気だね。\\",
                "^~c7~今日はいい天気だね。\\",
                "mov %0,1",
                "^~c7~一緒に海を見に行こうよ！@",
            ]
        ),
        encoding="utf-8",
    )
    pool = extract_galgame_pool([script])
    assert pool == ["今日はいい天気だね。", "一緒に海を見に行こうよ！"]
