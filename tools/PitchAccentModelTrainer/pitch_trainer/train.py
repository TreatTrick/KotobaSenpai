"""Multi-task Residual BiGRU training, EMA, ablation selection, calibration, and ONNX export CLI."""

from __future__ import annotations

import argparse
import copy
import json
import math
import random
import time
from dataclasses import dataclass
from pathlib import Path
from typing import Any, Mapping, Sequence

import numpy as np
import torch
import torch.nn.functional as F
from torch.utils.data import DataLoader, Dataset

from .feature_schema import FEATURE_NAMES
from .metrics import (
    DEFAULT_THRESHOLDS,
    _gold_phrases,
    calibrate_temperatures,
    compute_compound_metrics,
    compute_dataset_metrics,
    select_confidence_threshold,
)
from .model import ModelConfig, PitchAccentNet, count_parameters
from .vocab import FeatureVocab

DEFAULT_TRAINER_ROOT = Path(__file__).resolve().parent.parent


@dataclass(frozen=True)
class ExperimentSpec:
    name: str
    model_config: ModelConfig
    compound_per_epoch: int
    compound_weight: float
    max_epochs: int = 35
    patience: int = 8
    lr: float = 1.5e-3
    weight_decay: float = 2e-2
    batch_size: int = 32
    label_smoothing: float = 0.02
    boundary_loss_scale: float = 1.2
    use_ema: bool = True
    ema_decay: float = 0.995


@dataclass(frozen=True)
class EncodedSample:
    feature_ids: list[list[int]]
    boundary: list[float]
    nucleus: list[float]
    nucleus_mask: list[float]
    phrases: list[tuple[int, int, int, bool]]
    boundary_loss_weight: float
    sample_weight: float


class _ModelEma:
    """Lightweight exponential moving average of float model parameters with warmup."""

    def __init__(self, model: torch.nn.Module, decay: float = 0.995) -> None:
        self.decay = decay
        self.updates = 0
        self.shadow: dict[str, torch.Tensor] = {
            name: param.detach().clone().float()
            for name, param in model.named_parameters()
            if param.requires_grad
        }

    def update(self, model: torch.nn.Module) -> None:
        self.updates += 1
        d = min(self.decay, (1.0 + self.updates) / (10.0 + self.updates))
        with torch.no_grad():
            for name, param in model.named_parameters():
                if not param.requires_grad:
                    continue
                self.shadow[name].mul_(d).add_(param.detach().float(), alpha=1.0 - d)

    def copy_to(self, target: torch.nn.Module) -> None:
        with torch.no_grad():
            for name, param in target.named_parameters():
                if name in self.shadow:
                    param.copy_(self.shadow[name].to(dtype=param.dtype, device=param.device))


def load_jsonl(path: Path) -> list[dict[str, Any]]:
    with path.open("r", encoding="utf-8") as handle:
        return [json.loads(line) for line in handle if line.strip()]


def encode_records(
    records: Sequence[Mapping[str, Any]],
    vocab: FeatureVocab,
    boundary_loss_weight: float,
    sample_weight: float,
) -> list[EncodedSample]:
    encoded: list[EncodedSample] = []
    for rec in records:
        encoded.append(
            EncodedSample(
                feature_ids=vocab.encode_features(rec["features"]),
                boundary=[float(v) for v in rec["boundary"]],
                nucleus=[float(v) for v in rec["nucleus"]],
                nucleus_mask=[float(v) for v in rec["nucleus_mask"]],
                phrases=_gold_phrases(rec),
                boundary_loss_weight=boundary_loss_weight,
                sample_weight=sample_weight,
            )
        )
    return encoded


class _SampleDataset(Dataset[EncodedSample]):
    def __init__(self, samples: Sequence[EncodedSample]) -> None:
        self._samples = list(samples)

    def __len__(self) -> int:
        return len(self._samples)

    def __getitem__(self, index: int) -> EncodedSample:
        return self._samples[index]


