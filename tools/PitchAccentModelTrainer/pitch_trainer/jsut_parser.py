"""Pinned download, strict prosodic parsing, and UniDic mora alignment for sarulab-speech/jsut-label."""

from __future__ import annotations

import hashlib
import urllib.request
from collections import Counter
from dataclasses import dataclass
from pathlib import Path
from typing import Sequence

import yaml

from .feature_schema import extract_mora_sequence
from .kana import is_hiragana_reading, split_morae, to_hiragana
from .unidic import UniDicToken, UniDicTokenizer

JSUT_REPO = "sarulab-speech/jsut-label"
JSUT_COMMIT = "1978271ca6212e1ea742da8f149160f5679e8971"
JSUT_BASIC5000_URL = (
    f"https://raw.githubusercontent.com/{JSUT_REPO}/{JSUT_COMMIT}/text_kana/basic5000.yaml"
)
JSUT_HIRAGANA_URL = (
    f"https://raw.githubusercontent.com/{JSUT_REPO}/{JSUT_COMMIT}/e2e_symbol/hiragana.yaml"
)

# Pinned SHA-256 checksums for commit 1978271ca6212e1ea742da8f149160f5679e8971.
JSUT_PINNED_SHA256: dict[str, str] = {
    "basic5000.yaml": "9879F4157F057630E095D6397A10ECBD7B459231B5EB009B7F64A4E7C8CAEF70",
    "hiragana.yaml": "00D0F3A123302A2C4F27B3C968347DD57D6009AC5DE448E9B487C16A6CE091EA",
}

_EQUIVALENT_KANA_PAIRS = frozenset(
    {
        ("は", "わ"), ("わ", "は"),
        ("へ", "え"), ("え", "へ"),
        ("を", "お"), ("お", "を"),
        ("ぢ", "じ"), ("じ", "ぢ"),
        ("づ", "ず"), ("ず", "づ"),
        ("ゐ", "い"), ("い", "ゐ"),
        ("ゑ", "え"), ("え", "ゑ"),
    }
)

_VOICING_EQUIVALENT_GROUPS: tuple[tuple[str, ...], ...] = (
    ("か", "が"), ("き", "ぎ"), ("く", "ぐ"), ("け", "げ"), ("こ", "ご"),
    ("さ", "ざ"), ("し", "じ"), ("す", "ず"), ("せ", "ぜ"), ("そ", "ぞ"),
    ("た", "だ"), ("ち", "ぢ"), ("つ", "づ"), ("て", "で"), ("と", "ど"),
    ("は", "ば", "ぱ"), ("ひ", "び", "ぴ"), ("ふ", "ぶ", "ぷ"), ("へ", "べ", "ぺ"), ("ほ", "ぼ", "ぽ"),
    ("きゃ", "ぎゃ"), ("きゅ", "ぎゅ"), ("きょ", "ぎょ"),
    ("しゃ", "じゃ"), ("しゅ", "じゅ"), ("しょ", "じょ"),
    ("ちゃ", "ぢゃ"), ("ちゅ", "ぢゅ"), ("ちょ", "ぢょ"),
    ("ひゃ", "びゃ", "ぴゃ"), ("ひゅ", "びゅ", "ぴゅ"), ("ひょ", "びょ", "ぴょ"),
)
_RENDAKU_PAIRS: frozenset[tuple[str, str]] = frozenset(
    (a, b)
    for group in _VOICING_EQUIVALENT_GROUPS
    for a in group
    for b in group
    if a != b
)

_GEMINATION_SOURCE_MORAE = frozenset({"ち", "つ", "く", "き"})
_VOICELESS_FOLLOWERS = frozenset("かきくけこさしすせそたちつてとはひふへほぱぴぷぺぽっ")
_SPOKEN_VARIANT_FALLBACKS: tuple[tuple[str, str, str], ...] = (
    ("私", "ワタクシ", "わたし"),
    ("日本", "ニッポン", "にほん"),
    ("本当", "ホント", "ほんとう"),
    ("皆", "ミナ", "みんな"),
)

