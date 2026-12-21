"""Exact structured Tokyo accent-phrase decoder (pure Python/NumPy for 1:1 C# parity)."""

from __future__ import annotations

import math
from dataclasses import dataclass
from typing import Sequence

from .kana import build_pattern


@dataclass(frozen=True)
class DecodedPhrase:
    """One decoded Tokyo accent phrase guaranteed to contain at most one pitch drop."""

    start: int
    length: int
    accent_position: int
    nucleus_confidence: float
    boundary_confidence: float
    confidence: float
    high_morae: list[bool]


def sigmoid(x: float) -> float:
    if x >= 0.0:
        z = math.exp(-x)
        return 1.0 / (1.0 + z)
    z = math.exp(x)
    return z / (1.0 + z)


def softmax(scores: Sequence[float]) -> list[float]:
    if not scores:
        return []
    max_score = max(scores)
    exps = [math.exp(s - max_score) for s in scores]
    total = sum(exps)
    if total <= 0.0 or not math.isfinite(total):
        n = len(scores)
        return [1.0 / n] * n
    return [e / total for e in exps]


def _score_phrase(
    nucleus_logits: Sequence[float],
    start: int,
    length: int,
    nucleus_temperature: float,
) -> tuple[int, float]:
    inv_t = 1.0 / max(nucleus_temperature, 1e-4)
    # Class 0 represents heiban (no pitch drop) with fixed anchor logit 0.0.
    scores = [0.0] + [float(nucleus_logits[start + i]) * inv_t for i in range(length)]
    probs = softmax(scores)
    best_pos = 0
    best_prob = probs[0]
    for pos in range(1, len(probs)):
        if probs[pos] > best_prob:
            best_pos = pos
            best_prob = probs[pos]
    return best_pos, float(best_prob)


def _phrase_boundary_confidence(
    boundary_probs: Sequence[float],
    prev_gaps: Sequence[str],
    start: int,
    end: int,
    seq_len: int,
) -> float:
    log_sum = 0.0
    count = 0
    eps = 1e-12

    if start > 0 and prev_gaps[start] != "1":
        log_sum += math.log(max(boundary_probs[start], eps))
        count += 1
    for t in range(start + 1, end):
        if prev_gaps[t] != "1":
            log_sum += math.log(max(1.0 - boundary_probs[t], eps))
            count += 1
    if end < seq_len and prev_gaps[end] != "1":
        log_sum += math.log(max(boundary_probs[end], eps))
        count += 1

    if count == 0:
        return 1.0
    return float(math.exp(log_sum / count))


def decode_accent_phrases(
    boundary_logits: Sequence[float],
    nucleus_logits: Sequence[float],
    prev_gaps: Sequence[str],
    boundary_temperature: float = 1.0,
    nucleus_temperature: float = 1.0,
    boundary_threshold: float = 0.5,
) -> list[DecodedPhrase]:
    """Decode per-mora boundary/nucleus logits into valid Tokyo accent phrases."""
    seq_len = len(boundary_logits)
    if seq_len == 0:
        return []
    if len(nucleus_logits) != seq_len or len(prev_gaps) != seq_len:
        raise ValueError(
            f"Length mismatch: boundary={seq_len}, nucleus={len(nucleus_logits)}, prev_gaps={len(prev_gaps)}"
        )

    inv_tb = 1.0 / max(boundary_temperature, 1e-4)
    p_b = [sigmoid(float(logit) * inv_tb) for logit in boundary_logits]

    starts = [0]
    for t in range(1, seq_len):
        if prev_gaps[t] == "1" or p_b[t] >= boundary_threshold:
            starts.append(t)

    phrases: list[DecodedPhrase] = []
    for idx, start in enumerate(starts):
        end = starts[idx + 1] if idx + 1 < len(starts) else seq_len
        length = end - start
        accent_pos, nuc_conf = _score_phrase(nucleus_logits, start, length, nucleus_temperature)
        bnd_conf = _phrase_boundary_confidence(p_b, prev_gaps, start, end, seq_len)
        phrases.append(
            DecodedPhrase(
                start=start,
                length=length,
                accent_position=accent_pos,
                nucleus_confidence=nuc_conf,
                boundary_confidence=bnd_conf,
                confidence=float(nuc_conf * bnd_conf),
                high_morae=build_pattern(accent_pos, length),
            )
        )
    return phrases


def decode_forced_single_phrase(
    nucleus_logits: Sequence[float],
    nucleus_temperature: float = 1.0,
) -> DecodedPhrase:
    """Decode a single contiguous phrase (e.g., an isolated compound word)."""
    length = len(nucleus_logits)
    if length == 0:
        raise ValueError("Cannot decode an empty mora sequence.")
    accent_pos, nuc_conf = _score_phrase(nucleus_logits, 0, length, nucleus_temperature)
    return DecodedPhrase(
        start=0,
        length=length,
        accent_position=accent_pos,
        nucleus_confidence=nuc_conf,
        boundary_confidence=1.0,
        confidence=nuc_conf,
        high_morae=build_pattern(accent_pos, length),
    )
