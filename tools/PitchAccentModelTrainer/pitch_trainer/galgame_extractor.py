"""Public Japanese visual novel (Narcissu) dialogue extraction and NScripter markup cleaning."""

from __future__ import annotations

import random
import re
from dataclasses import dataclass
from pathlib import Path
from typing import Sequence

from .feature_schema import extract_mora_sequence
from .jsut_parser import _download_with_checksum
from .kana import classify_script
from .unidic import UniDicTokenizer

NARCISSU_REPO = "shukumeiteki/Narcissu_Steam"
NARCISSU_FILES: tuple[str, ...] = ("0.utf", "1.utf")
NARCISSU_PINNED_COMMIT = "2ec54d66a6ec919d789640007e22569dc5e06d55"
NARCISSU_PINNED_SHA256: dict[str, str] = {
    "0.utf": "6FC96D84A4E832C924B2B51B1C4C1E32B76CBB36FFE23356F6A7F6F0C7A87430",
    "1.utf": "8A06A2B5FE33390336C0C6483430BE3242F467DC34840363862B9EE03D456962",
}


@dataclass(frozen=True)
class GalgameEvalRecord:
    """One cleaned Galgame evaluation sentence with linguistic category tags."""

    id: str
    text: str
    categories: list[str]
    source: str = "Narcissu_Steam"

_SCRIPT_COMMAND_PREFIX = re.compile(
    r"^\s*(?:numalias|stralias|defsub|mov|add|sub|mul|div|inc|dec|if|notif|else|endif|"
    r"for|next|goto|gosub|return|bg|bgcopy|ld|cl|csp|lsp|lsph|print|wait|dwave|bgm|"
    r"stop|save|load|game|effect|windoweffect|setwindow|setwindow2|textcolor|btn|"
    r"btndef|btnwait|select|selgosub|selnum|getcursor|autoclick|texton|textoff|"
    r"rmode|savenumber|globalon|caption|versionstr|killmenu|menu_|systemcall|"
    r"defvoicevol|defsevol|defbgmvol|wave|wavestop|quakex|quakey|monocro|nega|"
    r"tablegoto|getparam|itoa|atoi|len|mid|split|cmp|date|time|resettimer|waittimer|"
    r"vsp|amsp|msp|strsp|bar|barclear|prnum|prnumclear|play|playstop|mp3loop|mp3|"
    r"bgmvol|sevol|voicevol|textspeed|clickstr|clickstr_line|ns|abssetcursor)\b",
    re.IGNORECASE,
)
_INLINE_TAG_PATTERN = re.compile(
    r"\^~[^~]*~|\^[@\\/_!w]|#[0-9a-fA-F]{6}|!w\d+|!d\d+|!s\d+|!sd|_\s*$|\{[^{}]*\}"
)
_CONTROL_CHAR_PATTERN = re.compile(r"[\x00-\x1f\x7f]")
_JAPANESE_CHAR_PATTERN = re.compile(r"[\u3040-\u30ff\u3400-\u4dbf\u4e00-\u9fff]")
_ASCII_HEAVY_PATTERN = re.compile(r"[A-Za-z_]{4,}")
_SENTENCE_SPLIT_PATTERN = re.compile(r"(?<=[。！？…」』])")
_COLLOQUIAL_ENDINGS = (
    "ちゃう", "ちゃった", "てる", "てた", "てない", "じゃん", "っす", "だよ", "だね",
    "だぜ", "だな", "だろ", "でしょう", "かな", "かも", "もん", "わけ", "ってば",
    "ねえ", "ない？", "の？", "よ。", "ね。", "さ。", "ぞ。", "わ。", "かしら",
)


def fetch_narcissu_scripts(
    raw_dir: Path,
    commit: str = NARCISSU_PINNED_COMMIT,
    expected_checksums: dict[str, str] | None = None,
) -> dict[str, tuple[Path, str]]:
    """Download and SHA-256 verify Narcissu 0.utf and 1.utf at the pinned commit."""
    checksums = NARCISSU_PINNED_SHA256 if expected_checksums is None else expected_checksums
    raw_dir.mkdir(parents=True, exist_ok=True)
    result: dict[str, tuple[Path, str]] = {}
    for filename in NARCISSU_FILES:
        target = raw_dir / filename
        url = f"https://raw.githubusercontent.com/{NARCISSU_REPO}/{commit}/{filename}"
        actual_sha = _download_with_checksum(url, target, checksums.get(filename, ""))
        result[filename] = (target, actual_sha)
    return result