def _collate_samples(batch: Sequence[EncodedSample]) -> dict[str, Any]:
    batch_size = len(batch)
    lengths = [len(item.feature_ids) for item in batch]
    max_len = max(lengths)
    num_features = len(FEATURE_NAMES)

    feat_tensor = torch.zeros((batch_size, max_len, num_features), dtype=torch.int64)
    bnd_tensor = torch.zeros((batch_size, max_len), dtype=torch.float32)
    nuc_tensor = torch.zeros((batch_size, max_len), dtype=torch.float32)
    nuc_mask_tensor = torch.zeros((batch_size, max_len), dtype=torch.float32)
    bnd_mask_tensor = torch.zeros((batch_size, max_len), dtype=torch.float32)
    sample_weights = torch.zeros((batch_size,), dtype=torch.float32)
    phrases_batch: list[list[tuple[int, int, int, bool]]] = []

    for i, item in enumerate(batch):
        length = lengths[i]
        feat_tensor[i, :length] = torch.tensor(item.feature_ids, dtype=torch.int64)
        bnd_tensor[i, :length] = torch.tensor(item.boundary, dtype=torch.float32)
        nuc_tensor[i, :length] = torch.tensor(item.nucleus, dtype=torch.float32)
        nuc_mask_tensor[i, :length] = torch.tensor(item.nucleus_mask, dtype=torch.float32) * item.sample_weight
        if length > 1 and item.boundary_loss_weight > 0.0:
            bnd_mask_tensor[i, 1:length] = item.boundary_loss_weight * item.sample_weight
        sample_weights[i] = item.sample_weight
        phrases_batch.append(item.phrases)

    return {
        "feature_ids": feat_tensor,
        "lengths": torch.tensor(lengths, dtype=torch.int64),
        "boundary": bnd_tensor,
        "nucleus": nuc_tensor,
        "nucleus_mask": nuc_mask_tensor,
        "boundary_mask": bnd_mask_tensor,
        "sample_weights": sample_weights,
        "phrases": phrases_batch,
    }


def compute_multitask_loss(
    boundary_logits: torch.Tensor,
    nucleus_logits: torch.Tensor,
    batch: Mapping[str, Any],
    label_smoothing: float = 0.0,
    boundary_loss_scale: float = 1.0,
) -> tuple[torch.Tensor, torch.Tensor, torch.Tensor, torch.Tensor]:
    """Compute masked boundary BCE + 0.5 * nucleus BCE + 1.0 * vectorized phrase-level CE."""
    boundary_target = batch["boundary"]
    nucleus_target = batch["nucleus"]
    boundary_mask = batch["boundary_mask"]
    nucleus_mask = batch["nucleus_mask"]
    sample_weights = batch["sample_weights"]
    phrases_batch = batch["phrases"]

    b_denom = boundary_mask.sum()
    if b_denom.item() > 0.0:
        b_elem = F.binary_cross_entropy_with_logits(boundary_logits, boundary_target, reduction="none")
        loss_b = (b_elem * boundary_mask).sum() / b_denom
    else:
        loss_b = boundary_logits.sum() * 0.0

    n_denom = nucleus_mask.sum()
    if n_denom.item() > 0.0:
        n_elem = F.binary_cross_entropy_with_logits(nucleus_logits, nucleus_target, reduction="none")
        loss_n = (n_elem * nucleus_mask).sum() / n_denom
    else:
        loss_n = nucleus_logits.sum() * 0.0

    # Vectorized phrase-level softmax CE in a single GPU op (excludes censored final morae).
    device = nucleus_logits.device
    valid_phrases: list[tuple[int, int, int, int, float]] = []
    max_usable = 0
    for i, phrases in enumerate(phrases_batch):
        w = float(sample_weights[i].item())
        if w <= 0.0:
            continue
        for start, length, accent_pos, censored in phrases:
            usable_len = length - 1 if censored else length
            if usable_len <= 0 or accent_pos > usable_len:
                continue
            valid_phrases.append((i, start, usable_len, accent_pos, w))
            if usable_len > max_usable:
                max_usable = usable_len

    if valid_phrases:
        p_count = len(valid_phrases)
        seq_max = nucleus_logits.size(1)
        batch_idx = torch.tensor([p[0] for p in valid_phrases], dtype=torch.int64, device=device).unsqueeze(1)
        valid_mask = torch.zeros((p_count, max_usable + 1), dtype=torch.bool, device=device)
        valid_mask[:, 0] = True
        targets = torch.tensor([p[3] for p in valid_phrases], dtype=torch.int64, device=device)
        weights = torch.tensor([p[4] for p in valid_phrases], dtype=torch.float32, device=device)

        idx_rows = [[min(start + k, seq_max - 1) for k in range(max_usable)] for _, start, _, _, _ in valid_phrases]
        idx_tensor = torch.tensor(idx_rows, dtype=torch.int64, device=device)
        lengths_tensor = torch.tensor([p[2] for p in valid_phrases], dtype=torch.int64, device=device)
        cols = torch.arange(max_usable, device=device).unsqueeze(0)
        mora_valid = cols < lengths_tensor.unsqueeze(1)
        valid_mask[:, 1:] = mora_valid

        gathered = nucleus_logits[batch_idx.expand(-1, max_usable), idx_tensor]
        masked_mora = gathered.masked_fill(~mora_valid, -1e9)
        zeros_col = torch.zeros((p_count, 1), dtype=nucleus_logits.dtype, device=device)
        cand_matrix = torch.cat([zeros_col, masked_mora], dim=1)

        log_probs = F.log_softmax(cand_matrix, dim=1)
        nll = -log_probs.gather(1, targets.unsqueeze(1)).squeeze(1)
        if label_smoothing > 0.0:
            # Apply smoothing strictly across valid classes [0..usable_len], never padded -1e9 slots.
            safe_lp = log_probs.masked_fill(~valid_mask, 0.0)
            valid_counts = valid_mask.sum(dim=1).to(dtype=log_probs.dtype)
            smooth_loss = -safe_lp.sum(dim=1) / valid_counts
            per_phrase = (1.0 - label_smoothing) * nll + label_smoothing * smooth_loss
        else:
            per_phrase = nll
        loss_phrase = (per_phrase * weights).sum() / weights.sum()
    else:
        loss_phrase = nucleus_logits.sum() * 0.0

    total = boundary_loss_scale * loss_b + 0.5 * loss_n + 1.0 * loss_phrase
    return total, loss_b, loss_n, loss_phrase


