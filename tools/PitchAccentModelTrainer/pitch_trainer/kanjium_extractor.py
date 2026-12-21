"""Extract multi-token compound accent samples from Kanjium pitch-accent.db."""

from __future__ import annotations

import sqlite3
from dataclasses import dataclass
from pathlib import Path

from .feature_schema import extract_mora_sequence
from .kana import is_hiragana_reading, parse_accent_position, split_morae, to_hiragana
from .unidic import UniDicTokenizer


@dataclass(frozen=True)
class CompoundSample:
    """Single-phrase multi-token compound accent sample derived from Kanjium."""

    surface: str
    reading: str
    accent_position: int
    morae: list[str]
    features: list[dict[str, str]]
    mora_token_indices: list[int]
    tokens: list[dict[str, str]]
    boundary: list[int]
    nucleus: list[int]
    nucleus_mask: list[int]
    token_signature: tuple[str, ...]
    source: str = "kanjium-compound"


def extract_kanjium_compounds(
    pitch_db_path: Path,
    tokenizer: UniDicTokenizer,
    excluded_surface_readings: set[tuple[str, str]] | None = None,
    excluded_token_signatures: set[tuple[str, ...]] | None = None,
    max_samples: int | None = None,
) -> tuple[list[CompoundSample], dict[str, int]]:
    """Extract multi-token compounds (>= 2 kept UniDic tokens) matching Kanjium readings."""
    if not pitch_db_path.is_file():
        raise FileNotFoundError(f"pitch-accent.db not found: {pitch_db_path}")

    excl_sr = excluded_surface_readings or set()
    excl_sig = excluded_token_signatures or set()

    stats: dict[str, int] = {
        "total_rows": 0,
        "skipped_single_token": 0,
        "skipped_reading_mismatch": 0,
        "skipped_invalid_position": 0,
        "skipped_leakage": 0,
        "kept": 0,
    }
    samples: list[CompoundSample] = []
    seen_keys: set[tuple[str, str]] = set()

    conn = sqlite3.connect(str(pitch_db_path))
    try:
        rows = conn.execute("SELECT surface, reading, positions FROM entries ORDER BY surface, reading").fetchall()
    finally:
        conn.close()

    for surface, raw_reading, raw_positions in rows:
        stats["total_rows"] += 1
        reading = to_hiragana(raw_reading)
        if not surface or not is_hiragana_reading(reading):
            stats["skipped_reading_mismatch"] += 1
            continue

        key = (surface, reading)
        if key in seen_keys:
            continue

        position = parse_accent_position(raw_positions, reading)
        if position is None:
            stats["skipped_invalid_position"] += 1
            continue

        tokens = tokenizer.tokenize(surface)
        extraction = extract_mora_sequence(tokens)
        if len(extraction.kept_tokens) < 2:
            stats["skipped_single_token"] += 1
            continue

        # Require exact whole-compound reading match and complete contiguous coverage with no gaps.
        if len(extraction.kept_tokens) != len(tokens):
            stats["skipped_reading_mismatch"] += 1
            continue
        if any(row["prev_gap"] == "1" for row in extraction.features[1:]):
            stats["skipped_reading_mismatch"] += 1
            continue
        if "".join(extraction.kept_readings) != reading:
            stats["skipped_reading_mismatch"] += 1
            continue
        if len(extraction.morae) != len(split_morae(reading)):
            stats["skipped_reading_mismatch"] += 1
            continue

        token_sig = tuple(f"{t.surface}:{r}" for t, r in zip(extraction.kept_tokens, extraction.kept_readings, strict=True))
        if key in excl_sr or token_sig in excl_sig:
            stats["skipped_leakage"] += 1
            continue

        mora_count = len(extraction.morae)
        boundary = [1] + [0] * (mora_count - 1)
        nucleus = [0] * mora_count
        if position > 0:
            nucleus[position - 1] = 1
        nucleus_mask = [1] * mora_count

        serialized_tokens = [
            {
                "surface": token.surface,
                "reading": r,
                "pos1": token.pos1,
                "pos2": token.pos2,
                "a_type": token.a_type,
                "a_con_type": token.a_con_type,
                "a_mod_type": token.a_mod_type,
            }
            for token, r in zip(extraction.kept_tokens, extraction.kept_readings, strict=True)
        ]

        seen_keys.add(key)
        samples.append(
            CompoundSample(
                surface=surface,
                reading=reading,
                accent_position=position,
                morae=extraction.morae,
                features=extraction.features,
                mora_token_indices=extraction.mora_token_indices,
                tokens=serialized_tokens,
                boundary=boundary,
                nucleus=nucleus,
                nucleus_mask=nucleus_mask,
                token_signature=token_sig,
            )
        )
        stats["kept"] += 1
        if max_samples is not None and len(samples) >= max_samples:
            break

    return samples, stats
