"""Integration test verifying fugashi + UniDic 3.1.0 field parity with UniDicTokenizer.cs."""

from __future__ import annotations

import pytest

from pitch_trainer.unidic import UniDicTokenizer, resolve_unidic_dir, validate_unidic_dir


def _try_create_tokenizer() -> UniDicTokenizer | None:
    try:
        dicdir = resolve_unidic_dir()
        validate_unidic_dir(dicdir)
    except (FileNotFoundError, ValueError):
        return None
    return UniDicTokenizer(dicdir)


def test_real_unidic_3_1_0_fields_and_utf16_offsets() -> None:
    tokenizer = _try_create_tokenizer()
    if tokenizer is None:
        pytest.skip("Local UniDic 3.1.0 directory is unavailable.")

    tokens = tokenizer.tokenize("彼は静かに頭を垂れた。")
    summary = [(t.surface, t.pos1, t.a_type, t.start_offset) for t in tokens]
    assert summary == [
        ("彼", "代名詞", "1", 0),
        ("は", "助詞", "*", 1),
        ("静か", "形状詞", "1", 2),
        ("に", "助動詞", "*", 4),
        ("頭", "名詞", "2,3", 5),
        ("を", "助詞", "*", 6),
        ("垂れ", "動詞", "2", 7),
        ("た", "助動詞", "*", 9),
        ("。", "補助記号", "*", 10),
    ]

    # Verify aConType / aModType / cType / cForm extraction on inflected verb.
    tare = tokens[6]
    assert tare.c_type == "下一段-ラ行"
    assert tare.c_form == "連用形-一般"
    assert tare.a_mod_type == "M4@1"
    ta = tokens[7]
    assert ta.a_con_type == "動詞%F2@1,形容詞%F4@-2"

    # Verify leading/intermediate whitespace advances UTF-16 start_offset accurately.
    spaced = tokenizer.tokenize("  彼 は行く。")
    assert spaced[0].surface == "彼"
    assert spaced[0].start_offset == 2
    assert spaced[1].surface == "は"
    assert spaced[1].start_offset == 4