def predict_logits(
    model: PitchAccentNet,
    records: Sequence[Mapping[str, Any]],
    vocab: FeatureVocab,
    device: torch.device,
    batch_size: int = 64,
) -> tuple[list[list[float]], list[list[float]]]:
    """Run batched eval inference returning unpadded per-sequence boundary and nucleus logits."""
    model.eval()
    boundary_out: list[list[float]] = []
    nucleus_out: list[list[float]] = []
    with torch.no_grad():
        for start in range(0, len(records), batch_size):
            chunk = records[start : start + batch_size]
            encoded = [vocab.encode_features(rec["features"]) for rec in chunk]
            lengths = [len(seq) for seq in encoded]
            max_len = max(lengths)
            feat = torch.zeros((len(chunk), max_len, len(FEATURE_NAMES)), dtype=torch.int64)
            for i, seq in enumerate(encoded):
                feat[i, : lengths[i]] = torch.tensor(seq, dtype=torch.int64)
            feat = feat.to(device)
            len_tensor = torch.tensor(lengths, dtype=torch.int64, device=device)
            b_logits, n_logits = model(feat, len_tensor)
            b_cpu = b_logits.cpu().tolist()
            n_cpu = n_logits.cpu().tolist()
            for i, length in enumerate(lengths):
                boundary_out.append(b_cpu[i][:length])
                nucleus_out.append(n_cpu[i][:length])
    return boundary_out, nucleus_out


def set_seed(seed: int) -> None:
    random.seed(seed)
    np.random.seed(seed)
    torch.manual_seed(seed)
    if torch.cuda.is_available():
        torch.cuda.manual_seed_all(seed)


def _select_compound_shard(
    compounds: Sequence[EncodedSample],
    epoch: int,
    shard_size: int,
    seed: int,
) -> list[EncodedSample]:
    if shard_size <= 0 or not compounds:
        return []
    total = len(compounds)
    if shard_size >= total:
        return list(compounds)
    cycle_len = math.ceil(total / shard_size)
    cycle_idx = epoch // cycle_len
    offset = (epoch % cycle_len) * shard_size
    rng = random.Random(seed + cycle_idx * 997)
    indices = list(range(total))
    rng.shuffle(indices)
    chosen = indices[offset : offset + shard_size]
    if len(chosen) < shard_size:
        chosen.extend(indices[: shard_size - len(chosen)])
    return [compounds[i] for i in chosen]


def _composite_score(jsut_val: Mapping[str, Any], comp_val: Mapping[str, Any]) -> float:
    return (
        0.35 * float(jsut_val["phrase_exact_acc"])
        + 0.30 * float(jsut_val["oracle_nucleus_acc"])
        + 0.35 * float(comp_val["compound_exact_acc"])
    )


