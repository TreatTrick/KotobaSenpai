"""Evaluation metrics, coverage-vs-precision curves, and post-hoc temperature scaling."""

from __future__ import annotations

import math
from typing import Any, Mapping, Sequence

import numpy as np

from .decoder import decode_accent_phrases, decode_forced_single_phrase, sigmoid, softmax
from .kana import build_pattern

DEFAULT_THRESHOLDS: tuple[float, ...] = (0.50, 0.60, 0.70, 0.75, 0.80, 0.85, 0.90, 0.94, 0.95, 0.96, 0.97, 0.98)


def _binary_f1(tp: int, fp: int, fn: int) -> float:
    denom = 2 * tp + fp + fn
    return (2.0 * tp / denom) if denom > 0 else 0.0


def _gold_phrases(record: Mapping[str, Any]) -> list[tuple[int, int, int, bool]]:
    """Return list of (start, length, accent_position, final_mora_censored)."""
    phrases_raw = record.get("phrases")
    mask = record["nucleus_mask"]
    result: list[tuple[int, int, int, bool]] = []
    if isinstance(phrases_raw, Sequence) and phrases_raw:
        for p in phrases_raw:
            start = int(p["start"])
            length = int(p["length"])
            accent_pos = int(p["accent_position"])
            censored = accent_pos == 0 and int(mask[start + length - 1]) == 0
            result.append((start, length, accent_pos, censored))
        return result

    boundary = record["boundary"]
    nucleus = record["nucleus"]
    seq_len = len(boundary)
    starts = [0] + [t for t in range(1, seq_len) if int(boundary[t]) == 1]
    for i, start in enumerate(starts):
        end = starts[i + 1] if i + 1 < len(starts) else seq_len
        length = end - start
        accent_pos = 0
        for offset in range(length):
            if int(nucleus[start + offset]) == 1:
                accent_pos = offset + 1
                break
        censored = accent_pos == 0 and int(mask[end - 1]) == 0
        result.append((start, length, accent_pos, censored))
    return result


