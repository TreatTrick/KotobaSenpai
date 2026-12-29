"""ONNX opset 17 export, PyTorch parity fixture generation, latency benchmark, and Galgame eval."""

from __future__ import annotations

import json
import time
from pathlib import Path
from typing import Mapping, Sequence

import numpy as np
import onnxruntime as ort
import torch

from .decoder import decode_accent_phrases
from .feature_schema import SCHEMA_VERSION, extract_mora_sequence
from .jsut_parser import sha256_file
from .kana import format_pattern
from .metrics import compute_dataset_metrics
from .model import ModelConfig, PitchAccentNet, PitchAccentOnnxWrapper
from .unidic import UniDicTokenizer
from .vocab import FeatureVocab

PARITY_SENTENCES: tuple[str, ...] = (
    "彼は静かに頭を垂れた。",
    "彼女は踵を返して去った。",
    "木曜日、停戦会談は、何の進展もないまま終了しました。",
    "新発売のビニールテープを買った。",
    "目の前には、ナースステーション。",
    "私は学生です。",
    "食べる。",
    "食べませんでした。",
    "花",
    "鼻が赤い。",
    "スマートフォンゲームを遊ぶ。",
    "今日は、いい天気だね！",
    "「…セツミに風邪なんてひかせたら承知しないわよ」",
    "もしかしたらわたしも…笑えていたかも知れない…",
    "３０ｍほど歩くと、右手に見えてくる売店。",
    "あいうえおかきくけこ",
    "パァーン、パーン、",
    "ミデアムレアにして、ポテトをひとつ、つけてください。",
    "東京まで行く。",
    "異世界転生のライトノベル。",
)


def create_cpu_session(onnx_path: Path) -> ort.InferenceSession:
    opts = ort.SessionOptions()
    opts.graph_optimization_level = ort.GraphOptimizationLevel.ORT_ENABLE_ALL
    opts.intra_op_num_threads = 1
    opts.inter_op_num_threads = 1
    return ort.InferenceSession(str(onnx_path), sess_options=opts, providers=["CPUExecutionProvider"])


def export_onnx_model(model: PitchAccentNet, onnx_path: Path, sample_seq_len: int = 8) -> None:
    """Export single-input ONNX opset 17 model with dynamic batch and sequence dimensions."""
    onnx_path.parent.mkdir(parents=True, exist_ok=True)
    wrapper = PitchAccentOnnxWrapper(model.cpu().eval()).eval()
    num_features = len(model.vocab_sizes)
    dummy = torch.zeros((1, sample_seq_len, num_features), dtype=torch.int64)

    torch.onnx.export(
        wrapper,
        (dummy,),
        str(onnx_path),
        input_names=["feature_ids"],
        output_names=["boundary_logits", "nucleus_logits"],
        dynamic_axes={
            "feature_ids": {0: "batch", 1: "seq_len"},
            "boundary_logits": {0: "batch", 1: "seq_len"},
            "nucleus_logits": {0: "batch", 1: "seq_len"},
        },
        opset_version=17,
        dynamo=False,
    )


def _serialize_token_for_fixture(token) -> dict[str, object]:
    return {
        "surface": token.surface,
        "lemma": token.lemma,
        "orth_base": token.orth_base,
        "reading": token.reading,
        "pron": token.pron,
        "pos1": token.pos1,
        "pos2": token.pos2,
        "pos3": token.pos3,
        "pos4": token.pos4,
        "c_type": token.c_type,
        "c_form": token.c_form,
        "a_type": token.a_type,
        "a_con_type": token.a_con_type,
        "a_mod_type": token.a_mod_type,
        "start_offset": token.start_offset,
        "is_unknown": token.is_unknown,
    }