def clean_nscripter_line(raw_line: str) -> list[str]:
    """Strip NScripter commands/tags and return clean Japanese dialogue/narration lines."""
    line = raw_line.strip()
    if not line or line.startswith((";", "*", ":")):
        return []
    if _SCRIPT_COMMAND_PREFIX.match(line):
        return []
    if line.startswith(("`", "'")) and not _JAPANESE_CHAR_PATTERN.search(line):
        return []

    # Strip inline comments outside dialogue only when starting with tab+semicolon.
    tab_comment = line.find("\t;")
    if tab_comment >= 0:
        line = line[:tab_comment]

    cleaned = _INLINE_TAG_PATTERN.sub("", line)
    cleaned = cleaned.replace("\\", "").replace("@", "").replace("^", "").replace("`", "")
    cleaned = _CONTROL_CHAR_PATTERN.sub("", cleaned)
    cleaned = cleaned.strip().strip("/").strip()

    if not cleaned:
        return []
    if _ASCII_HEAVY_PATTERN.search(cleaned):
        return []
    if len(_JAPANESE_CHAR_PATTERN.findall(cleaned)) < 4:
        return []

    # Reject script lines that still contain NScripter parameter separators like commas followed by digits.
    if re.search(r",\s*\d+\s*$", cleaned):
        return []

    # Keep short-to-medium dialogue/narration lines; split multi-sentence lines cleanly when needed.
    candidates: list[str] = []
    if 6 <= len(cleaned) <= 60:
        candidates.append(cleaned)
    elif len(cleaned) > 60:
        for part in _SENTENCE_SPLIT_PATTERN.split(cleaned):
            p = part.strip()
            if 6 <= len(p) <= 60 and len(_JAPANESE_CHAR_PATTERN.findall(p)) >= 4:
                candidates.append(p)
    return candidates


def extract_galgame_pool(script_paths: Sequence[Path]) -> list[str]:
    """Extract deduplicated clean Japanese dialogue/narration lines from NScripter scripts."""
    seen: set[str] = set()
    pool: list[str] = []
    for path in script_paths:
        text = path.read_text(encoding="utf-8", errors="replace")
        for raw_line in text.splitlines():
            for line in clean_nscripter_line(raw_line):
                if line not in seen:
                    seen.add(line)
                    pool.append(line)
    return pool


def _categorize_sentence(text: str, tokenizer: UniDicTokenizer) -> list[str]:
    tokens = tokenizer.tokenize(text)
    extraction = extract_mora_sequence(tokens)
    tags: list[str] = []

    if text.startswith("「") or text.endswith("」") or any(e in text for e in _COLLOQUIAL_ENDINGS):
        tags.append("colloquial_dialogue")
    if any(t.is_unknown for t in extraction.kept_tokens):
        tags.append("oov_unknown")
    if any(
        classify_script(extraction.kept_tokens[i].surface) == "KATAKANA"
        and classify_script(extraction.kept_tokens[i + 1].surface) == "KATAKANA"
        for i in range(len(extraction.kept_tokens) - 1)
    ):
        tags.append("katakana_compound")
    if any(
        t.pos1 in ("助詞", "助動詞") and (not t.a_con_type or t.a_con_type == "*")
        for t in extraction.kept_tokens
    ):
        tags.append("missing_acontype_func")
    if any(
        t.pos1 in ("助詞", "助動詞")
        and i + 1 < len(extraction.kept_tokens)
        and extraction.kept_tokens[i + 1].pos1 in ("助詞", "助動詞")
        for i, t in enumerate(extraction.kept_tokens)
    ):
        tags.append("particle_chain")
    if any(
        extraction.kept_tokens[i].pos1 == "名詞"
        and extraction.kept_tokens[i + 1].pos1 == "名詞"
        for i in range(len(extraction.kept_tokens) - 1)
    ):
        tags.append("noun_compound")

    if not tags:
        tags.append("general_narration")
    return tags


def select_galgame_eval_subset(
    pool: Sequence[str],
    tokenizer: UniDicTokenizer,
    target_count: int = 150,
    seed: int = 42,
) -> list[GalgameEvalRecord]:
    """Select a deterministic, category-diverse Galgame evaluation subset."""
    rng = random.Random(seed)
    by_tag: dict[str, list[GalgameEvalRecord]] = {}

    for idx, text in enumerate(pool):
        tags = _categorize_sentence(text, tokenizer)
        record = GalgameEvalRecord(id=f"GAL_{idx:05d}", text=text, categories=tags)
        for tag in tags:
            by_tag.setdefault(tag, []).append(record)

    for records in by_tag.values():
        rng.shuffle(records)

    # Round-robin across categories to guarantee diverse linguistic coverage.
    selected: list[GalgameEvalRecord] = []
    selected_ids: set[str] = set()
    category_order = [
        "colloquial_dialogue",
        "oov_unknown",
        "katakana_compound",
        "missing_acontype_func",
        "particle_chain",
        "noun_compound",
        "general_narration",
    ]
    pointers = {tag: 0 for tag in category_order}

    while len(selected) < target_count:
        progressed = False
        for tag in category_order:
            if len(selected) >= target_count:
                break
            bucket = by_tag.get(tag, [])
            ptr = pointers[tag]
            while ptr < len(bucket) and bucket[ptr].id in selected_ids:
                ptr += 1
            if ptr < len(bucket):
                rec = bucket[ptr]
                selected.append(rec)
                selected_ids.add(rec.id)
                pointers[tag] = ptr + 1
                progressed = True
        if not progressed:
            break

    return selected
