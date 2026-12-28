"""Tests for deterministic zero-leakage splits, Kanjium extraction, and NScripter cleaning."""

from __future__ import annotations

import sqlite3
from pathlib import Path

from pitch_trainer.build_dataset import (
    assert_zero_compound_leakage,
    assert_zero_jsut_leakage,
    collect_exclusion_keys,
    split_compounds,
    split_jsut_utterances,
)
from pitch_trainer.galgame_extractor import clean_nscripter_line, extract_galgame_pool
from pitch_trainer.jsut_parser import AlignedUtterance
from pitch_trainer.kanjium_extractor import CompoundSample, extract_kanjium_compounds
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


def _make_compound(surface: str, reading: str, sig: tuple[str, ...]) -> CompoundSample:
    return CompoundSample(
        surface=surface,
        reading=reading,
        accent_position=0,
        morae=["あ", "い"],
        features=[{}, {}],
        mora_token_indices=[0, 1],
        tokens=[],
        boundary=[1, 0],
        nucleus=[0, 0],
        nucleus_mask=[1, 1],
        token_signature=sig,
    )


def test_compound_splits_are_deterministic_surface_grouped_and_zero_leakage() -> None:
    import pytest

    compounds = [_make_compound(f"語{i}", f"ご{i}", (f"語:{i}", f"x:{i}")) for i in range(40)]
    # Add an alternate reading with the same surface; both must land in the same split.
    compounds.append(_make_compound("語5", "べつよみ", ("語:5", "y:5")))

    splits_a = split_compounds(compounds, seed=42)
    splits_b = split_compounds(compounds, seed=42)
    assert set(splits_a.keys()) == {"train", "val", "calibration", "test"}
    for name in ("train", "val", "calibration", "test"):
        assert [(c.surface, c.reading) for c in splits_a[name]] == [(c.surface, c.reading) for c in splits_b[name]]
        assert len(splits_a[name]) > 0

    assert_zero_compound_leakage(splits_a, set(), set())

    # Cross-split surface overlap must fail.
    leaking_surface = {k: list(v) for k, v in splits_a.items()}
    leaking_surface["test"].append(_make_compound(splits_a["train"][0].surface, "ちがうよみ", ("alt:1", "alt:2")))
    with pytest.raises(AssertionError, match="surface leakage"):
        assert_zero_compound_leakage(leaking_surface, set(), set())

    # Overlap with held-out JSUT val split must fail.
    jsut_val = [_make_utt("V1", "東京駅へ行く")]
    excl_sr, excl_sig = collect_exclusion_keys(jsut_val)
    leaking_val = {k: list(v) for k, v in splits_a.items()}
    leaking_val["train"].append(_make_compound("東京駅", "とうきょうえき", ("東京:とうきょう", "駅:えき")))
    with pytest.raises(AssertionError, match="held-out JSUT"):
        assert_zero_compound_leakage(leaking_val, excl_sr, excl_sig)


def test_processed_dataset_on_disk_has_zero_leakage() -> None:
    import json

    import pytest

    processed_dir = Path(__file__).resolve().parent.parent / "data" / "processed"
    manifest_path = processed_dir / "dataset_manifest.json"
    if not manifest_path.is_file():
        pytest.skip("Processed dataset has not been built yet.")

    def read_jsonl(filename: str) -> list[dict]:
        path = processed_dir / filename
        assert path.is_file(), f"Missing expected split file: {path}"
        return [json.loads(line) for line in path.read_text(encoding="utf-8").splitlines() if line.strip()]

    jsut_files = {
        "train": read_jsonl("jsut_train.jsonl"),
        "val": read_jsonl("jsut_val.jsonl"),
        "test": read_jsonl("jsut_test.jsonl"),
        "golden_calibration": read_jsonl("golden_calibration.jsonl"),
    }
    jsut_names = list(jsut_files.keys())
    jsut_sets = {n: {r["normalized_text"] for r in recs} for n, recs in jsut_files.items()}
    for i in range(len(jsut_names)):
        for j in range(i + 1, len(jsut_names)):
            assert not (jsut_sets[jsut_names[i]] & jsut_sets[jsut_names[j]])

    excl_sr: set[tuple[str, str]] = set()
    excl_sig: set[tuple[str, ...]] = set()
    for split_name in ("val", "test", "golden_calibration"):
        for rec in jsut_files[split_name]:
            tokens = rec["tokens"]
            for n in range(2, min(10, len(tokens) + 1)):
                for start in range(0, len(tokens) - n + 1):
                    window = tokens[start : start + n]
                    excl_sr.add(("".join(t["surface"] for t in window), "".join(t["reading"] for t in window)))
                    excl_sig.add(tuple(f"{t['surface']}:{t['reading']}" for t in window))

    compound_files = {
        "train": read_jsonl("kanjium_compounds_train.jsonl"),
        "val": read_jsonl("kanjium_compounds_val.jsonl"),
        "calibration": read_jsonl("kanjium_compounds_cal.jsonl"),
        "test": read_jsonl("kanjium_compounds_test.jsonl"),
    }
    comp_samples = {
        name: [
            _make_compound(
                rec["surface"],
                rec["reading"],
                tuple(f"{t['surface']}:{t['reading']}" for t in rec["tokens"]),
            )
            for rec in recs
        ]
        for name, recs in compound_files.items()
    }
    assert_zero_compound_leakage(comp_samples, excl_sr, excl_sig)