def run_experiment(
    spec: ExperimentSpec,
    vocab: FeatureVocab,
    jsut_train: Sequence[EncodedSample],
    compound_train: Sequence[EncodedSample],
    jsut_val_records: Sequence[Mapping[str, Any]],
    compound_val_records: Sequence[Mapping[str, Any]],
    device: torch.device,
    output_dir: Path,
    seed: int = 42,
) -> dict[str, Any]:
    """Train one experiment with optional EMA and early stopping strictly on validation metrics."""
    set_seed(seed)
    model = PitchAccentNet(vocab.vocab_sizes, spec.model_config).to(device)
    ema = _ModelEma(model, decay=spec.ema_decay) if spec.use_ema else None
    eval_model = copy.deepcopy(model).to(device) if ema is not None else model
    param_count = count_parameters(model)
    optimizer = torch.optim.AdamW(model.parameters(), lr=spec.lr, weight_decay=spec.weight_decay)
    scheduler = torch.optim.lr_scheduler.CosineAnnealingLR(optimizer, T_max=spec.max_epochs, eta_min=1e-4)

    ckpt_path = output_dir / f"{spec.name}.pt"
    best_score = -1.0
    best_epoch = -1
    best_jsut_val: dict[str, Any] = {}
    best_comp_val: dict[str, Any] = {}
    epochs_without_improve = 0
    start_time = time.perf_counter()

    print(f"\n=== Experiment: {spec.name} (params={param_count:,}, ema={spec.use_ema}, device={device}) ===")
    for epoch in range(spec.max_epochs):
        shard = _select_compound_shard(compound_train, epoch, spec.compound_per_epoch, seed)
        epoch_samples = list(jsut_train) + shard
        loader = DataLoader(
            _SampleDataset(epoch_samples),
            batch_size=spec.batch_size,
            shuffle=True,
            collate_fn=_collate_samples,
            generator=torch.Generator().manual_seed(seed + epoch),
        )

        model.train()
        loss_sum = 0.0
        steps = 0
        for batch in loader:
            moved = {
                k: (v.to(device) if isinstance(v, torch.Tensor) else v)
                for k, v in batch.items()
            }
            optimizer.zero_grad(set_to_none=True)
            b_logits, n_logits = model(moved["feature_ids"], moved["lengths"])
            loss, _, _, _ = compute_multitask_loss(
                b_logits,
                n_logits,
                moved,
                label_smoothing=spec.label_smoothing,
                boundary_loss_scale=spec.boundary_loss_scale,
            )
            loss.backward()
            torch.nn.utils.clip_grad_norm_(model.parameters(), 1.0)
            optimizer.step()
            if ema is not None:
                ema.update(model)
            loss_sum += float(loss.item())
            steps += 1
        scheduler.step()

        if ema is not None:
            ema.copy_to(eval_model)

        vb, vn = predict_logits(eval_model, jsut_val_records, vocab, device)
        val_metrics = compute_dataset_metrics(jsut_val_records, vb, vn)
        _, cn = predict_logits(eval_model, compound_val_records, vocab, device)
        comp_metrics = compute_compound_metrics(compound_val_records, cn)

        j_acc = float(val_metrics["phrase_exact_acc"])
        o_acc = float(val_metrics["oracle_nucleus_acc"])
        c_acc = float(comp_metrics["compound_exact_acc"])
        score = _composite_score(val_metrics, comp_metrics)
        select_metric = j_acc if spec.compound_per_epoch == 0 else score
        avg_loss = loss_sum / max(1, steps)

        marker = ""
        if select_metric > best_score:
            best_score = select_metric
            best_epoch = epoch + 1
            best_jsut_val = val_metrics
            best_comp_val = comp_metrics
            epochs_without_improve = 0
            torch.save(
                {
                    "name": spec.name,
                    "epoch": best_epoch,
                    "model_config": spec.model_config.to_dict(),
                    "vocab_sizes": list(model.vocab_sizes),
                    "state_dict": eval_model.state_dict(),
                },
                ckpt_path,
            )
            marker = " *"
        else:
            epochs_without_improve += 1

        print(
            f"  epoch {epoch + 1:02d}/{spec.max_epochs} loss={avg_loss:.4f} "
            f"jsut={j_acc:.4f} oracle={o_acc:.4f} bnd_f1={val_metrics['boundary_f1']:.4f} "
            f"mora={val_metrics['mora_pitch_acc']:.4f} comp={c_acc:.4f} comp_score={score:.4f}{marker}"
        )
        if epochs_without_improve >= spec.patience:
            print(f"  Early stopping at epoch {epoch + 1} (best={best_epoch})")
            break

    elapsed_s = time.perf_counter() - start_time
    return {
        "name": spec.name,
        "checkpoint": str(ckpt_path),
        "params": param_count,
        "model_config": spec.model_config.to_dict(),
        "compound_per_epoch": spec.compound_per_epoch,
        "compound_weight": spec.compound_weight,
        "best_epoch": best_epoch,
        "elapsed_seconds": round(elapsed_s, 2),
        "composite_val": round(_composite_score(best_jsut_val, best_comp_val), 6),
        "jsut_val": best_jsut_val,
        "compound_val": best_comp_val,
    }


def _select_winner(results: Sequence[Mapping[str, Any]]) -> Mapping[str, Any]:
    return max(
        results,
        key=lambda r: (
            _composite_score(r["jsut_val"], r["compound_val"]),
            float(r["jsut_val"]["phrase_exact_acc"]),
        ),
    )


def _format_curve_table(curve: Sequence[Mapping[str, float | int]]) -> list[str]:
    lines = ["| Threshold | Accepted | Coverage | Precision |", "|---:|---:|---:|---:|"]
    for pt in curve:
        lines.append(
            f"| {float(pt['threshold']):.2f} | {int(pt['accepted'])} | "
            f"{float(pt['coverage']) * 100:.2f}% | {float(pt['precision']) * 100:.2f}% |"
        )
    return lines


def _thresholds_with(selected: float) -> tuple[float, ...]:
    return tuple(sorted(set(DEFAULT_THRESHOLDS) | {float(selected)}))


