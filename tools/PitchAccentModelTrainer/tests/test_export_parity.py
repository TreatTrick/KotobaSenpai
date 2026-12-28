"""ONNX export numerical parity and artifact integrity tests."""

from __future__ import annotations

import json
import time
from pathlib import Path

import numpy as np
import pytest
import torch

from pitch_trainer.export_onnx import create_cpu_session, export_onnx_model
from pitch_trainer.feature_schema import FEATURE_NAMES
from pitch_trainer.jsut_parser import sha256_file
from pitch_trainer.model import ModelConfig, PitchAccentNet

EXPORT_DIR = Path(__file__).resolve().parent.parent / "artifacts" / "export"


def test_tiny_model_onnx_export_matches_pytorch_across_lengths(tmp_path: Path) -> None:
    torch.manual_seed(7)
    vocab_sizes = [8] * len(FEATURE_NAMES)
    model = PitchAccentNet(vocab_sizes, ModelConfig(hidden_size=24, num_layers=2, dropout=0.1, residual=True))
    model.eval()

    onnx_path = tmp_path / "tiny.onnx"
    export_onnx_model(model, onnx_path, sample_seq_len=5)
    session = create_cpu_session(onnx_path)

    for seq_len in (1, 5, 23):
        inp = torch.randint(1, 8, (1, seq_len, len(FEATURE_NAMES)), dtype=torch.int64)
        with torch.no_grad():
            pt_b, pt_n = model(inp, lengths=None)
        ort_b, ort_n = session.run(None, {"feature_ids": inp.numpy()})
        assert float(np.max(np.abs(pt_b.numpy() - ort_b))) < 1e-5
        assert float(np.max(np.abs(pt_n.numpy() - ort_n))) < 1e-5


def test_exported_production_onnx_artifacts_parity_and_latency() -> None:
    onnx_path = EXPORT_DIR / "pitch-accent.onnx"
    config_path = EXPORT_DIR / "model_config.json"
    vocab_path = EXPORT_DIR / "vocab.json"
    fixtures_path = EXPORT_DIR / "parity_fixtures.json"
    if not (onnx_path.is_file() and config_path.is_file() and vocab_path.is_file() and fixtures_path.is_file()):
        pytest.skip("Exported ONNX artifacts not generated yet.")

    config = json.loads(config_path.read_text(encoding="utf-8"))
    assert sha256_file(onnx_path) == config["onnx_sha256"]
    assert sha256_file(vocab_path) == config["vocab_sha256"]
    assert float(config["max_abs_diff_pytorch_vs_onnx"]) < 1e-5
    assert 0.5 <= float(config["phrase_confidence_threshold"]) <= 0.99
    assert 0.5 <= float(config["compound_confidence_threshold"]) <= 0.99
    assert 0.85 <= float(config["phrase_confidence_threshold"]) <= 0.99
    assert float(config["metrics"]["jsut_test"]["threshold_eval"]["precision"]) >= 0.90
    assert float(config["metrics"]["kanjium_compounds_test"]["threshold_eval"]["precision"]) >= 0.90
    assert set(("jsut_test", "golden_calibration", "kanjium_compounds_cal", "kanjium_compounds_test")).issubset(
        config["metrics"].keys()
    )
    assert "kanjium_compounds_val" not in config["metrics"]

    fixtures_payload = json.loads(fixtures_path.read_text(encoding="utf-8"))
    fixtures = fixtures_payload["fixtures"]
    assert len(fixtures) >= 15

    session = create_cpu_session(onnx_path)
    for fx in fixtures:
        inp = np.asarray([fx["feature_ids"]], dtype=np.int64)
        ort_b, ort_n = session.run(None, {"feature_ids": inp})
        assert float(np.max(np.abs(ort_b[0] - np.asarray(fx["boundary_logits"], dtype=np.float32)))) < 1e-5
        assert float(np.max(np.abs(ort_n[0] - np.asarray(fx["nucleus_logits"], dtype=np.float32)))) < 1e-5

    bench_input = np.asarray([fixtures[0]["feature_ids"]], dtype=np.int64)
    for _ in range(5):
        session.run(None, {"feature_ids": bench_input})
    timings = []
    for _ in range(50):
        t0 = time.perf_counter()
        session.run(None, {"feature_ids": bench_input})
        timings.append((time.perf_counter() - t0) * 1000.0)
    assert float(np.mean(timings)) < 5.0
