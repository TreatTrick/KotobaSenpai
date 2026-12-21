"""Runtime-parity UniDic 3.1.0 (unidic22) tokenizer wrapper using fugashi."""

from __future__ import annotations

import os
from dataclasses import dataclass
from pathlib import Path
from typing import Sequence

REQUIRED_RUNTIME_FILES = ("sys.dic", "char.bin", "matrix.bin", "unk.dic", "dicrc")
UNIDIC_FORMAT = "unidic22"

# Verified directly from UniDic 3.1.0 dicrc (output-format-type = unidic22):
#   f[0]: pos1, f[1]: pos2, f[2]: pos3, f[3]: pos4, f[4]: cType, f[5]: cForm,
#   f[6]: lForm, f[7]: lemma, f[8]: orth, f[9]: pron, f[10]: orthBase,
#   f[20]: kana, f[24]: aType, f[25]: aConType, f[26]: aModType.
_IDX_POS1 = 0
_IDX_POS2 = 1
_IDX_POS3 = 2
_IDX_POS4 = 3
_IDX_CTYPE = 4
_IDX_CFORM = 5
_IDX_LEMMA = 7
_IDX_PRON = 9
_IDX_ORTH_BASE = 10
_IDX_KANA = 20
_IDX_ATYPE = 24
_IDX_ACONTYPE = 25
_IDX_AMODTYPE = 26


@dataclass(frozen=True)
class UniDicToken:
    """Normalized UniDic 3.1.0 token mirroring KotobaSenpai.Core.Tokenization.Token."""

    surface: str
    lemma: str
    orth_base: str
    reading: str
    pron: str
    pos1: str
    pos2: str
    pos3: str
    pos4: str
    c_type: str
    c_form: str
    a_type: str
    a_con_type: str
    a_mod_type: str
    start_offset: int
    is_unknown: bool = False

    def utf16_length(self) -> int:
        return len(self.surface.encode("utf-16-le")) // 2


def _utf16_len(text: str) -> int:
    return len(text.encode("utf-16-le")) // 2


def _field(features: Sequence[str | None], index: int, default: str = "") -> str:
    if index >= len(features) or features[index] is None:
        return default
    return features[index] or ""


def resolve_unidic_dir(override: str | Path | None = None) -> Path:
    """Resolve UniDic directory: explicit arg -> KOTOBA_UNIDIC_DIR -> %LOCALAPPDATA%/KotobaSenpai/UniDic/dicdir."""
    if override is not None and str(override).strip():
        return Path(override).expanduser().resolve()

    env_dir = os.environ.get("KOTOBA_UNIDIC_DIR", "").strip()
    if env_dir:
        return Path(env_dir).expanduser().resolve()

    local_app_data = os.environ.get("LOCALAPPDATA", "").strip()
    if local_app_data:
        return Path(local_app_data) / "KotobaSenpai" / "UniDic" / "dicdir"

    return Path.home() / "AppData" / "Local" / "KotobaSenpai" / "UniDic" / "dicdir"


def validate_unidic_dir(dictionary_dir: Path) -> None:
    """Validate that required UniDic runtime files exist and dicrc declares unidic22."""
    if not dictionary_dir.is_dir():
        raise FileNotFoundError(f"UniDic directory does not exist: {dictionary_dir}")

    missing = [name for name in REQUIRED_RUNTIME_FILES if not (dictionary_dir / name).is_file()]
    if missing:
        raise FileNotFoundError(
            f"UniDic directory '{dictionary_dir}' is missing required runtime files: {', '.join(missing)}"
        )

    dicrc_text = (dictionary_dir / "dicrc").read_text(encoding="utf-8", errors="replace")
    if UNIDIC_FORMAT not in dicrc_text:
        raise ValueError(
            f"UniDic dicrc format mismatch in '{dictionary_dir}': expected '{UNIDIC_FORMAT}'."
        )


def _format_mecab_dir_arg(dictionary_dir: Path) -> str:
    # MeCab parses command-line options with POSIX-like quoting and backslashes can be escaped on Windows.
    posix_path = dictionary_dir.as_posix()
    if " " in posix_path or '"' in posix_path:
        escaped = posix_path.replace('"', '\\"')
        return f'-d "{escaped}"'
    return f"-d {posix_path}"


class UniDicTokenizer:
    """MeCab/UniDic 3.1.0 tokenizer using fugashi.GenericTagger with unidic22 field extraction."""

    def __init__(self, dictionary_dir: str | Path | None = None) -> None:
        self.dictionary_dir = resolve_unidic_dir(dictionary_dir)
        validate_unidic_dir(self.dictionary_dir)

        import fugashi  # Local import keeps non-tokenizer unit tests lightweight.

        # Pass -r pointing at dicrc inside dictionary_dir so host mecabrc cannot alter output format.
        dicrc_path = (self.dictionary_dir / "dicrc").as_posix()
        rc_arg = f'-r "{dicrc_path}"' if " " in dicrc_path else f"-r {dicrc_path}"
        dir_arg = _format_mecab_dir_arg(self.dictionary_dir)
        self._tagger = fugashi.GenericTagger(f"{rc_arg} {dir_arg}")

    def tokenize(self, text: str | None) -> list[UniDicToken]:
        """Tokenize text and emit UniDicTokens carrying exact UTF-16 start offsets."""
        if not text or not text.strip():
            return []

        tokens: list[UniDicToken] = []
        cursor_py = 0
        cursor_utf16 = 0
        for node in self._tagger(text):
            surface = node.surface
            if not surface:
                continue

            # Advance across any leading whitespace skipped by MeCab between tokens.
            white_space = getattr(node, "white_space", "") or ""
            if white_space:
                ws_pos = text.find(white_space, cursor_py)
                if ws_pos == cursor_py:
                    cursor_utf16 += _utf16_len(white_space)
                    cursor_py += len(white_space)

            found_at = text.find(surface, cursor_py)
            if found_at >= 0:
                if found_at > cursor_py:
                    cursor_utf16 += _utf16_len(text[cursor_py:found_at])
                    cursor_py = found_at
                start_offset = cursor_utf16
                cursor_utf16 += _utf16_len(surface)
                cursor_py += len(surface)
            else:
                start_offset = cursor_utf16

            features = tuple(node.feature) if node.feature is not None else ()
            is_unknown = bool(getattr(node, "is_unk", False)) or len(features) <= 6

            tokens.append(
                UniDicToken(
                    surface=surface,
                    lemma=_field(features, _IDX_LEMMA, surface),
                    orth_base=_field(features, _IDX_ORTH_BASE, surface),
                    reading=_field(features, _IDX_KANA),
                    pron=_field(features, _IDX_PRON),
                    pos1=_field(features, _IDX_POS1),
                    pos2=_field(features, _IDX_POS2),
                    pos3=_field(features, _IDX_POS3),
                    pos4=_field(features, _IDX_POS4),
                    c_type=_field(features, _IDX_CTYPE),
                    c_form=_field(features, _IDX_CFORM),
                    a_type=_field(features, _IDX_ATYPE),
                    a_con_type=_field(features, _IDX_ACONTYPE),
                    a_mod_type=_field(features, _IDX_AMODTYPE),
                    start_offset=start_offset,
                    is_unknown=is_unknown,
                )
            )

        return tokens