def _extract_threshold_eval(curve: Sequence[Mapping[str, float | int]], threshold: float) -> dict[str, float | int]:
    for pt in curve:
        if math.isclose(float(pt["threshold"]), float(threshold), abs_tol=1e-9):
            return {
                "threshold": float(pt["threshold"]),
                "accepted": int(pt["accepted"]),
                "coverage": float(pt["coverage"]),
                "precision": float(pt["precision"]),
            }
    raise ValueError(f"Threshold {threshold} not found in coverage-precision curve.")


def _write_training_report(
    path: Path,
    ablation_results: Sequence[Mapping[str, Any]],
    winner: Mapping[str, Any],
    test_metrics: Mapping[str, Any],
    golden_metrics: Mapping[str, Any],
    comp_cal_metrics: Mapping[str, Any],
    comp_test_metrics: Mapping[str, Any],
    t_b: float,
    t_n: float,
    phrase_threshold: float,
    compound_threshold: float,
    group_compound_threshold: float,
    export_summary: Mapping[str, Any],
    galgame_summary: Mapping[str, Any] | None = None,
) -> None:
    jsut_th_eval = test_metrics["threshold_eval"]
    comp_th_eval = comp_test_metrics["threshold_eval"]

    lines: list[str] = [
        "# UniDic 3.1.0 Pitch-Accent Neural Model Training Report",
        "",
        "## 1. Ablation Comparison (Validation Only: `jsut_val` + `kanjium_compounds_val`)",
        "",
        "| Experiment | Params | Best Ep | Time (s) | JSUT Phrase | Oracle Nuc | Bnd F1 | Mora H/L | Compound Acc | Composite |",
        "|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|",
    ]
    for r in ablation_results:
        jv = r["jsut_val"]
        cv = r["compound_val"]
        mark = " **(winner)**" if r["name"] == winner["name"] else ""
        elapsed = "—" if r.get("elapsed_seconds") is None else f"{float(r['elapsed_seconds']):.1f}"
        lines.append(
            f"| `{r['name']}`{mark} | {int(r['params']):,} | {int(r['best_epoch'])} | {elapsed} | "
            f"{float(jv['phrase_exact_acc']) * 100:.2f}% | {float(jv['oracle_nucleus_acc']) * 100:.2f}% | "
            f"{float(jv['boundary_f1']) * 100:.2f}% | {float(jv['mora_pitch_acc']) * 100:.2f}% | "
            f"{float(cv['compound_exact_acc']) * 100:.2f}% | {float(r['composite_val']) * 100:.2f}% |"
        )

    lines.extend(
        [
            "",
            "Selection rule: composite validation score `0.35 * jsut_val.phrase_exact_acc + 0.30 * jsut_val.oracle_nucleus_acc + 0.35 * compound_val.compound_exact_acc`.",
            "",
            f"## 2. Calibration — Winner: `{winner['name']}`",
            "",
            "Temperatures and confidence thresholds are fit strictly on dedicated calibration splits (`golden_calibration.jsonl` and `kanjium_compounds_cal.jsonl`), never on validation or test splits.",
            "",
            f"- **`boundary_temperature` ($T_b$)**: `{t_b}`",
            f"- **`nucleus_temperature` ($T_n$)**: `{t_n}`",
            f"- **Selected `phrase_confidence_threshold`** (from `golden_calibration.jsonl`): `{phrase_threshold}`",
            f"- **Selected `compound_confidence_threshold`** (from `kanjium_compounds_cal.jsonl`): `{compound_threshold}`",
            f"- **Selected `group_compound_confidence_threshold`** (from `kanjium_compounds_cal.jsonl`, target>=0.85): `{group_compound_threshold}`",
            "",
            "### `golden_calibration.jsonl` Coverage vs. Precision (Calibrated)",
            *_format_curve_table(golden_metrics["coverage_precision_curve"]),
            "",
            f"### `kanjium_compounds_cal.jsonl` Exact Acc: {float(comp_cal_metrics['compound_exact_acc']) * 100:.2f}%",
            *_format_curve_table(comp_cal_metrics["coverage_precision_curve"]),
            "",
            "## 3. Final Held-Out Test Evaluation (Evaluated Once)",
            "",
            "### Held-out `jsut_test.jsonl`",
            f"- **Phrase Exact Acc (acoustic)**: {float(test_metrics['phrase_exact_acc']) * 100:.2f}%",
            f"- **Phrase Exact Acc (strict)**: {float(test_metrics['phrase_strict_exact_acc']) * 100:.2f}%",
            f"- **Oracle-Boundary Nucleus Acc (acoustic / strict)**: {float(test_metrics['oracle_nucleus_acc']) * 100:.2f}% / {float(test_metrics['oracle_nucleus_strict_acc']) * 100:.2f}%",
            f"- **Phrase Boundary Exact Acc**: {float(test_metrics['phrase_boundary_exact_acc']) * 100:.2f}%",
            f"- **Boundary F1 (all / non-gap)**: {float(test_metrics['boundary_f1']) * 100:.2f}% / {float(test_metrics['boundary_nongap_f1']) * 100:.2f}%",
            f"- **Nucleus F1 (observed)**: {float(test_metrics['nucleus_f1']) * 100:.2f}%",
            f"- **Mora H/L Pitch Acc**: {float(test_metrics['mora_pitch_acc']) * 100:.2f}%",
            f"- **Realized at `phrase_confidence_threshold={phrase_threshold:.2f}`**: accepted {int(jsut_th_eval['accepted'])}/{int(test_metrics['pred_phrases'])} ({float(jsut_th_eval['coverage']) * 100:.2f}% coverage, {float(jsut_th_eval['precision']) * 100:.2f}% precision)",
            "",
            f"### Held-out `kanjium_compounds_test.jsonl` Exact Acc: {float(comp_test_metrics['compound_exact_acc']) * 100:.2f}%",
            f"- **Realized at `compound_confidence_threshold={compound_threshold:.2f}`**: accepted {int(comp_th_eval['accepted'])}/{int(comp_test_metrics['compounds'])} ({float(comp_th_eval['coverage']) * 100:.2f}% coverage, {float(comp_th_eval['precision']) * 100:.2f}% precision)",
            "",
            *_format_curve_table(comp_test_metrics["coverage_precision_curve"]),
            "",
            "## 4. ONNX Export & Latency Summary",
            f"- **Model path**: `{export_summary['onnx_path']}` ({float(export_summary['onnx_size_mb']):.2f} MB)",
            f"- **Max PyTorch vs ONNX diff (20 parity fixtures)**: `{export_summary['max_abs_diff']:.3e}`",
            f"- **CPU single-sentence latency (100 runs)**: mean `{float(export_summary['mean_ms']):.3f} ms`, p95 `{float(export_summary['p95_ms']):.3f} ms`",
            f"- **ONNX SHA-256**: `{export_summary['onnx_sha256']}`",
            "",
        ]
    )
    if galgame_summary is not None:
        if bool(galgame_summary.get("labeled")):
            lines.append(
                f"- **Galgame Eval (`galgame_eval_report.md`, labeled)**: phrase exact acc "
                f"{float(galgame_summary['phrase_exact_acc']) * 100:.2f}%, accepted precision "
                f"{float(galgame_summary['accepted_precision']) * 100:.2f}% "
                f"at coverage {float(galgame_summary['acceptance_rate']) * 100:.2f}%."
            )
        else:
            lines.append(
                f"- **Galgame Eval (`galgame_eval_report.md`, Narcissu 150)**: unlabeled acceptance-rate diagnostic only "
                f"({int(galgame_summary['accepted_phrases'])}/{int(galgame_summary['total_phrases'])} = "
                f"{float(galgame_summary['acceptance_rate']) * 100:.2f}% accepted at threshold `{phrase_threshold:.2f}`). "
                "No gold pitch-accent labels exist for this corpus; do not interpret acceptance rate as accuracy."
            )
        lines.append("")
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text("\n".join(lines), encoding="utf-8")