_VOWEL_ROW: dict[str, str] = {}
for _v, _chars in {
    "a": "あかがさざただなはばぱまやらわぁゃゎ",
    "i": "いきぎしじちぢにひびぴみりゐぃ",
    "u": "うくぐすずつづぬふぶぷむゆるぅゅゔ",
    "e": "えけげせぜてでねへべぺめれゑぇ",
    "o": "おこごそぞとどのほぼぽもよろをぉょ",
}.items():
    for _ch in _chars:
        _VOWEL_ROW[_ch] = _v

_CONTENT_EXEMPT_POS1 = frozenset({"助詞", "助動詞"})
_ALLOWED_PROSODIC_SYMBOLS = frozenset({"^", "$", "?", "_", "#", "[", "]"})


@dataclass(frozen=True)
class AccentPhraseLabel:
    """One parsed accent phrase from jsut-label e2e_symbol/hiragana.yaml."""

    morae: list[str]
    nucleus_index: int | None  # 0-based mora index before ']', or None when no drop occurs.
    has_pause_before: bool = False


@dataclass(frozen=True)
class AlignedUtterance:
    """Fully aligned JSUT utterance ready for feature serialization and splitting."""

    utt_id: str
    text: str
    normalized_text: str
    symbol_str: str
    morae: list[str]
    features: list[dict[str, str]]
    mora_token_indices: list[int]
    tokens: list[dict[str, str]]
    boundary: list[int]
    nucleus: list[int]
    nucleus_mask: list[int]
    phrases: list[dict[str, object]]
    source: str = "jsut-label"


@dataclass(frozen=True)
class AlignmentFailure:
    """Structured failure reason when an utterance is rejected fail-closed."""

    utt_id: str
    reason: str
    detail: str


def sha256_file(path: Path) -> str:
    digest = hashlib.sha256()
    with path.open("rb") as handle:
        for chunk in iter(lambda: handle.read(65536), b""):
            digest.update(chunk)
    return digest.hexdigest().upper()


def _download_with_checksum(url: str, target_path: Path, expected_sha256: str) -> str:
    target_path.parent.mkdir(parents=True, exist_ok=True)
    if target_path.is_file():
        actual = sha256_file(target_path)
        if expected_sha256 and actual != expected_sha256.upper():
            raise ValueError(
                f"SHA-256 mismatch for cached file '{target_path}': expected {expected_sha256}, got {actual}"
            )
        return actual

    tmp_path = target_path.with_suffix(target_path.suffix + ".partial")
    req = urllib.request.Request(url, headers={"User-Agent": "KotobaSenpai-PitchTrainer/0.1"})
    with urllib.request.urlopen(req, timeout=30) as response:
        data = response.read()
    tmp_path.write_bytes(data)
    actual = sha256_file(tmp_path)
    if expected_sha256 and actual != expected_sha256.upper():
        tmp_path.unlink(missing_ok=True)
        raise ValueError(
            f"SHA-256 mismatch for downloaded '{url}': expected {expected_sha256}, got {actual}"
        )
    tmp_path.replace(target_path)
    return actual


def fetch_jsut_label_files(raw_dir: Path, expected_checksums: dict[str, str] | None = None) -> dict[str, tuple[Path, str]]:
    """Download/verify basic5000.yaml and hiragana.yaml at the pinned jsut-label commit."""
    checksums = JSUT_PINNED_SHA256 if expected_checksums is None else expected_checksums
    files = {
        "basic5000.yaml": (JSUT_BASIC5000_URL, raw_dir / "basic5000.yaml"),
        "hiragana.yaml": (JSUT_HIRAGANA_URL, raw_dir / "hiragana.yaml"),
    }
    resolved: dict[str, tuple[Path, str]] = {}
    for name, (url, path) in files.items():
        actual_sha = _download_with_checksum(url, path, checksums.get(name, ""))
        resolved[name] = (path, actual_sha)
    return resolved