def export_and_verify(
    model: PitchAccentNet,
    vocab: FeatureVocab,
    model_config: ModelConfig,
    export_dir: Path,
    boundary_temperature: float,
    nucleus_temperature: float,
    boundary_threshold: float,
    phrase_confidence_threshold: float,
    compound_confidence_threshold: float,
    test_metrics: Mapping[str, object],
    golden_metrics: Mapping[str, object],
    compound_cal_metrics: Mapping[str, object],
    compound_test_metrics: Mapping[str, object],
    tokenizer: UniDicTokenizer | None = None,
    group_compound_confidence_threshold: float | None = None,
) -> dict[str, object]:
    """Export ONNX + vocab + config + parity fixtures and benchmark CPU latency."""
    export_dir.mkdir(parents=True, exist_ok=True)
    onnx_path = export_dir / "pitch-accent.onnx"
    vocab_path = export_dir / "vocab.json"
    config_path = export_dir / "model_config.json"
    fixtures_path = export_dir / "parity_fixtures.json"

    model.cpu().eval()
    export_onnx_model(model, onnx_path)
    vocab.save(vocab_path)

    ort_session = create_cpu_session(onnx_path)
    tok = tokenizer or UniDicTokenizer()

    fixtures: list[dict[str, object]] = []
    max_abs_diff = 0.0
    for sentence in PARITY_SENTENCES:
        tokens = tok.tokenize(sentence)
        extraction = extract_mora_sequence(tokens)
        if not extraction.features:
            continue
        feature_ids = vocab.encode_features(extraction.features)
        prev_gaps = [row["prev_gap"] for row in extraction.features]

        pt_input = torch.tensor([feature_ids], dtype=torch.int64)
        with torch.no_grad():
            pt_b, pt_n = model(pt_input, lengths=None)
        pt_b_arr = pt_b.numpy()[0]
        pt_n_arr = pt_n.numpy()[0]

        ort_b, ort_n = ort_session.run(None, {"feature_ids": np.asarray([feature_ids], dtype=np.int64)})
        ort_b_arr = ort_b[0]
        ort_n_arr = ort_n[0]

        diff_b = float(np.max(np.abs(pt_b_arr - ort_b_arr)))
        diff_n = float(np.max(np.abs(pt_n_arr - ort_n_arr)))
        max_abs_diff = max(max_abs_diff, diff_b, diff_n)

        decoded = decode_accent_phrases(
            ort_b_arr.tolist(),
            ort_n_arr.tolist(),
            prev_gaps,
            boundary_temperature=boundary_temperature,
            nucleus_temperature=nucleus_temperature,
            boundary_threshold=boundary_threshold,
        )
        fixtures.append(
            {
                "text": sentence,
                "tokens": [_serialize_token_for_fixture(t) for t in tokens],
                "morae": extraction.morae,
                "feature_ids": feature_ids,
                "prev_gaps": prev_gaps,
                "boundary_logits": [round(float(x), 7) for x in ort_b_arr.tolist()],
                "nucleus_logits": [round(float(x), 7) for x in ort_n_arr.tolist()],
                "decoded_phrases": [
                    {
                        "start": p.start,
                        "length": p.length,
                        "accent_position": p.accent_position,
                        "confidence": round(p.confidence, 7),
                        "notation": format_pattern(p.accent_position, p.high_morae),
                    }
                    for p in decoded
                ],
            }
        )

    fixtures_payload = {
        "schema_version": SCHEMA_VERSION,
        "boundary_temperature": boundary_temperature,
        "nucleus_temperature": nucleus_temperature,
        "boundary_threshold": boundary_threshold,
        "max_abs_diff_pytorch_vs_onnx": max_abs_diff,
        "fixtures": fixtures,
    }
    fixtures_path.write_text(json.dumps(fixtures_payload, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")

    # Benchmark CPU single-sentence latency on a representative 25-mora fixture.
    bench_input = np.asarray([fixtures[0]["feature_ids"]], dtype=np.int64)
    for _ in range(10):
        ort_session.run(None, {"feature_ids": bench_input})
    timings_ms: list[float] = []
    for _ in range(100):
        t0 = time.perf_counter()
        ort_session.run(None, {"feature_ids": bench_input})
        timings_ms.append((time.perf_counter() - t0) * 1000.0)
    mean_ms = float(np.mean(timings_ms))
    p95_ms = float(np.percentile(timings_ms, 95))

    onnx_sha = sha256_file(onnx_path)
    vocab_sha = sha256_file(vocab_path)
    onnx_size_mb = onnx_path.stat().st_size / (1024.0 * 1024.0)

    resolved_group_threshold = (
        min(float(compound_confidence_threshold), 0.50)
        if group_compound_confidence_threshold is None
        else float(group_compound_confidence_threshold)
    )

    config_payload = {
        "schema_version": SCHEMA_VERSION,
        "model_file": onnx_path.name,
        "vocab_file": vocab_path.name,
        "onnx_sha256": onnx_sha,
        "vocab_sha256": vocab_sha,
        "onnx_size_mb": round(onnx_size_mb, 3),
        "architecture": model_config.to_dict(),
        "boundary_temperature": boundary_temperature,
        "nucleus_temperature": nucleus_temperature,
        "boundary_threshold": boundary_threshold,
        "phrase_confidence_threshold": phrase_confidence_threshold,
        "compound_confidence_threshold": compound_confidence_threshold,
        "group_compound_confidence_threshold": round(resolved_group_threshold, 4),
        "max_abs_diff_pytorch_vs_onnx": max_abs_diff,
        "cpu_latency_mean_ms": round(mean_ms, 4),
        "cpu_latency_p95_ms": round(p95_ms, 4),
        "metrics": {
            "jsut_test": {
                k: v for k, v in test_metrics.items() if k != "coverage_precision_curve"
            },
            "golden_calibration": {
                k: v for k, v in golden_metrics.items() if k != "coverage_precision_curve"
            },
            "kanjium_compounds_cal": {
                k: v for k, v in compound_cal_metrics.items() if k != "coverage_precision_curve"
            },
            "kanjium_compounds_test": {
                k: v for k, v in compound_test_metrics.items() if k != "coverage_precision_curve"
            },
        },
        "license_notice": "Derived from sarulab-speech/jsut-label (CC BY-SA 4.0) and Kanjium (CC BY-SA 4.0).",
    }
    config_path.write_text(json.dumps(config_payload, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")

    return {
        "onnx_path": str(onnx_path),
        "onnx_size_mb": onnx_size_mb,
        "onnx_sha256": onnx_sha,
        "max_abs_diff": max_abs_diff,
        "mean_ms": mean_ms,
        "p95_ms": p95_ms,
        "fixture_count": len(fixtures),
    }


def evaluate_galgame_onnx(
    onnx_path: Path,
    vocab: FeatureVocab,
    eval_jsonl_path: Path,
    report_path: Path,
    boundary_temperature: float,
    nucleus_temperature: float,
    phrase_threshold: float,
    tokenizer: UniDicTokenizer | None = None,
) -> dict[str, object]:
    """Run exported ONNX model on public Galgame evaluation set and write report.

    When records contain gold pitch-accent labels (features, boundary, nucleus, nucleus_mask),
    computes labeled accuracy and accepted precision. Otherwise reports unlabeled acceptance rate
    and mean confidence with an explicit disclaimer that no gold labels are present.
    """
    session = create_cpu_session(onnx_path)
    records = [json.loads(line) for line in eval_jsonl_path.read_text(encoding="utf-8").splitlines() if line.strip()]
    is_labeled = bool(records) and all(
        isinstance(rec.get("features"), list)
        and isinstance(rec.get("boundary"), list)
        and isinstance(rec.get("nucleus"), list)
        and isinstance(rec.get("nucleus_mask"), list)
        for rec in records
    )

    if is_labeled:
        boundary_logits_list: list[list[float]] = []
        nucleus_logits_list: list[list[float]] = []
        for rec in records:
            feature_ids = vocab.encode_features(rec["features"])
            ort_b, ort_n = session.run(None, {"feature_ids": np.asarray([feature_ids], dtype=np.int64)})
            boundary_logits_list.append(ort_b[0].tolist())
            nucleus_logits_list.append(ort_n[0].tolist())

        metrics = compute_dataset_metrics(
            records,
            boundary_logits_list,
            nucleus_logits_list,
            boundary_temp=boundary_temperature,
            nucleus_temp=nucleus_temperature,
            thresholds=[float(phrase_threshold)],
        )
        point = metrics["coverage_precision_curve"][0]
        accepted = int(point["accepted"])
        total = int(metrics["pred_phrases"])
        acceptance_rate = float(point["coverage"])
        accepted_precision = float(point["precision"])

        lines = [
            "# Public Galgame Dialogue Evaluation Report (Labeled Gold Annotations)",
            "",
            f"- **Sentences evaluated**: {len(records)}",
            f"- **Gold phrases / Predicted phrases**: {int(metrics['gold_phrases'])} / {total}",
            f"- **Phrase Exact Acc (acoustic / strict)**: {float(metrics['phrase_exact_acc']) * 100:.2f}% / {float(metrics['phrase_strict_exact_acc']) * 100:.2f}%",
            f"- **Oracle-Boundary Nucleus Acc (acoustic / strict)**: {float(metrics['oracle_nucleus_acc']) * 100:.2f}% / {float(metrics['oracle_nucleus_strict_acc']) * 100:.2f}%",
            f"- **Boundary F1 (all / non-gap)**: {float(metrics['boundary_f1']) * 100:.2f}% / {float(metrics['boundary_nongap_f1']) * 100:.2f}%",
            f"- **Mora H/L Pitch Acc**: {float(metrics['mora_pitch_acc']) * 100:.2f}%",
            f"- **At threshold `{phrase_threshold:.2f}`**: accepted {accepted}/{total} ({acceptance_rate * 100:.2f}%), precision {accepted_precision * 100:.2f}%",
            "",
        ]
        report_path.parent.mkdir(parents=True, exist_ok=True)
        report_path.write_text("\n".join(lines), encoding="utf-8")

        return {
            "labeled": True,
            "sentences": len(records),
            "total_phrases": total,
            "accepted_phrases": accepted,
            "acceptance_rate": acceptance_rate,
            "coverage": acceptance_rate,
            "accepted_precision": accepted_precision,
            "phrase_exact_acc": float(metrics["phrase_exact_acc"]),
            "oracle_nucleus_acc": float(metrics["oracle_nucleus_acc"]),
            "mora_pitch_acc": float(metrics["mora_pitch_acc"]),
        }

    tok = tokenizer or UniDicTokenizer()
    cat_stats: dict[str, dict[str, int]] = {}
    rendered_lines: list[str] = []
    total_phrases = 0
    accepted_phrases = 0
    conf_sum = 0.0

    for idx, rec in enumerate(records):
        text = str(rec["text"])
        categories = [str(c) for c in rec.get("categories", [])]
        tokens = tok.tokenize(text)
        extraction = extract_mora_sequence(tokens)
        if not extraction.features:
            continue

        feature_ids = vocab.encode_features(extraction.features)
        prev_gaps = [row["prev_gap"] for row in extraction.features]
        ort_b, ort_n = session.run(None, {"feature_ids": np.asarray([feature_ids], dtype=np.int64)})
        phrases = decode_accent_phrases(
            ort_b[0].tolist(),
            ort_n[0].tolist(),
            prev_gaps,
            boundary_temperature=boundary_temperature,
            nucleus_temperature=nucleus_temperature,
        )

        total_phrases += len(phrases)
        sent_accepted = sum(1 for p in phrases if p.confidence >= phrase_threshold)
        accepted_phrases += sent_accepted
        conf_sum += sum(p.confidence for p in phrases)

        for cat in categories:
            bucket = cat_stats.setdefault(cat, {"total": 0, "accepted": 0})
            bucket["total"] += len(phrases)
            bucket["accepted"] += sent_accepted

        if idx < 40:
            parts: list[str] = []
            for p in phrases:
                mora_str = "".join(extraction.morae[p.start : p.start + p.length])
                mark = "✓" if p.confidence >= phrase_threshold else "?"
                parts.append(f"{mora_str} {format_pattern(p.accent_position, p.high_morae)} ({p.confidence:.2f}{mark})")
            rendered_lines.append(f"### {idx + 1}. `{rec['id']}` ({', '.join(categories)})")
            rendered_lines.append(f"- **Text**: {text}")
            rendered_lines.append(f"- **Predicted**: {' / '.join(parts)}")
            rendered_lines.append("")

    overall_cov = accepted_phrases / max(1, total_phrases)
    mean_conf = conf_sum / max(1, total_phrases)
    lines = [
        "# Public Galgame Dialogue Evaluation Report (Narcissu 150 — Unlabeled Acceptance Diagnostics)",
        "",
        "> **Note (Unlabeled Corpus)**: This evaluation set has **no gold pitch-accent annotations**. "
        "The figures below measure **unlabeled acceptance rate (coverage)** and mean model confidence only, "
        "**not** pitch-accent accuracy. True accuracy is reported strictly on held-out labeled test splits "
        "(`jsut_test.jsonl` and `kanjium_compounds_test.jsonl`).",
        "",
        f"- **Sentences evaluated**: {len(records)}",
        f"- **Total predicted phrases**: {total_phrases}",
        f"- **Mean phrase confidence**: {mean_conf:.4f}",
        f"- **Accepted phrases (unlabeled acceptance rate) at threshold `{phrase_threshold:.2f}`**: {accepted_phrases}/{total_phrases} ({overall_cov * 100:.2f}%)",
        "",
        "## Acceptance Rate by Linguistic Category (Unlabeled)",
        "",
        "| Category | Total Phrases | Accepted | Acceptance Rate (Unlabeled) |",
        "|---|---:|---:|---:|",
    ]
    for cat in sorted(cat_stats.keys()):
        st = cat_stats[cat]
        cov = st["accepted"] / max(1, st["total"])
        lines.append(f"| `{cat}` | {st['total']} | {st['accepted']} | {cov * 100:.2f}% |")

    lines.extend(["", "## Sample Predictions (First 40 Lines)", "", *rendered_lines])
    report_path.parent.mkdir(parents=True, exist_ok=True)
    report_path.write_text("\n".join(lines), encoding="utf-8")

    return {
        "labeled": False,
        "sentences": len(records),
        "total_phrases": total_phrases,
        "accepted_phrases": accepted_phrases,
        "acceptance_rate": overall_cov,
        "coverage": overall_cov,
        "mean_confidence": mean_conf,
    }