def _evaluate_existing_checkpoint(
    ckpt_path: Path,
    vocab: FeatureVocab,
    jsut_val_records: Sequence[Mapping[str, Any]],
    compound_val_records: Sequence[Mapping[str, Any]],
    device: torch.device,
) -> dict[str, Any]:
    checkpoint = torch.load(ckpt_path, map_location=device, weights_only=True)
    if list(checkpoint["vocab_sizes"]) != list(vocab.vocab_sizes):
        raise ValueError(
            f"Vocab size mismatch for checkpoint '{ckpt_path}': "
            f"checkpoint={checkpoint['vocab_sizes']}, vocab={vocab.vocab_sizes}"
        )
    model_cfg = ModelConfig(**checkpoint["model_config"])
    model = PitchAccentNet(checkpoint["vocab_sizes"], model_cfg).to(device)
    model.load_state_dict(checkpoint["state_dict"])
    model.eval()

    vb, vn = predict_logits(model, jsut_val_records, vocab, device)
    jsut_val = compute_dataset_metrics(jsut_val_records, vb, vn)
    _, cn = predict_logits(model, compound_val_records, vocab, device)
    comp_val = compute_compound_metrics(compound_val_records, cn)
    return {
        "name": str(checkpoint.get("name", ckpt_path.stem)),
        "checkpoint": str(ckpt_path.resolve()),
        "params": count_parameters(model),
        "model_config": model_cfg.to_dict(),
        "best_epoch": int(checkpoint.get("epoch", -1)),
        "elapsed_seconds": None,
        "composite_val": round(_composite_score(jsut_val, comp_val), 6),
        "jsut_val": jsut_val,
        "compound_val": comp_val,
    }


