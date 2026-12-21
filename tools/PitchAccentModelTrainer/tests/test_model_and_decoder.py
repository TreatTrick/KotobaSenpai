"""Unit tests for FeatureVocab, PitchAccentNet, structured decoder, multi-task loss, and calibration."""

from __future__ import annotations

import math
from pathlib import Path

import pytest
import torch

from pitch_trainer.decoder import decode_accent_phrases, decode_forced_single_phrase
from pitch_trainer.feature_schema import FEATURE_NAMES
from pitch_trainer.kana import build_pattern
from pitch_trainer.metrics import (
    DEFAULT_THRESHOLDS,
    calibrate_temperatures,
    compute_dataset_metrics,
    select_confidence_threshold,
)
from pitch_trainer.model import ModelConfig, PitchAccentNet
from pitch_trainer.train import EncodedSample, _collate_samples, compute_multitask_loss
from pitch_trainer.vocab import PAD_ID, UNK_ID, FeatureVocab


def _dummy_row(mora: str, pos1: str = "名詞", a_con: str = "*", prev_gap: str = "0") -> dict[str, str]:
    row = {name: "*" for name in FEATURE_NAMES}
    row["mora"] = mora
    row["pos1"] = pos1
    row["a_con_type"] = a_con
    row["prev_gap"] = prev_gap
    return row


def test_feature_vocab_determinism_min_freq_and_roundtrip(tmp_path: Path) -> None:
    records = [
        {"features": [_dummy_row("あ", a_con="RARE_ONCE"), _dummy_row("い", a_con="COMMON")]},
        {"features": [_dummy_row("う", a_con="COMMON")]},
    ]
    vocab = FeatureVocab.build_from_records(records)
    assert vocab.vocabs["mora"]["<PAD>"] == PAD_ID
    assert vocab.vocabs["mora"]["<UNK>"] == UNK_ID
    assert "RARE_ONCE" not in vocab.vocabs["a_con_type"]
    assert "COMMON" in vocab.vocabs["a_con_type"]

    encoded = vocab.encode_features([_dummy_row("あ", a_con="RARE_ONCE"), _dummy_row("ん", a_con="COMMON")])
    a_con_idx = FEATURE_NAMES.index("a_con_type")
    mora_idx = FEATURE_NAMES.index("mora")
    assert encoded[0][a_con_idx] == UNK_ID
    assert encoded[1][mora_idx] == UNK_ID

    vocab_path = tmp_path / "vocab.json"
    vocab.save(vocab_path)
    reloaded = FeatureVocab.load(vocab_path)
    assert reloaded.encode_features([_dummy_row("あ", a_con="COMMON")]) == vocab.encode_features(
        [_dummy_row("あ", a_con="COMMON")]
    )


def test_pitch_accent_net_pack_padded_matches_unpadded_single_sequence() -> None:
    torch.manual_seed(0)
    vocab_sizes = [10] * len(FEATURE_NAMES)
    model = PitchAccentNet(
        vocab_sizes,
        ModelConfig(hidden_size=32, num_layers=2, dropout=0.1, residual=True, emb_dropout=0.10),
    )
    model.eval()

    seq_a = torch.randint(1, 10, (5, len(FEATURE_NAMES)), dtype=torch.int64)
    seq_b = torch.randint(1, 10, (11, len(FEATURE_NAMES)), dtype=torch.int64)

    batch = torch.zeros((2, 11, len(FEATURE_NAMES)), dtype=torch.int64)
    batch[0, :5] = seq_a
    batch[1, :11] = seq_b
    lengths = torch.tensor([5, 11], dtype=torch.int64)

    with torch.no_grad():
        batch_b, batch_n = model(batch, lengths)
        single_ab, single_an = model(seq_a.unsqueeze(0), lengths=None)
        single_bb, single_bn = model(seq_b.unsqueeze(0), lengths=None)

    assert float((batch_b[0, :5] - single_ab[0]).abs().max().item()) < 1e-5
    assert float((batch_n[0, :5] - single_an[0]).abs().max().item()) < 1e-5
    assert float((batch_b[1, :11] - single_bb[0]).abs().max().item()) < 1e-5
    assert float((batch_n[1, :11] - single_bn[0]).abs().max().item()) < 1e-5


def test_decoder_respects_hard_gaps_and_exact_softmax_math() -> None:
    # Two phrases forced by prev_gap='1' at index 3.
    b_logits = [-5.0, -5.0, -5.0, -5.0, -5.0, -5.0]
    n_logits = [0.0, 2.0, 0.5, -3.0, -3.0, -3.0]
    prev_gaps = ["1", "0", "0", "1", "0", "0"]

    phrases = decode_accent_phrases(b_logits, n_logits, prev_gaps, boundary_temperature=1.0, nucleus_temperature=1.0)
    assert len(phrases) == 2

    p0 = phrases[0]
    assert (p0.start, p0.length, p0.accent_position) == (0, 3, 2)
    assert p0.high_morae == build_pattern(2, 3)
    expected_softmax_denom = math.exp(0.0) + math.exp(0.0) + math.exp(2.0) + math.exp(0.5)
    assert math.isclose(p0.nucleus_confidence, math.exp(2.0) / expected_softmax_denom, rel_tol=1e-6)
    assert 0.0 <= p0.confidence <= 1.0

    p1 = phrases[1]
    assert (p1.start, p1.length, p1.accent_position) == (3, 3, 0)
    assert p1.high_morae == [False, True, True]

    single = decode_forced_single_phrase([1.0, 3.0, -1.0])
    assert single.accent_position == 2
    assert single.boundary_confidence == 1.0


