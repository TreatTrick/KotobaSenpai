"""Frozen 19-feature categorical mora schema shared between Python training and C# inference."""

from __future__ import annotations

import json
from dataclasses import dataclass
from pathlib import Path
from typing import Sequence

from .kana import (
    classify_script,
    is_devoiced_vowel,
    is_hiragana_reading,
    is_special_mora,
    parse_accent_position,
    split_morae,
    to_hiragana,
)
from .unidic import UniDicToken

SCHEMA_VERSION = 1

SKIPPED_POS1 = frozenset({"補助記号", "記号", "空白"})

FEATURE_NAMES: tuple[str, ...] = (
    "mora",
    "pos1",
    "pos2",
    "pos3",
    "c_type",
    "c_form",
    "a_type_primary",
    "a_type_raw",
    "a_con_type",
    "a_mod_type",
    "mora_pos_in_token",
    "mora_index_from_start",
    "mora_index_from_end",
    "token_mora_len",
    "is_a_type_nucleus",
    "is_special_mora",
    "is_devoiced",
    "script_type",
    "prev_gap",
)

FEATURE_DESCRIPTIONS: dict[str, str] = {
    "mora": "Hiragana mora string from PitchAccent.SplitMorae(Kana.ToHiragana(reading)).",
    "pos1": "UniDic pos1 (f[0]), normalized to '*' if empty.",
    "pos2": "UniDic pos2 (f[1]), normalized to '*' if empty.",
    "pos3": "UniDic pos3 (f[2]), normalized to '*' if empty.",
    "c_type": "UniDic conjugation type cType (f[4]), normalized to '*' if empty.",
    "c_form": "UniDic conjugation form cForm (f[5]), normalized to '*' if empty.",
    "a_type_primary": "First valid integer accent position from ParsePosition(aType, hiragana_reading), or '*'.",
    "a_type_raw": "Raw UniDic aType string (f[24]), normalized to '*' if empty.",
    "a_con_type": "UniDic aConType rule string (f[25]), normalized to '*' if empty.",
    "a_mod_type": "UniDic aModType rule string (f[26]), normalized to '*' if empty.",
    "mora_pos_in_token": "SINGLE if len==1, FIRST if idx==0, LAST if idx==len-1, else MIDDLE.",
    "mora_index_from_start": "0-based mora index within token: '0'..'6' or '7+' for >= 7.",
    "mora_index_from_end": "Distance from token end mora: '0'..'6' or '7+' for >= 7.",
    "token_mora_len": "Token mora count: '1'..'7' or '8+' for >= 8.",
    "is_a_type_nucleus": "'*' if a_type_primary=='*', 'H' if primary==0 (heiban), '1' if primary==idx+1, else '0'.",
    "is_special_mora": "'1' if IsSpecialMora(mora) (っ/ん/ー/ッ/ン) else '0'.",
    "is_devoiced": "'1' if IsDevoicedVowel(sentence_morae, global_mora_index) else '0'.",
    "script_type": "Token surface script class: KANJI, HIRAGANA, KATAKANA, DIGIT, MIXED, or OTHER.",
    "prev_gap": "'1' on first sentence mora or when a skipped token or UTF-16 offset gap preceded this token; else '0'.",
}


@dataclass(frozen=True)
class MoraExtraction:
    """Extracted mora sequence, feature dicts, and index maps back to kept UniDic tokens."""

    morae: list[str]
    features: list[dict[str, str]]
    mora_token_indices: list[int]
    kept_tokens: list[UniDicToken]
    kept_readings: list[str]


def normalize_unidic_field(value: str | None) -> str:
    """Normalize empty, whitespace, None, or '*' UniDic string fields to '*'."""
    if value is None:
        return "*"
    stripped = value.strip()
    return stripped if stripped and stripped != "*" else "*"


def resolve_effective_reading(token: UniDicToken) -> str:
    """Resolve a token's effective hiragana reading, falling back to pure-kana surface when UniDic omits it."""
    if token.pos1 in SKIPPED_POS1:
        return ""
    reading = to_hiragana(token.reading)
    if is_hiragana_reading(reading) and len(split_morae(reading)) > 0:
        return reading
    if token.reading.strip() in ("", "*"):
        surface_hira = to_hiragana(token.surface)
        if is_hiragana_reading(surface_hira) and len(split_morae(surface_hira)) > 0:
            return surface_hira
    return ""


def is_kept_token(token: UniDicToken) -> bool:
    """Return True if a token contributes hiragana morae to the feature sequence."""
    return bool(resolve_effective_reading(token))


def _clamp_index(value: int) -> str:
    return "7+" if value >= 7 else str(value)


def _clamp_token_len(value: int) -> str:
    return "8+" if value >= 8 else str(value)


def _mora_position(index: int, length: int) -> str:
    if length == 1:
        return "SINGLE"
    if index == 0:
        return "FIRST"
    if index == length - 1:
        return "LAST"
    return "MIDDLE"