def parse_prosodic_hiragana(symbol_str: str) -> list[AccentPhraseLabel]:
    """Parse one jsut-label e2e_symbol/hiragana.yaml line into AccentPhraseLabel objects."""
    if not symbol_str or not symbol_str.strip():
        raise ValueError("Empty prosodic symbol string.")

    text = symbol_str.strip()
    if text.startswith("^"):
        text = text[1:]
    if text.endswith("$"):
        text = text[:-1]
    if text.endswith("?"):
        text = text[:-1]
    if not text:
        raise ValueError(f"Prosodic string contains no phrases: '{symbol_str}'")

    phrases: list[AccentPhraseLabel] = []
    raw_chunks: list[tuple[bool, str]] = []
    has_pause = False
    buf: list[str] = []
    for ch in text:
        if ch in ("#", "_"):
            if not buf:
                raise ValueError(f"Empty accent phrase in prosodic string: '{symbol_str}'")
            raw_chunks.append((has_pause, "".join(buf)))
            buf = []
            has_pause = ch == "_"
        else:
            buf.append(ch)
    if not buf:
        raise ValueError(f"Trailing phrase boundary in prosodic string: '{symbol_str}'")
    raw_chunks.append((has_pause, "".join(buf)))

    for pause_before, chunk in raw_chunks:
        # Allow a question-rise marker '?' at the end of any accent phrase (not only utterance-final).
        if chunk.endswith("?"):
            chunk = chunk[:-1]
        if not chunk:
            raise ValueError(f"Empty kana content in phrase of '{symbol_str}'")
        kana_chars: list[str] = []
        nucleus_mora_index: int | None = None
        for ch in chunk:
            if ch == "[":
                continue
            if ch == "]":
                if nucleus_mora_index is not None:
                    raise ValueError(f"Multiple ']' nucleus markers in phrase '{chunk}' of '{symbol_str}'")
                current_morae = split_morae(to_hiragana("".join(kana_chars)))
                if not current_morae:
                    raise ValueError(f"Nucleus marker ']' before first mora in '{chunk}' of '{symbol_str}'")
                nucleus_mora_index = len(current_morae) - 1
                continue
            if ch in _ALLOWED_PROSODIC_SYMBOLS:
                raise ValueError(f"Unexpected prosodic symbol '{ch}' in phrase '{chunk}' of '{symbol_str}'")

            normalized_ch = to_hiragana(ch)
            if not is_hiragana_reading(normalized_ch):
                raise ValueError(f"Unexpected character '{ch}' in prosodic phrase '{chunk}' of '{symbol_str}'")
            kana_chars.append(normalized_ch)

        morae = split_morae("".join(kana_chars))
        if not morae:
            raise ValueError(f"Empty kana content in phrase '{chunk}' of '{symbol_str}'")
        if nucleus_mora_index is not None and nucleus_mora_index >= len(morae):
            raise ValueError(f"Nucleus index out of range in phrase '{chunk}' of '{symbol_str}'")
        phrases.append(
            AccentPhraseLabel(
                morae=morae,
                nucleus_index=nucleus_mora_index,
                has_pause_before=pause_before,
            )
        )

    return phrases


def _vowel_of_mora(mora: str) -> str | None:
    if not mora:
        return None
    return _VOWEL_ROW.get(mora[-1])


def _mora_matches_long_vowel(long_side_mora: str, prev_mora: str | None) -> bool:
    if prev_mora is None:
        return False
    prev_vowel = _vowel_of_mora(prev_mora)
    if prev_vowel is None:
        return False
    if long_side_mora == "あ" and prev_vowel == "a":
        return True
    if long_side_mora == "い" and prev_vowel in ("i", "e"):
        return True
    if long_side_mora == "う" and prev_vowel in ("u", "o"):
        return True
    if long_side_mora == "え" and prev_vowel == "e":
        return True
    if long_side_mora == "お" and prev_vowel == "o":
        return True
    return False


