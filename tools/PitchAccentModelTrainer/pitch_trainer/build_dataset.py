"""CLI entrypoint to build the complete UniDic 3.1.0 pitch-accent training and evaluation datasets."""

from __future__ import annotations

import argparse
import json
import random
from dataclasses import asdict
from pathlib import Path
from typing import Mapping, Sequence

from .feature_schema import SCHEMA_VERSION, write_feature_schema
from .galgame_extractor import (
    NARCISSU_PINNED_COMMIT,
    NARCISSU_REPO,
    extract_galgame_pool,
    fetch_narcissu_scripts,
    select_galgame_eval_subset,
)
from .jsut_parser import (
    JSUT_COMMIT,
    JSUT_REPO,
    AlignedUtterance,
    build_aligned_jsut_dataset,
    fetch_jsut_label_files,
)
from .kana import build_pattern, format_pattern
from .kanjium_extractor import CompoundSample, extract_kanjium_compounds
from .unidic import UniDicTokenizer

DEFAULT_TRAINER_ROOT = Path(__file__).resolve().parent.parent
DEFAULT_REPO_ROOT = DEFAULT_TRAINER_ROOT.parent.parent
DEFAULT_PITCH_DB = DEFAULT_REPO_ROOT / "src" / "KotobaSenpai.App" / "Assets" / "Dictionary" / "pitch-accent.db"


def _write_jsonl(path: Path, records: Sequence[dict[str, object]]) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    with path.open("w", encoding="utf-8", newline="\n") as handle:
        for record in records:
            handle.write(json.dumps(record, ensure_ascii=False) + "\n")


def split_jsut_utterances(
    utterances: Sequence[AlignedUtterance],
    seed: int = 42,
) -> dict[str, list[AlignedUtterance]]:
    """Deterministically split deduplicated utterances into 80/10/5/5 zero-leakage partitions."""
    # Group by normalized text so duplicate texts never cross splits.
    groups: dict[str, list[AlignedUtterance]] = {}
    for utt in utterances:
        groups.setdefault(utt.normalized_text, []).append(utt)

    keys = sorted(groups.keys())
    rng = random.Random(seed)
    rng.shuffle(keys)

    total = len(keys)
    train_end = int(total * 0.80)
    val_end = int(total * 0.90)
    test_end = int(total * 0.95)

    def collect(slice_keys: Sequence[str]) -> list[AlignedUtterance]:
        items: list[AlignedUtterance] = []
        for key in slice_keys:
            items.extend(groups[key])
        return items

    return {
        "train": collect(keys[:train_end]),
        "val": collect(keys[train_end:val_end]),
        "test": collect(keys[val_end:test_end]),
        "golden_calibration": collect(keys[test_end:]),
    }


def assert_zero_jsut_leakage(splits: dict[str, list[AlignedUtterance]]) -> None:
    """Assert pairwise zero normalized-text overlap across all JSUT splits."""
    names = list(splits.keys())
    sets = {name: {u.normalized_text for u in items} for name, items in splits.items()}
    for i in range(len(names)):
        for j in range(i + 1, len(names)):
            overlap = sets[names[i]] & sets[names[j]]
            if overlap:
                raise AssertionError(
                    f"Data leakage detected between '{names[i]}' and '{names[j]}': {len(overlap)} overlapping texts"
                )


def collect_exclusion_keys(
    utterances: Sequence[AlignedUtterance],
) -> tuple[set[tuple[str, str]], set[tuple[str, ...]]]:
    """Collect (surface, reading) and token signatures from held-out splits to filter Kanjium compounds."""
    surface_readings: set[tuple[str, str]] = set()
    token_signatures: set[tuple[str, ...]] = set()
    for utt in utterances:
        tokens = utt.tokens
        for n in range(2, min(10, len(tokens) + 1)):
            for start in range(0, len(tokens) - n + 1):
                window = tokens[start : start + n]
                surface = "".join(t["surface"] for t in window)
                reading = "".join(t["reading"] for t in window)
                surface_readings.add((surface, reading))
                token_signatures.add(tuple(f"{t['surface']}:{t['reading']}" for t in window))
    return surface_readings, token_signatures