def test_galgame_eval_distinguishes_unlabeled_acceptance_from_labeled_accuracy(tmp_path: Path) -> None:
    import json

    import torch

    from pitch_trainer.export_onnx import evaluate_galgame_onnx, export_onnx_model
    from pitch_trainer.feature_schema import FEATURE_NAMES, extract_mora_sequence
    from pitch_trainer.model import ModelConfig, PitchAccentNet
    from pitch_trainer.vocab import FeatureVocab

    torch.manual_seed(3)
    vocab = FeatureVocab.build_from_records([])
    model = PitchAccentNet(vocab.vocab_sizes, ModelConfig(hidden_size=16, num_layers=1, dropout=0.0, residual=False))
    onnx_path = tmp_path / "tiny.onnx"
    export_onnx_model(model, onnx_path, sample_seq_len=4)

    class FakeTokenizer:
        def tokenize(self, _text: str) -> list[UniDicToken]:
            return [
                UniDicToken("今日", "今日", "今日", "キョウ", "キョー", "名詞", "普通名詞", "*", "*", "*", "*", "1", "*", "*", 0),
                UniDicToken("は", "は", "は", "ハ", "ワ", "助詞", "係助詞", "*", "*", "*", "*", "*", "F1", "*", 2),
            ]

    unlabeled_jsonl = tmp_path / "unlabeled.jsonl"
    unlabeled_jsonl.write_text(
        json.dumps({"id": "U1", "text": "今日は", "categories": ["particle_chain"]}, ensure_ascii=False) + "\n",
        encoding="utf-8",
    )
    unlabeled_report = tmp_path / "unlabeled_report.md"
    unlabeled_res = evaluate_galgame_onnx(
        onnx_path=onnx_path,
        vocab=vocab,
        eval_jsonl_path=unlabeled_jsonl,
        report_path=unlabeled_report,
        boundary_temperature=1.0,
        nucleus_temperature=1.0,
        phrase_threshold=0.5,
        tokenizer=FakeTokenizer(),  # type: ignore[arg-type]
    )
    assert unlabeled_res["labeled"] is False
    report_text = unlabeled_report.read_text(encoding="utf-8")
    assert "no gold pitch-accent annotations" in report_text
    assert "Acceptance Rate (Unlabeled)" in report_text

    extraction = extract_mora_sequence(FakeTokenizer().tokenize("今日は"))
    mora_count = len(extraction.features)
    labeled_jsonl = tmp_path / "labeled.jsonl"
    labeled_jsonl.write_text(
        json.dumps(
            {
                "id": "L1",
                "text": "今日は",
                "features": extraction.features,
                "boundary": [1] + [0] * (mora_count - 1),
                "nucleus": [1] + [0] * (mora_count - 1),
                "nucleus_mask": [1] * mora_count,
                "phrases": [{"start": 0, "length": mora_count, "accent_position": 1}],
            },
            ensure_ascii=False,
        )
        + "\n",
        encoding="utf-8",
    )
    labeled_report = tmp_path / "labeled_report.md"
    labeled_res = evaluate_galgame_onnx(
        onnx_path=onnx_path,
        vocab=vocab,
        eval_jsonl_path=labeled_jsonl,
        report_path=labeled_report,
        boundary_temperature=1.0,
        nucleus_temperature=1.0,
        phrase_threshold=0.5,
        tokenizer=FakeTokenizer(),  # type: ignore[arg-type]
    )
    assert labeled_res["labeled"] is True
    assert "phrase_exact_acc" in labeled_res
    assert "accepted_precision" in labeled_res
    assert "Labeled Gold Annotations" in labeled_report.read_text(encoding="utf-8")