def _is_gemination_equivalent(
    candidate: str,
    target: str,
    is_token_final: bool,
    next_target: str | None,
) -> bool:
    if not is_token_final or not next_target:
        return False
    if next_target[0] not in _VOICELESS_FOLLOWERS:
        return False
    return (
        (candidate in _GEMINATION_SOURCE_MORAE and target == "っ")
        or (target in _GEMINATION_SOURCE_MORAE and candidate == "っ")
    )


def _single_mora_equivalent(
    candidate: str,
    target: str,
    prev_target: str | None,
    prev_candidate: str | None,
    next_target: str | None = None,
    next_candidate: str | None = None,
    is_token_final: bool = False,
    token_surface: str = "",
    token_reading: str = "",
) -> bool:
    if candidate == target:
        return True
    if (candidate, target) in _EQUIVALENT_KANA_PAIRS:
        return True
    if (candidate, target) in _RENDAKU_PAIRS:
        return True
    if candidate == "ー" and _mora_matches_long_vowel(target, prev_target):
        return True
    if target == "ー" and _mora_matches_long_vowel(candidate, prev_candidate):
        return True
    # Also accept o-row + お vs o-row + う and e-row + え vs e-row + い.
    if (candidate, target) in (("う", "お"), ("お", "う")) and _vowel_of_mora(prev_target or "") == "o":
        return True
    if (candidate, target) in (("い", "え"), ("え", "い")) and _vowel_of_mora(prev_target or "") == "e":
        return True
    # Spoken いう ↔ ゆー (e.g. という ↔ とゆー).
    if (
        candidate == "い"
        and target == "ゆ"
        and next_target in ("う", "ー")
        and next_candidate in ("う", "ー")
    ):
        return True
    if (
        prev_candidate == "い"
        and prev_target == "ゆ"
        and candidate in ("う", "ー")
        and target in ("う", "ー")
    ):
        return True
    # Spoken 何 (なん ↔ なに, e.g. 何か / 何も).
    if token_surface == "何" and token_reading == "なん" and candidate == "ん" and target == "に":
        return True
    # Sino-Japanese gemination at token boundaries (e.g. 一本 いちぽん ↔ いっぽん).
    if _is_gemination_equivalent(candidate, target, is_token_final, next_target):
        return True
    return False


def _moras_equivalent(
    reading_mora: str,
    pron_mora: str,
    target_mora: str,
    prev_target: str | None,
    prev_reading: str | None,
    prev_pron: str | None,
    next_target: str | None,
    next_reading: str | None,
    next_pron: str | None,
    is_token_final: bool,
    token_surface: str,
    token_reading: str,
) -> bool:
    if _single_mora_equivalent(
        pron_mora, target_mora, prev_target, prev_pron, next_target, next_pron,
        is_token_final, token_surface, token_reading,
    ):
        return True
    if _single_mora_equivalent(
        reading_mora, target_mora, prev_target, prev_reading, next_target, next_reading,
        is_token_final, token_surface, token_reading,
    ):
        return True
    return False


def normalize_text_key(text: str) -> str:
    """Normalize text for duplicate detection across dataset splits."""
    return "".join(ch for ch in text.strip() if not ch.isspace())