def main(argv: Sequence[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description="Train UniDic 3.1.0 pitch-accent model and export ONNX.")
    parser.add_argument("--data-dir", type=Path, default=DEFAULT_TRAINER_ROOT / "data" / "processed")
    parser.add_argument("--artifacts-dir", type=Path, default=DEFAULT_TRAINER_ROOT / "artifacts")
    parser.add_argument("--run-ablations", action="store_true", help="Run all 3 controlled ablation experiments.")
    parser.add_argument(
        "--export-only",
        type=Path,
        default=None,
        help="Skip training and re-calibrate/re-export an existing checkpoint using existing vocab.json.",
    )
    parser.add_argument("--seed", type=int, default=42)
    args = parser.parse_args(argv)

    device = torch.device("cuda" if torch.cuda.is_available() else "cpu")
    print(f"Using device: {device}" + (f" ({torch.cuda.get_device_name(0)})" if device.type == "cuda" else ""))

    jsut_train_rec = load_jsonl(args.data_dir / "jsut_train.jsonl")
    jsut_val_rec = load_jsonl(args.data_dir / "jsut_val.jsonl")
    jsut_test_rec = load_jsonl(args.data_dir / "jsut_test.jsonl")
    golden_rec = load_jsonl(args.data_dir / "golden_calibration.jsonl")
    comp_train_rec = load_jsonl(args.data_dir / "kanjium_compounds_train.jsonl")
    comp_val_rec = load_jsonl(args.data_dir / "kanjium_compounds_val.jsonl")
    comp_cal_rec = load_jsonl(args.data_dir / "kanjium_compounds_cal.jsonl")
    comp_test_rec = load_jsonl(args.data_dir / "kanjium_compounds_test.jsonl")

    ckpt_dir = args.artifacts_dir / "checkpoints"
    export_dir = args.artifacts_dir / "export"
    ckpt_dir.mkdir(parents=True, exist_ok=True)
    export_dir.mkdir(parents=True, exist_ok=True)

    vocab_path = ckpt_dir / "vocab.json"
    if args.export_only is not None:
        target_ckpt = args.export_only.resolve()
        if not target_ckpt.is_file():
            raise FileNotFoundError(f"Checkpoint not found: {target_ckpt}")
        vocab = (
            FeatureVocab.load(vocab_path)
            if vocab_path.is_file()
            else FeatureVocab.build_from_records(jsut_train_rec + comp_train_rec)
        )
        sibling_names = ("jsut_only_bigru2_ema.pt", "joint_bigru2_ema.pt", "joint_bigru2_w320_ema.pt")
        eval_paths: list[Path] = []
        seen: set[Path] = set()
        for name in sibling_names:
            candidate = (ckpt_dir / name).resolve()
            if candidate.is_file() and candidate not in seen:
                eval_paths.append(candidate)
                seen.add(candidate)
        if target_ckpt not in seen:
            eval_paths.append(target_ckpt)
            seen.add(target_ckpt)

        ablation_results = [
            _evaluate_existing_checkpoint(path, vocab, jsut_val_rec, comp_val_rec, device)
            for path in eval_paths
        ]
        winner = next(r for r in ablation_results if Path(r["checkpoint"]).resolve() == target_ckpt)
        print(f"\n>>> Export-only checkpoint: {winner['name']} ({target_ckpt})")
    else:
        vocab = FeatureVocab.build_from_records(jsut_train_rec + comp_train_rec)
        vocab.save(vocab_path)

        jsut_train = encode_records(jsut_train_rec, vocab, boundary_loss_weight=1.0, sample_weight=1.0)
        comp_train = encode_records(comp_train_rec, vocab, boundary_loss_weight=0.0, sample_weight=0.5)

        experiments = (
            [
                ExperimentSpec(
                    "jsut_only_bigru2_ema",
                    ModelConfig(256, 2, 0.25, True, emb_dropout=0.10),
                    compound_per_epoch=0,
                    compound_weight=0.0,
                ),
                ExperimentSpec(
                    "joint_bigru2_ema",
                    ModelConfig(256, 2, 0.25, True, emb_dropout=0.10),
                    compound_per_epoch=7500,
                    compound_weight=0.5,
                ),
                ExperimentSpec(
                    "joint_bigru2_w320_ema",
                    ModelConfig(320, 2, 0.30, True, emb_dropout=0.12),
                    compound_per_epoch=7500,
                    compound_weight=0.5,
                ),
            ]
            if args.run_ablations
            else [
                ExperimentSpec(
                    "joint_bigru2_ema",
                    ModelConfig(256, 2, 0.25, True, emb_dropout=0.10),
                    compound_per_epoch=7500,
                    compound_weight=0.5,
                ),
            ]
        )

        ablation_results = [
            run_experiment(
                spec, vocab, jsut_train, comp_train, jsut_val_rec, comp_val_rec, device, ckpt_dir, seed=args.seed
            )
            for spec in experiments
        ]
        winner = _select_winner(ablation_results)
        print(f"\n>>> Selected winner: {winner['name']}")

    checkpoint = torch.load(winner["checkpoint"], map_location=device, weights_only=True)
    model_cfg = ModelConfig(**checkpoint["model_config"])
    model = PitchAccentNet(checkpoint["vocab_sizes"], model_cfg).to(device)
    model.load_state_dict(checkpoint["state_dict"])
    model.eval()

    gb, gn = predict_logits(model, golden_rec, vocab, device)
    t_b, t_n = calibrate_temperatures(golden_rec, gb, gn)
    golden_metrics = compute_dataset_metrics(golden_rec, gb, gn, boundary_temp=t_b, nucleus_temp=t_n)
    _, ccal_n = predict_logits(model, comp_cal_rec, vocab, device)
    comp_cal_metrics = compute_compound_metrics(comp_cal_rec, ccal_n, nucleus_temp=t_n)

    phrase_threshold = select_confidence_threshold(golden_metrics["coverage_precision_curve"], 0.95, 0.98)
    compound_threshold = select_confidence_threshold(comp_cal_metrics["coverage_precision_curve"], 0.95, 0.98)
    group_compound_threshold = select_confidence_threshold(comp_cal_metrics["coverage_precision_curve"], 0.85, 0.50)

    tb, tn = predict_logits(model, jsut_test_rec, vocab, device)
    test_metrics = compute_dataset_metrics(
        jsut_test_rec,
        tb,
        tn,
        boundary_temp=t_b,
        nucleus_temp=t_n,
        thresholds=_thresholds_with(phrase_threshold),
    )
    test_metrics["threshold_eval"] = _extract_threshold_eval(test_metrics["coverage_precision_curve"], phrase_threshold)

    _, ctest_n = predict_logits(model, comp_test_rec, vocab, device)
    comp_test_metrics = compute_compound_metrics(
        comp_test_rec,
        ctest_n,
        nucleus_temp=t_n,
        thresholds=_thresholds_with(compound_threshold),
    )
    comp_test_metrics["threshold_eval"] = _extract_threshold_eval(
        comp_test_metrics["coverage_precision_curve"], compound_threshold
    )

    from .export_onnx import evaluate_galgame_onnx, export_and_verify

    export_summary = export_and_verify(
        model=model.cpu(),
        vocab=vocab,
        model_config=model_cfg,
        export_dir=export_dir,
        boundary_temperature=t_b,
        nucleus_temperature=t_n,
        boundary_threshold=0.5,
        phrase_confidence_threshold=phrase_threshold,
        compound_confidence_threshold=compound_threshold,
        group_compound_confidence_threshold=group_compound_threshold,
        test_metrics=test_metrics,
        golden_metrics=golden_metrics,
        compound_cal_metrics=comp_cal_metrics,
        compound_test_metrics=comp_test_metrics,
    )

    galgame_summary: dict[str, Any] | None = None
    galgame_eval_path = args.data_dir / "galgame_eval_150.jsonl"
    if galgame_eval_path.is_file():
        galgame_summary = evaluate_galgame_onnx(
            onnx_path=export_dir / "pitch-accent.onnx",
            vocab=vocab,
            eval_jsonl_path=galgame_eval_path,
            report_path=args.artifacts_dir / "galgame_eval_report.md",
            boundary_temperature=t_b,
            nucleus_temperature=t_n,
            phrase_threshold=phrase_threshold,
        )

    _write_training_report(
        args.artifacts_dir / "training_report.md",
        ablation_results,
        winner,
        test_metrics,
        golden_metrics,
        comp_cal_metrics,
        comp_test_metrics,
        t_b,
        t_n,
        phrase_threshold,
        compound_threshold,
        group_compound_threshold,
        export_summary,
        galgame_summary=galgame_summary,
    )

    print(
        f"Training complete! winner={winner['name']}, "
        f"jsut_test phrase={float(test_metrics['phrase_exact_acc']) * 100:.2f}%, "
        f"oracle={float(test_metrics['oracle_nucleus_acc']) * 100:.2f}%, "
        f"mora={float(test_metrics['mora_pitch_acc']) * 100:.2f}%, "
        f"comp_cal={float(comp_cal_metrics['compound_exact_acc']) * 100:.2f}%, "
        f"comp_test={float(comp_test_metrics['compound_exact_acc']) * 100:.2f}%, "
        f"T_b={t_b}, T_n={t_n}, th_phrase={phrase_threshold}, th_comp={compound_threshold}, th_group={group_compound_threshold}, "
        f"onnx_diff={export_summary['max_abs_diff']:.3e}, mean_ms={float(export_summary['mean_ms']):.3f}"
    )
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