def compute_dataset_metrics(
    records: Sequence[Mapping[str, Any]],
    boundary_logits_list: Sequence[Sequence[float]],
    nucleus_logits_list: Sequence[Sequence[float]],
    boundary_temp: float = 1.0,
    nucleus_temp: float = 1.0,
    boundary_threshold: float = 0.5,
    thresholds: Sequence[float] = DEFAULT_THRESHOLDS,
) -> dict[str, Any]:
    """Compute boundary/nucleus F1, phrase exact/oracle-nucleus accuracy, mora H/L accuracy, and calibration curve."""
    b_tp = b_fp = b_fn = 0
    b_ng_tp = b_ng_fp = b_ng_fn = 0
    n_tp = n_fp = n_fn = 0

    total_gold_phrases = 0
    total_pred_phrases = 0
    exact_boundary = 0
    exact_acoustic = 0
    exact_strict = 0
    oracle_nuc_acoustic = 0
    oracle_nuc_strict = 0
    mora_correct = 0
    mora_total = 0

    pred_conf_correct: list[tuple[float, bool]] = []

    for rec, b_logits, n_logits in zip(records, boundary_logits_list, nucleus_logits_list, strict=True):
        gold_b = [int(v) for v in rec["boundary"]]
        gold_n = [int(v) for v in rec["nucleus"]]
        mask = [int(v) for v in rec["nucleus_mask"]]
        prev_gaps = [str(f["prev_gap"]) for f in rec["features"]]

        decoded = decode_accent_phrases(
            b_logits,
            n_logits,
            prev_gaps,
            boundary_temperature=boundary_temp,
            nucleus_temperature=nucleus_temp,
            boundary_threshold=boundary_threshold,
        )

        seq_len = len(gold_b)
        pred_b = [0] * seq_len
        pred_n = [0] * seq_len
        pred_hl = [False] * seq_len
        for phrase in decoded:
            pred_b[phrase.start] = 1
            if phrase.accent_position > 0:
                pred_n[phrase.start + phrase.accent_position - 1] = 1
            for offset, flag in enumerate(phrase.high_morae):
                pred_hl[phrase.start + offset] = flag

        for t in range(1, seq_len):
            gb, pb = gold_b[t], pred_b[t]
            if gb == 1 and pb == 1:
                b_tp += 1
            elif gb == 0 and pb == 1:
                b_fp += 1
            elif gb == 1 and pb == 0:
                b_fn += 1
            if prev_gaps[t] != "1":
                if gb == 1 and pb == 1:
                    b_ng_tp += 1
                elif gb == 0 and pb == 1:
                    b_ng_fp += 1
                elif gb == 1 and pb == 0:
                    b_ng_fn += 1

        for t in range(seq_len):
            if mask[t] == 0:
                continue
            gn, pn = gold_n[t], pred_n[t]
            if gn == 1 and pn == 1:
                n_tp += 1
            elif gn == 0 and pn == 1:
                n_fp += 1
            elif gn == 1 and pn == 0:
                n_fn += 1

        gold_phrases = _gold_phrases(rec)
        gold_map = {(s, ln): (acc, cens) for s, ln, acc, cens in gold_phrases}
        total_gold_phrases += len(gold_phrases)
        total_pred_phrases += len(decoded)

        gold_hl = [False] * seq_len
        for s, ln, acc, g_censored in gold_phrases:
            for offset, flag in enumerate(build_pattern(acc, ln)):
                gold_hl[s + offset] = flag
            oracle_pred = decode_forced_single_phrase(n_logits[s : s + ln], nucleus_temperature=nucleus_temp)
            if oracle_pred.accent_position == acc:
                oracle_nuc_strict += 1
                oracle_nuc_acoustic += 1
            elif g_censored and oracle_pred.accent_position == ln:
                oracle_nuc_acoustic += 1

        for t in range(seq_len):
            if mask[t] == 0:
                continue
            mora_total += 1
            if gold_hl[t] == pred_hl[t]:
                mora_correct += 1

        for phrase in decoded:
            gold_entry = gold_map.get((phrase.start, phrase.length))
            is_acoustic_ok = False
            if gold_entry is not None:
                exact_boundary += 1
                g_acc, g_censored = gold_entry
                if phrase.accent_position == g_acc:
                    exact_strict += 1
                    exact_acoustic += 1
                    is_acoustic_ok = True
                elif g_censored and phrase.accent_position == phrase.length:
                    exact_acoustic += 1
                    is_acoustic_ok = True
            pred_conf_correct.append((phrase.confidence, is_acoustic_ok))

    curve = build_coverage_precision_curve(pred_conf_correct, thresholds)
    return {
        "utterances": len(records),
        "gold_phrases": total_gold_phrases,
        "pred_phrases": total_pred_phrases,
        "boundary_f1": round(_binary_f1(b_tp, b_fp, b_fn), 6),
        "boundary_nongap_f1": round(_binary_f1(b_ng_tp, b_ng_fp, b_ng_fn), 6),
        "nucleus_f1": round(_binary_f1(n_tp, n_fp, n_fn), 6),
        "phrase_boundary_exact_acc": round(exact_boundary / max(1, total_gold_phrases), 6),
        "phrase_exact_acc": round(exact_acoustic / max(1, total_gold_phrases), 6),
        "phrase_strict_exact_acc": round(exact_strict / max(1, total_gold_phrases), 6),
        "oracle_nucleus_acc": round(oracle_nuc_acoustic / max(1, total_gold_phrases), 6),
        "oracle_nucleus_strict_acc": round(oracle_nuc_strict / max(1, total_gold_phrases), 6),
        "mora_pitch_acc": round(mora_correct / max(1, mora_total), 6),
        "coverage_precision_curve": curve,
    }


def compute_compound_metrics(
    records: Sequence[Mapping[str, Any]],
    nucleus_logits_list: Sequence[Sequence[float]],
    nucleus_temp: float = 1.0,
    thresholds: Sequence[float] = DEFAULT_THRESHOLDS,
) -> dict[str, Any]:
    """Compute exact strict accent accuracy on isolated multi-token Kanjium compounds."""
    correct = 0
    total = len(records)
    pairs: list[tuple[float, bool]] = []
    for rec, n_logits in zip(records, nucleus_logits_list, strict=True):
        decoded = decode_forced_single_phrase(n_logits, nucleus_temperature=nucleus_temp)
        gold_pos = int(rec["accent_position"])
        ok = decoded.accent_position == gold_pos
        if ok:
            correct += 1
        pairs.append((decoded.confidence, ok))

    return {
        "compounds": total,
        "compound_exact_acc": round(correct / max(1, total), 6),
        "coverage_precision_curve": build_coverage_precision_curve(pairs, thresholds),
    }