def split_compounds(
    compounds: Sequence[CompoundSample],
    seed: int = 42,
) -> dict[str, list[CompoundSample]]:
    """Deterministically split surface-grouped Kanjium compounds into 80/10/5/5 zero-leakage partitions."""
    groups: dict[str, list[CompoundSample]] = {}
    for sample in compounds:
        groups.setdefault(sample.surface, []).append(sample)

    keys = sorted(groups.keys())
    rng = random.Random(seed + 1000)
    rng.shuffle(keys)

    total = len(keys)
    train_end = int(total * 0.80)
    val_end = int(total * 0.90)
    cal_end = int(total * 0.95)

    def collect(slice_keys: Sequence[str]) -> list[CompoundSample]:
        items: list[CompoundSample] = []
        for key in slice_keys:
            items.extend(groups[key])
        return items

    return {
        "train": collect(keys[:train_end]),
        "val": collect(keys[train_end:val_end]),
        "calibration": collect(keys[val_end:cal_end]),
        "test": collect(keys[cal_end:]),
    }


def assert_zero_compound_leakage(
    compound_splits: Mapping[str, Sequence[CompoundSample]],
    excluded_surface_readings: set[tuple[str, str]],
    excluded_token_signatures: set[tuple[str, ...]],
) -> None:
    """Assert zero overlap across compound splits and zero overlap with held-out JSUT exclusions."""
    names = list(compound_splits.keys())
    surfaces = {name: {s.surface for s in items} for name, items in compound_splits.items()}
    surface_readings = {name: {(s.surface, s.reading) for s in items} for name, items in compound_splits.items()}
    token_sigs = {name: {s.token_signature for s in items} for name, items in compound_splits.items()}

    for i in range(len(names)):
        for j in range(i + 1, len(names)):
            a, b = names[i], names[j]
            surf_overlap = surfaces[a] & surfaces[b]
            if surf_overlap:
                raise AssertionError(
                    f"Compound surface leakage between '{a}' and '{b}': {len(surf_overlap)} overlapping surfaces"
                )
            sr_overlap = surface_readings[a] & surface_readings[b]
            if sr_overlap:
                raise AssertionError(
                    f"Compound (surface, reading) leakage between '{a}' and '{b}': {len(sr_overlap)} overlapping entries"
                )
            sig_overlap = token_sigs[a] & token_sigs[b]
            if sig_overlap:
                raise AssertionError(
                    f"Compound token-signature leakage between '{a}' and '{b}': {len(sig_overlap)} overlapping signatures"
                )

    for name, items in compound_splits.items():
        sr_hits = [s for s in items if (s.surface, s.reading) in excluded_surface_readings]
        if sr_hits:
            raise AssertionError(
                f"Compound split '{name}' leaks {len(sr_hits)} (surface, reading) entries from held-out JSUT splits"
            )
        sig_hits = [s for s in items if s.token_signature in excluded_token_signatures]
        if sig_hits:
            raise AssertionError(
                f"Compound split '{name}' leaks {len(sig_hits)} token signatures from held-out JSUT splits"
            )


def _write_alignment_sample_report(
    path: Path,
    utterances: Sequence[AlignedUtterance],
    sample_count: int = 20,
    seed: int = 42,
) -> None:
    rng = random.Random(seed)
    chosen = rng.sample(list(utterances), k=min(sample_count, len(utterances)))
    lines: list[str] = [
        "# JSUT-label × UniDic 3.1.0 Alignment Sample (20 Utterances)",
        "",
        "Each entry shows the original sentence, UniDic tokens, aligned accent phrases with Tokyo contours, and count of censored (`nucleus_mask=0`) morae.",
        "",
    ]
    for idx, utt in enumerate(chosen, start=1):
        masked_count = sum(1 for m in utt.nucleus_mask if m == 0)
        tok_summary = " | ".join(
            f"{t['surface']}({t['reading']},{t['pos1']},a={t['a_type'] or '*'})" for t in utt.tokens
        )
        phrase_parts: list[str] = []
        for phrase in utt.phrases:
            reading = str(phrase["reading"])
            length = int(phrase["length"])
            pos = int(phrase["accent_position"])
            notation = format_pattern(pos, build_pattern(pos, length))
            prefix = "_ " if phrase["has_pause_before"] else ""
            phrase_parts.append(f"{prefix}{reading} {notation}")

        lines.append(f"## {idx}. `{utt.utt_id}`")
        lines.append(f"- **Text**: {utt.text}")
        lines.append(f"- **Prosody**: `{utt.symbol_str}`")
        lines.append(f"- **UniDic**: {tok_summary}")
        lines.append(f"- **Aligned phrases**: {' / '.join(phrase_parts)}")
        lines.append(f"- **Morae**: {len(utt.morae)}, **Masked (`nucleus_mask=0`)**: {masked_count}")
        lines.append("")

    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text("\n".join(lines), encoding="utf-8")