def extract_mora_sequence(tokens: Sequence[UniDicToken]) -> MoraExtraction:
    """Extract the frozen 19-feature mora sequence and token alignment metadata."""
    kept_tokens: list[UniDicToken] = []
    kept_readings: list[str] = []
    token_morae_list: list[list[str]] = []
    token_prev_gaps: list[bool] = []
    flat_morae: list[str] = []
    mora_token_indices: list[int] = []

    previous_end_offset: int | None = None
    saw_skipped = False
    for token in tokens:
        reading = resolve_effective_reading(token)
        if not reading:
            saw_skipped = True
            continue

        morae = split_morae(reading)
        has_gap = (
            previous_end_offset is None
            or saw_skipped
            or previous_end_offset != token.start_offset
        )

        kept_index = len(kept_tokens)
        kept_tokens.append(token)
        kept_readings.append(reading)
        token_morae_list.append(morae)
        token_prev_gaps.append(has_gap)
        flat_morae.extend(morae)
        mora_token_indices.extend([kept_index] * len(morae))

        previous_end_offset = token.start_offset + token.utf16_length()
        saw_skipped = False

    features: list[dict[str, str]] = []
    global_index = 0
    for token, reading, morae, has_gap in zip(
        kept_tokens, kept_readings, token_morae_list, token_prev_gaps, strict=True
    ):
        pos1 = normalize_unidic_field(token.pos1)
        pos2 = normalize_unidic_field(token.pos2)
        pos3 = normalize_unidic_field(token.pos3)
        c_type = normalize_unidic_field(token.c_type)
        c_form = normalize_unidic_field(token.c_form)
        a_type_raw = normalize_unidic_field(token.a_type)
        primary_pos = parse_accent_position(token.a_type, reading)
        a_type_primary = "*" if primary_pos is None else str(primary_pos)
        a_con_type = normalize_unidic_field(token.a_con_type)
        a_mod_type = normalize_unidic_field(token.a_mod_type)
        token_len = len(morae)
        token_len_feat = _clamp_token_len(token_len)
        script = classify_script(token.surface)

        for local_index, mora in enumerate(morae):
            if primary_pos is None:
                is_nucleus = "*"
            elif primary_pos == 0:
                is_nucleus = "H"
            elif primary_pos == local_index + 1:
                is_nucleus = "1"
            else:
                is_nucleus = "0"

            features.append(
                {
                    "mora": mora,
                    "pos1": pos1,
                    "pos2": pos2,
                    "pos3": pos3,
                    "c_type": c_type,
                    "c_form": c_form,
                    "a_type_primary": a_type_primary,
                    "a_type_raw": a_type_raw,
                    "a_con_type": a_con_type,
                    "a_mod_type": a_mod_type,
                    "mora_pos_in_token": _mora_position(local_index, token_len),
                    "mora_index_from_start": _clamp_index(local_index),
                    "mora_index_from_end": _clamp_index(token_len - 1 - local_index),
                    "token_mora_len": token_len_feat,
                    "is_a_type_nucleus": is_nucleus,
                    "is_special_mora": "1" if is_special_mora(mora) else "0",
                    "is_devoiced": "1" if is_devoiced_vowel(flat_morae, global_index) else "0",
                    "script_type": script,
                    "prev_gap": "1" if (local_index == 0 and has_gap) else "0",
                }
            )
            global_index += 1

    return MoraExtraction(
        morae=flat_morae,
        features=features,
        mora_token_indices=mora_token_indices,
        kept_tokens=kept_tokens,
        kept_readings=kept_readings,
    )


def extract_mora_features(tokens: Sequence[UniDicToken]) -> tuple[list[dict[str, str]], list[int]]:
    """Return (per-mora feature dicts, parallel kept-token indices)."""
    extraction = extract_mora_sequence(tokens)
    return extraction.features, extraction.mora_token_indices


def build_schema_document() -> dict[str, object]:
    """Build the canonical JSON schema document consumed by training and C# runtime code."""
    return {
        "schema_version": SCHEMA_VERSION,
        "feature_count": len(FEATURE_NAMES),
        "features": list(FEATURE_NAMES),
        "skipped_pos1": sorted(SKIPPED_POS1),
        "special_tokens": {
            "pad": "<PAD>",
            "unk": "<UNK>",
            "missing_unidic_field": "*",
        },
        "normalization": {
            "missing_field_value": "*",
            "unknown_kana_surface_fallback": True,
            "mora_index_clamp": "7+",
            "token_mora_len_clamp": "8+",
            "mora_pos_values": ["SINGLE", "FIRST", "MIDDLE", "LAST"],
            "is_a_type_nucleus_values": ["*", "H", "0", "1"],
            "script_type_values": ["KANJI", "HIRAGANA", "KATAKANA", "DIGIT", "MIXED", "OTHER"],
            "binary_values": ["0", "1"],
        },
        "labels": {
            "boundary": "1 at the first mora of an accentual phrase, else 0",
            "nucleus": "1 at the mora immediately before the pitch drop (↓), else 0",
            "nucleus_mask": "1 when nucleus target is observable; 0 on final content-word mora of no-drop JSUT phrases",
        },
        "descriptions": FEATURE_DESCRIPTIONS,
    }


def write_feature_schema(path: Path) -> None:
    """Serialize the canonical feature schema JSON."""
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(
        json.dumps(build_schema_document(), ensure_ascii=False, indent=2) + "\n",
        encoding="utf-8",
    )