def build_coverage_precision_curve(
    conf_correct_pairs: Sequence[tuple[float, bool]],
    thresholds: Sequence[float] = DEFAULT_THRESHOLDS,
) -> list[dict[str, float | int]]:
    total = len(conf_correct_pairs)
    curve: list[dict[str, float | int]] = []
    for th in thresholds:
        accepted = [ok for conf, ok in conf_correct_pairs if conf >= th]
        count = len(accepted)
        precision = (sum(1 for ok in accepted if ok) / count) if count > 0 else 0.0
        curve.append(
            {
                "threshold": float(th),
                "accepted": count,
                "coverage": round(count / max(1, total), 6),
                "precision": round(precision, 6),
            }
        )
    return curve


def _boundary_nll(
    records: Sequence[Mapping[str, Any]],
    boundary_logits_list: Sequence[Sequence[float]],
    temperature: float,
) -> float:
    inv_t = 1.0 / max(temperature, 1e-4)
    total_loss = 0.0
    count = 0
    eps = 1e-12
    for rec, logits in zip(records, boundary_logits_list, strict=True):
        gold_b = rec["boundary"]
        features = rec["features"]
        for t in range(1, len(logits)):
            if str(features[t]["prev_gap"]) == "1":
                continue
            p = sigmoid(float(logits[t]) * inv_t)
            y = int(gold_b[t])
            total_loss += -(math.log(max(p, eps)) if y == 1 else math.log(max(1.0 - p, eps)))
            count += 1
    return total_loss / max(1, count)


def _phrase_nll(
    records: Sequence[Mapping[str, object]],
    nucleus_logits_list: Sequence[Sequence[float]],
    temperature: float,
) -> float:
    inv_t = 1.0 / max(temperature, 1e-4)
    total_loss = 0.0
    count = 0
    eps = 1e-12
    for rec, logits in zip(records, nucleus_logits_list, strict=True):
        for start, length, accent_pos, censored in _gold_phrases(rec):
            usable_len = length - 1 if censored else length
            if usable_len <= 0:
                continue
            scores = [0.0] + [float(logits[start + i]) * inv_t for i in range(usable_len)]
            probs = softmax(scores)
            target = accent_pos
            if target > usable_len:
                continue
            total_loss += -math.log(max(probs[target], eps))
            count += 1
    return total_loss / max(1, count)


def _minimize_1d_temperature(loss_fn) -> float:
    # Deterministic coarse-to-fine log-space search (no SciPy dependency required).
    candidates = np.exp(np.linspace(math.log(0.25), math.log(5.0), 81))
    best_t = 1.0
    best_loss = loss_fn(1.0)
    for t in candidates:
        val = float(t)
        loss = loss_fn(val)
        if loss < best_loss:
            best_loss = loss
            best_t = val

    low = max(0.1, best_t / 1.25)
    high = min(10.0, best_t * 1.25)
    for _ in range(3):
        grid = np.linspace(low, high, 25)
        for t in grid:
            val = float(t)
            loss = loss_fn(val)
            if loss < best_loss:
                best_loss = loss
                best_t = val
        step = (high - low) / 12.0
        low = max(0.1, best_t - step)
        high = min(10.0, best_t + step)
    return round(best_t, 5)


def calibrate_temperatures(
    records: Sequence[Mapping[str, object]],
    boundary_logits_list: Sequence[Sequence[float]],
    nucleus_logits_list: Sequence[Sequence[float]],
) -> tuple[float, float]:
    """Optimize positive scalar temperatures (T_b, T_n) minimizing NLL on calibration data."""
    t_b = _minimize_1d_temperature(lambda t: _boundary_nll(records, boundary_logits_list, t))
    t_n = _minimize_1d_temperature(lambda t: _phrase_nll(records, nucleus_logits_list, t))
    return t_b, t_n


def select_confidence_threshold(
    curve: Sequence[Mapping[str, float | int]],
    target_precision: float = 0.95,
    fallback_threshold: float = 0.98,
) -> float:
    """Return the lowest threshold achieving >= target_precision with non-zero coverage."""
    ordered = sorted(curve, key=lambda pt: float(pt["threshold"]))
    for point in ordered:
        if int(point["accepted"]) > 0 and float(point["precision"]) >= target_precision:
            return float(point["threshold"])
    if not ordered:
        return fallback_threshold
    return max(fallback_threshold, float(ordered[-1]["threshold"]))