def align_jsut_utterance(
    utt_id: str,
    text: str,
    symbol_str: str,
    tokens: Sequence[UniDicToken],
) -> AlignedUtterance | AlignmentFailure:
    """Align a single JSUT utterance against UniDic tokens with fail-closed validation."""
    try:
        phrases = parse_prosodic_hiragana(symbol_str)
    except ValueError as exc:
        return AlignmentFailure(utt_id, "malformed_prosody", str(exc))

    extraction = extract_mora_sequence(tokens)
    if not extraction.morae:
        return AlignmentFailure(utt_id, "empty_unidic_morae", text)

    reading_morae = extraction.morae
    pron_morae: list[str] = []
    for token, reading in zip(extraction.kept_tokens, extraction.kept_readings, strict=True):
        token_read_morae = split_morae(reading)
        raw_pron = to_hiragana(token.pron)
        if raw_pron and raw_pron != "*" and is_hiragana_reading(raw_pron):
            token_pron_morae = split_morae(raw_pron)
            if len(token_pron_morae) != len(token_read_morae):
                return AlignmentFailure(
                    utt_id,
                    "pron_reading_mora_mismatch",
                    f"token='{token.surface}' reading='{reading}' pron='{raw_pron}'",
                )
            pron_morae.extend(token_pron_morae)
        else:
            pron_morae.extend(token_read_morae)

    target_morae = [mora for phrase in phrases for mora in phrase.morae]
    if len(reading_morae) != len(target_morae):
        return AlignmentFailure(
            utt_id,
            "mora_count_mismatch",
            f"unidic={len(reading_morae)} ({''.join(reading_morae)}) vs jsut={len(target_morae)} ({''.join(target_morae)})",
        )

    for idx, (r_mora, p_mora, t_mora) in enumerate(zip(reading_morae, pron_morae, target_morae, strict=True)):
        prev_t = target_morae[idx - 1] if idx > 0 else None
        prev_r = reading_morae[idx - 1] if idx > 0 else None
        prev_p = pron_morae[idx - 1] if idx > 0 else None
        next_t = target_morae[idx + 1] if idx + 1 < len(target_morae) else None
        next_r = reading_morae[idx + 1] if idx + 1 < len(reading_morae) else None
        next_p = pron_morae[idx + 1] if idx + 1 < len(pron_morae) else None
        tok_idx = extraction.mora_token_indices[idx]
        is_token_final = (
            idx + 1 == len(extraction.mora_token_indices)
            or extraction.mora_token_indices[idx + 1] != tok_idx
        )
        tok = extraction.kept_tokens[tok_idx]
        tok_reading = extraction.kept_readings[tok_idx]
        if not _moras_equivalent(
            r_mora, p_mora, t_mora,
            prev_t, prev_r, prev_p,
            next_t, next_r, next_p,
            is_token_final, tok.surface, tok_reading,
        ):
            return AlignmentFailure(
                utt_id,
                "mora_value_mismatch",
                f"idx={idx} unidic='{r_mora}'/'{p_mora}' vs jsut='{t_mora}' in '{text}'",
            )

    total_morae = len(target_morae)
    boundary = [0] * total_morae
    nucleus = [0] * total_morae
    nucleus_mask = [1] * total_morae
    serialized_phrases: list[dict[str, object]] = []

    offset = 0
    for phrase in phrases:
        length = len(phrase.morae)
        boundary[offset] = 1
        if phrase.nucleus_index is not None:
            nucleus[offset + phrase.nucleus_index] = 1
            accent_pos = phrase.nucleus_index + 1
        else:
            accent_pos = 0
            # Phrase-final content-word odaka is acoustically unobservable in JSUT no-drop phrases.
            last_mora_index = offset + length - 1
            last_token = extraction.kept_tokens[extraction.mora_token_indices[last_mora_index]]
            if last_token.pos1 not in _CONTENT_EXEMPT_POS1:
                nucleus_mask[last_mora_index] = 0

        serialized_phrases.append(
            {
                "start": offset,
                "length": length,
                "accent_position": accent_pos,
                "has_pause_before": phrase.has_pause_before,
                "reading": "".join(phrase.morae),
            }
        )
        offset += length

    serialized_tokens = [
        {
            "surface": token.surface,
            "reading": reading,
            "pos1": token.pos1,
            "pos2": token.pos2,
            "a_type": token.a_type,
            "a_con_type": token.a_con_type,
            "a_mod_type": token.a_mod_type,
        }
        for token, reading in zip(extraction.kept_tokens, extraction.kept_readings, strict=True)
    ]

    return AlignedUtterance(
        utt_id=utt_id,
        text=text,
        normalized_text=normalize_text_key(text),
        symbol_str=symbol_str,
        morae=reading_morae,
        features=extraction.features,
        mora_token_indices=extraction.mora_token_indices,
        tokens=serialized_tokens,
        boundary=boundary,
        nucleus=nucleus,
        nucleus_mask=nucleus_mask,
        phrases=serialized_phrases,
    )