def main(argv: Sequence[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description="Build UniDic 3.1.0 pitch-accent training datasets.")
    parser.add_argument("--unidic-dir", type=Path, default=None, help="Path to UniDic 3.1.0 dicdir.")
    parser.add_argument("--pitch-db", type=Path, default=DEFAULT_PITCH_DB, help="Path to Kanjium pitch-accent.db.")
    parser.add_argument("--output-dir", type=Path, default=DEFAULT_TRAINER_ROOT / "data", help="Root data directory.")
    parser.add_argument("--schema-path", type=Path, default=DEFAULT_TRAINER_ROOT / "schemas" / "feature_schema.json")
    parser.add_argument("--seed", type=int, default=42)
    parser.add_argument("--skip-galgame", action="store_true", help="Skip downloading public Galgame scripts.")
    args = parser.parse_args(argv)

    raw_jsut_dir = args.output_dir / "raw" / "jsut-label"
    processed_dir = args.output_dir / "processed"
    processed_dir.mkdir(parents=True, exist_ok=True)

    write_feature_schema(args.schema_path)
    tokenizer = UniDicTokenizer(args.unidic_dir)

    print(f"[1/4] Fetching jsut-label ({JSUT_REPO}@{JSUT_COMMIT[:10]})...")
    jsut_files = fetch_jsut_label_files(raw_jsut_dir)
    basic_path, basic_sha = jsut_files["basic5000.yaml"]
    hira_path, hira_sha = jsut_files["hiragana.yaml"]

    print(f"[2/4] Aligning JSUT-label against UniDic ({tokenizer.dictionary_dir})...")
    aligned, drop_counts, sample_failures, aligned_via_variant = build_aligned_jsut_dataset(
        basic_path, hira_path, tokenizer
    )
    total_jsut = len(aligned) + sum(drop_counts.values())
    alignment_rate = (len(aligned) / total_jsut) if total_jsut else 0.0
    non_digit_aligned = sum(
        1 for u in aligned if not any(ch.isdigit() or ("０" <= ch <= "９") for ch in u.text)
    )
    # Count non-digit total directly from basic5000.yaml for exact reporting.
    import yaml

    basic_entries = yaml.safe_load(basic_path.read_text(encoding="utf-8"))
    non_digit_total = sum(
        1
        for entry in basic_entries.values()
        if isinstance(entry, dict)
        and not any(ch.isdigit() or ("０" <= ch <= "９") for ch in str(entry.get("text_level0", "")))
    )
    non_digit_rate = (non_digit_aligned / non_digit_total) if non_digit_total else 0.0

    splits = split_jsut_utterances(aligned, seed=args.seed)
    assert_zero_jsut_leakage(splits)

    for split_name, items in splits.items():
        _write_jsonl(processed_dir / f"{'golden_calibration' if split_name == 'golden_calibration' else 'jsut_' + split_name}.jsonl", [asdict(item) for item in items])

    _write_alignment_sample_report(processed_dir / "alignment_sample_20.md", aligned, sample_count=20, seed=args.seed)

    print(f"[3/4] Extracting Kanjium multi-token compounds from {args.pitch_db}...")
    held_out_jsut = splits["val"] + splits["test"] + splits["golden_calibration"]
    excl_sr, excl_sig = collect_exclusion_keys(held_out_jsut)
    compounds, compound_stats = extract_kanjium_compounds(
        args.pitch_db,
        tokenizer,
        excluded_surface_readings=excl_sr,
        excluded_token_signatures=excl_sig,
    )
    comp_splits = split_compounds(compounds, seed=args.seed)
    assert_zero_compound_leakage(comp_splits, excl_sr, excl_sig)

    def serialize_compound(sample: CompoundSample) -> dict[str, object]:
        data = asdict(sample)
        data.pop("token_signature", None)
        return data

    _write_jsonl(processed_dir / "kanjium_compounds_train.jsonl", [serialize_compound(c) for c in comp_splits["train"]])
    _write_jsonl(processed_dir / "kanjium_compounds_val.jsonl", [serialize_compound(c) for c in comp_splits["val"]])
    _write_jsonl(processed_dir / "kanjium_compounds_cal.jsonl", [serialize_compound(c) for c in comp_splits["calibration"]])
    _write_jsonl(processed_dir / "kanjium_compounds_test.jsonl", [serialize_compound(c) for c in comp_splits["test"]])

    galgame_info: dict[str, object] = {"skipped": True}
    if not args.skip_galgame:
        print(f"[4/4] Fetching public Galgame scripts ({NARCISSU_REPO})...")
        raw_gal_dir = args.output_dir / "raw" / "galgame"
        script_files = fetch_narcissu_scripts(raw_gal_dir, commit=NARCISSU_PINNED_COMMIT)
        pool = extract_galgame_pool([p for p, _ in script_files.values()])
        eval_150 = select_galgame_eval_subset(pool, tokenizer, target_count=150, seed=args.seed)
        _write_jsonl(processed_dir / "galgame_dialogue_pool.jsonl", [{"text": line, "source": "Narcissu_Steam"} for line in pool])
        _write_jsonl(processed_dir / "galgame_eval_150.jsonl", [asdict(rec) for rec in eval_150])

        category_counts: dict[str, int] = {}
        for rec in eval_150:
            for cat in rec.categories:
                category_counts[cat] = category_counts.get(cat, 0) + 1

        galgame_info = {
            "skipped": False,
            "repo": NARCISSU_REPO,
            "ref": NARCISSU_PINNED_COMMIT,
            "files_sha256": {name: sha for name, (_, sha) in script_files.items()},
            "pool_count": len(pool),
            "eval_150_count": len(eval_150),
            "eval_150_categories": dict(sorted(category_counts.items())),
            "labeled": False,
            "metric_kind": "unlabeled_acceptance_rate_only",
        }

    manifest = {
        "schema_version": SCHEMA_VERSION,
        "seed": args.seed,
        "unidic_dir": str(tokenizer.dictionary_dir),
        "jsut_label": {
            "repo": JSUT_REPO,
            "commit": JSUT_COMMIT,
            "files_sha256": {
                "basic5000.yaml": basic_sha,
                "hiragana.yaml": hira_sha,
            },
            "total_utterances": total_jsut,
            "aligned_utterances": len(aligned),
            "aligned_via_variant_fallback": aligned_via_variant,
            "dropped_utterances": sum(drop_counts.values()),
            "alignment_rate": round(alignment_rate, 6),
            "non_digit_total": non_digit_total,
            "non_digit_aligned": non_digit_aligned,
            "non_digit_alignment_rate": round(non_digit_rate, 6),
            "drop_reasons": dict(drop_counts.most_common()),
            "sample_failures": [asdict(f) for f in sample_failures[:15]],
            "masked_final_morae": sum(
                sum(1 for m in u.nucleus_mask if m == 0) for u in aligned
            ),
            "splits": {name: len(items) for name, items in splits.items()},
            "zero_leakage_verified": True,
        },
        "kanjium_compounds": {
            "pitch_db": str(args.pitch_db),
            "stats": compound_stats,
            "excluded_jsut_splits": ["val", "test", "golden_calibration"],
            "splits": {name: len(items) for name, items in comp_splits.items()},
            "zero_leakage_verified": True,
        },
        "galgame_benchmark": galgame_info,
    }
    manifest_path = processed_dir / "dataset_manifest.json"
    manifest_path.write_text(json.dumps(manifest, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")

    print(
        f"Done! JSUT aligned: {len(aligned)}/{total_jsut} ({alignment_rate * 100:.2f}%, "
        f"non-digit {non_digit_aligned}/{non_digit_total} = {non_digit_rate * 100:.2f}%, "
        f"variant_fallback={aligned_via_variant}), "
        f"compounds: {len(compounds)} (train={len(comp_splits['train'])}, val={len(comp_splits['val'])}, "
        f"cal={len(comp_splits['calibration'])}, test={len(comp_splits['test'])}), "
        f"manifest: {manifest_path}"
    )
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
