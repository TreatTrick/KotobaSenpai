"""Exact Python ports of KotobaSenpai.Core.Japanese kana and pitch-accent helpers."""

from __future__ import annotations

from typing import Sequence

_SMALL_KANA = frozenset("ゃゅょぁぃぅぇぉゎャュョァィゥェォヮ")
_DEVOICABLE_SINGLE_KANA = frozenset("きくしすちつひふぴぷ")
_VOICELESS_INITIAL_KANA = frozenset("かきくけこさしすせそたちつてとはひふへほぱぴぷぺぽっ")
_DEVOICABLE_YOON_INITIALS = frozenset("きしちひぴふてと")
_SPECIAL_MORAE = frozenset({"っ", "ん", "ー", "ッ", "ン"})


def to_hiragana(text: str | None) -> str:
    """Mirror Kana.ToHiragana: convert katakana (ァ..ヶ, ヽ, ヾ) to hiragana."""
    if not text:
        return "" if text is None else text

    out: list[str] = []
    for ch in text:
        code = ord(ch)
        if 0x30A1 <= code <= 0x30F6:  # ァ .. ヶ
            out.append(chr(code - 0x60))
        elif ch == "ヽ":
            out.append("ゝ")
        elif ch == "ヾ":
            out.append("ゞ")
        else:
            out.append(ch)
    return "".join(out)


def is_hiragana_reading(reading: str | None) -> bool:
    """Mirror JapaneseText.IsHiraganaReading."""
    if not reading:
        return False
    for ch in reading:
        if not (("ぁ" <= ch <= "ゖ") or ch in ("ゝ", "ゞ", "ー")):
            return False
    return True


def split_morae(reading: str | None) -> list[str]:
    """Mirror PitchAccent.SplitMorae: attach small kana to the preceding mora."""
    if not reading:
        return []

    morae: list[str] = []
    for ch in reading:
        if ch in _SMALL_KANA and morae:
            morae[-1] += ch
        else:
            morae.append(ch)
    return morae


def parse_accent_position(raw: str | None, reading: str | None = None) -> int | None:
    """Mirror PitchAccent.ParsePosition: return the first valid accent nucleus candidate."""
    if not raw or not raw.strip() or raw.strip() == "*":
        return None

    max_morae = len(split_morae(reading)) if reading is not None else None
    for candidate in raw.split(","):
        token = candidate.strip()
        try:
            position = int(token)
        except ValueError:
            continue
        if position < 0:
            continue
        if max_morae is not None and position > max_morae:
            continue
        return position

    return None


def build_pattern(accent_position: int, mora_count: int) -> list[bool]:
    """Mirror PitchAccent.BuildPattern: compute Tokyo-style high/low flags per mora."""
    if mora_count <= 0:
        return []
    if accent_position < 0 or accent_position > mora_count:
        raise ValueError(f"accent_position {accent_position} out of range for mora_count {mora_count}")
    if mora_count == 1:
        return [True]
    if accent_position == 0:
        return [False] + [True] * (mora_count - 1)
    if accent_position == 1:
        return [True] + [False] * (mora_count - 1)

    pattern = [False] * mora_count
    for i in range(1, mora_count):
        pattern[i] = i < accent_position
    return pattern


def format_pattern(accent_position: int, high_morae: Sequence[bool]) -> str:
    """Mirror PitchAccent.Format: format notation such as '[2] LH↓L'."""
    parts = [f"[{accent_position}] "]
    count = len(high_morae)
    for i, high in enumerate(high_morae):
        parts.append("H" if high else "L")
        if high and i + 1 < count and not high_morae[i + 1]:
            parts.append("↓")
    if accent_position == count and accent_position > 0:
        parts.append("↓")
    return "".join(parts)


def is_special_mora(mora: str | None) -> bool:
    """Mirror PitchAccent.IsSpecialMora."""
    return mora in _SPECIAL_MORAE


def is_devoiced_vowel(morae: Sequence[str], mora_index: int) -> bool:
    """Mirror PitchAccent.IsDevoicedVowel."""
    if mora_index < 0 or mora_index + 1 >= len(morae):
        return False

    current = to_hiragana(morae[mora_index])
    nxt = to_hiragana(morae[mora_index + 1])
    if not current or not nxt or nxt[0] not in _VOICELESS_INITIAL_KANA:
        return False

    if len(current) == 1:
        return current[0] in _DEVOICABLE_SINGLE_KANA

    return (
        len(current) == 2
        and current[0] in _DEVOICABLE_YOON_INITIALS
        and current[1] in ("ゅ", "ぃ", "ぅ")
    )


def _is_kanji_codepoint(code: int) -> bool:
    return (
        0x3400 <= code <= 0x4DBF
        or 0x4E00 <= code <= 0x9FFF
        or 0xF900 <= code <= 0xFAFF
        or 0x20000 <= code <= 0x2FA1F
        or 0x30000 <= code <= 0x323AF
    )


def classify_script(surface: str) -> str:
    """Classify surface script into KANJI, HIRAGANA, KATAKANA, DIGIT, MIXED, or OTHER."""
    if not surface:
        return "OTHER"

    kinds: set[str] = set()
    for ch in surface:
        code = ord(ch)
        if _is_kanji_codepoint(code) or ch == "々":
            kinds.add("KANJI")
        elif 0x3041 <= code <= 0x3096 or ch in ("ゝ", "ゞ"):
            kinds.add("HIRAGANA")
        elif 0x30A1 <= code <= 0x30FA or ch in ("ー", "ヽ", "ヾ"):
            # Prolonged sound mark ー alone counts as katakana-like unless mixed with hiragana.
            kinds.add("KATAKANA")
        elif ch.isdigit():
            kinds.add("DIGIT")
        else:
            kinds.add("OTHER")

    if len(kinds) == 1:
        return next(iter(kinds))
    if kinds == {"HIRAGANA", "KATAKANA"} and all(
        (0x3041 <= ord(ch) <= 0x3096 or ch in ("ゝ", "ゞ", "ー")) for ch in surface
    ):
        return "HIRAGANA"
    return "MIXED"