def test_multitask_loss_zeros_compound_boundary_grad_and_respects_censoring() -> None:
    jsut_sample = EncodedSample(
        feature_ids=[[1] * len(FEATURE_NAMES) for _ in range(4)],
        boundary=[1.0, 0.0, 1.0, 0.0],
        nucleus=[0.0, 0.0, 0.0, 0.0],
        nucleus_mask=[1.0, 1.0, 1.0, 0.0],  # final mora censored
        phrases=[(0, 2, 0, False), (2, 2, 0, True)],
        boundary_loss_weight=1.0,
        sample_weight=1.0,
    )
    comp_sample = EncodedSample(
        feature_ids=[[2] * len(FEATURE_NAMES) for _ in range(3)],
        boundary=[1.0, 0.0, 0.0],
        nucleus=[0.0, 1.0, 0.0],
        nucleus_mask=[1.0, 1.0, 1.0],
        phrases=[(0, 3, 2, False)],
        boundary_loss_weight=0.0,
        sample_weight=0.5,
    )

    batch = _collate_samples([jsut_sample, comp_sample])
    b_logits = torch.zeros((2, 4), dtype=torch.float32, requires_grad=True)
    n_logits = torch.zeros((2, 4), dtype=torch.float32, requires_grad=True)

    total, loss_b, loss_n, loss_p = compute_multitask_loss(
        b_logits, n_logits, batch, label_smoothing=0.02, boundary_loss_scale=1.2
    )
    assert torch.isfinite(total)
    assert torch.isfinite(loss_b)
    assert torch.isfinite(loss_n)
    assert torch.isfinite(loss_p)

    total.backward()
    assert b_logits.grad is not None and n_logits.grad is not None
    # Compound sample (row 1) MUST have strictly zero boundary gradient.
    assert float(b_logits.grad[1].abs().max().item()) == 0.0
    # Censored final mora of JSUT sample (row 0, idx 3) MUST have strictly zero nucleus gradient.
    assert float(n_logits.grad[0, 3].abs().item()) == 0.0


def test_temperature_calibration_reduces_nll_on_overconfident_logits() -> None:
    records = [
        {
            "boundary": [1, 0, 1, 0],
            "nucleus": [0, 1, 0, 0],
            "nucleus_mask": [1, 1, 1, 1],
            "features": [_dummy_row("あ", prev_gap="1"), _dummy_row("い"), _dummy_row("う"), _dummy_row("え")],
            "phrases": [
                {"start": 0, "length": 2, "accent_position": 2},
                {"start": 2, "length": 2, "accent_position": 0},
            ],
        },
        {
            "boundary": [1, 0, 1, 0],
            "nucleus": [0, 0, 0, 0],
            "nucleus_mask": [1, 1, 1, 1],
            "features": [_dummy_row("か", prev_gap="1"), _dummy_row("き"), _dummy_row("く"), _dummy_row("け")],
            "phrases": [
                {"start": 0, "length": 2, "accent_position": 0},
                {"start": 2, "length": 2, "accent_position": 0},
            ],
        },
    ]
    # Deliberately overconfident wrong logits on one item.
    b_logits = [[-8.0, -8.0, 8.0, -8.0], [-8.0, -8.0, -8.0, -8.0]]
    n_logits = [[-8.0, 8.0, -8.0, -8.0], [-8.0, 8.0, -8.0, -8.0]]

    t_b, t_n = calibrate_temperatures(records, b_logits, n_logits)
    assert t_b > 0.0 and math.isfinite(t_b)
    assert t_n > 0.0 and math.isfinite(t_n)
    assert t_n > 1.0  # should soften overconfident nucleus logits

    metrics = compute_dataset_metrics(records, b_logits, n_logits, boundary_temp=t_b, nucleus_temp=t_n)
    assert metrics["gold_phrases"] == 4
    assert 0.0 <= float(metrics["oracle_nucleus_acc"]) <= 1.0
    assert 0.0 <= float(metrics["oracle_nucleus_strict_acc"]) <= 1.0


def test_select_confidence_threshold_picks_lowest_passing_and_fails_conservatively() -> None:
    assert 0.96 in DEFAULT_THRESHOLDS
    assert 0.98 in DEFAULT_THRESHOLDS

    # Unsorted curve: must pick lowest threshold meeting target precision with accepted > 0.
    unsorted_curve = [
        {"threshold": 0.98, "accepted": 0, "precision": 1.0},
        {"threshold": 0.97, "accepted": 20, "precision": 0.98},
        {"threshold": 0.96, "accepted": 50, "precision": 0.955},
        {"threshold": 0.95, "accepted": 80, "precision": 0.94},
        {"threshold": 0.90, "accepted": 120, "precision": 0.90},
    ]
    assert select_confidence_threshold(unsorted_curve, target_precision=0.95) == 0.96

    # When no point meets target precision, fail conservatively at >= max(curve_thresholds) and >= 0.98.
    low_precision_curve = [
        {"threshold": 0.90, "accepted": 100, "precision": 0.88},
        {"threshold": 0.95, "accepted": 40, "precision": 0.92},
        {"threshold": 0.97, "accepted": 10, "precision": 0.94},
    ]
    fallback = select_confidence_threshold(low_precision_curve, target_precision=0.95)
    assert fallback >= 0.98
    assert fallback >= max(float(pt["threshold"]) for pt in low_precision_curve)
    assert fallback >= 0.95

    # If the curve includes a stricter threshold than fallback, still never lower below curve max.
    stricter_curve = [
        {"threshold": 0.95, "accepted": 20, "precision": 0.90},
        {"threshold": 0.99, "accepted": 5, "precision": 0.94},
    ]
    assert select_confidence_threshold(stricter_curve, target_precision=0.95) == 0.99