def resolve_variant_table(tokenizer: UniDicTokenizer) -> dict[tuple[str, str], UniDicToken]:
    """Build UniDic-verified reading-variant substitutions for high-frequency spoken words."""
    variants: dict[tuple[str, str], UniDicToken] = {}
    for surface, formal_reading, spoken_kana in _SPOKEN_VARIANT_FALLBACKS:
        alt_tokens = tokenizer.tokenize(spoken_kana)
        if len(alt_tokens) != 1:
            continue
        alt = alt_tokens[0]
        if alt.is_unknown or not is_hiragana_reading(to_hiragana(alt.reading)):
            continue
        variants[(surface, formal_reading)] = alt
    return variants


def apply_reading_variants(
    tokens: Sequence[UniDicToken],
    variants: dict[tuple[str, str], UniDicToken],
) -> tuple[list[UniDicToken], bool]:
    """Substitute matching tokens' reading/pron/accent metadata from UniDic-verified variants."""
    updated: list[UniDicToken] = []
    changed = False
    for token in tokens:
        alt = variants.get((token.surface, token.reading))
        if alt is None:
            updated.append(token)
            continue
        updated.append(
            UniDicToken(
                surface=token.surface,
                lemma=token.lemma,
                orth_base=token.orth_base,
                reading=alt.reading,
                pron=alt.pron,
                pos1=token.pos1,
                pos2=token.pos2,
                pos3=token.pos3,
                pos4=token.pos4,
                c_type=token.c_type,
                c_form=token.c_form,
                a_type=alt.a_type,
                a_con_type=alt.a_con_type,
                a_mod_type=alt.a_mod_type,
                start_offset=token.start_offset,
                is_unknown=token.is_unknown,
            )
        )
        changed = True
    return updated, changed


def build_aligned_jsut_dataset(
    basic5000_path: Path,
    hiragana_path: Path,
    tokenizer: UniDicTokenizer,
) -> tuple[list[AlignedUtterance], Counter[str], list[AlignmentFailure], int]:
    """Load both JSUT YAML files and align every utterance with UniDic."""
    basic_data = yaml.safe_load(basic5000_path.read_text(encoding="utf-8"))
    hira_data = yaml.safe_load(hiragana_path.read_text(encoding="utf-8"))
    if not isinstance(basic_data, dict) or not isinstance(hira_data, dict):
        raise ValueError("Expected YAML mappings in basic5000.yaml and hiragana.yaml.")

    variants = resolve_variant_table(tokenizer)
    aligned: list[AlignedUtterance] = []
    drop_counts: Counter[str] = Counter()
    sample_failures: list[AlignmentFailure] = []
    aligned_via_variant = 0

    for utt_id in sorted(basic_data.keys()):
        entry = basic_data[utt_id]
        text = entry.get("text_level0", "") if isinstance(entry, dict) else ""
        symbol_str = hira_data.get(utt_id, "")
        if not text or not symbol_str:
            drop_counts["missing_pair"] += 1
            continue

        tokens = tokenizer.tokenize(text)
        result = align_jsut_utterance(utt_id, text, symbol_str, tokens)
        if isinstance(result, AlignmentFailure) and variants:
            substituted_tokens, changed = apply_reading_variants(tokens, variants)
            if changed:
                retry = align_jsut_utterance(utt_id, text, symbol_str, substituted_tokens)
                if isinstance(retry, AlignedUtterance):
                    result = retry
                    aligned_via_variant += 1

        if isinstance(result, AlignmentFailure):
            drop_counts[result.reason] += 1
            if len(sample_failures) < 50:
                sample_failures.append(result)
            continue
        aligned.append(result)

    return aligned, drop_counts, sample_failures, aligned_via_variant
