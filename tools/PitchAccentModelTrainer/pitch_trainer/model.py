"""Dual-head Residual BiGRU model for UniDic 3.1.0 accent-phrase boundary and nucleus prediction."""

from __future__ import annotations

from dataclasses import asdict, dataclass
from typing import Sequence

import torch
from torch import nn
from torch.nn.utils.rnn import pack_padded_sequence, pad_packed_sequence

from .feature_schema import FEATURE_NAMES
from .vocab import PAD_ID

EMBEDDING_DIMS: dict[str, int] = {
    "mora": 32,
    "pos1": 16,
    "pos2": 16,
    "pos3": 12,
    "c_type": 16,
    "c_form": 16,
    "a_type_primary": 12,
    "a_type_raw": 16,
    "a_con_type": 24,
    "a_mod_type": 12,
    "mora_pos_in_token": 6,
    "mora_index_from_start": 8,
    "mora_index_from_end": 8,
    "token_mora_len": 8,
    "is_a_type_nucleus": 6,
    "is_special_mora": 4,
    "is_devoiced": 4,
    "script_type": 6,
    "prev_gap": 4,
}


@dataclass(frozen=True)
class ModelConfig:
    """Architecture hyperparameters persisted with checkpoints and model_config.json."""

    hidden_size: int = 256
    num_layers: int = 2
    dropout: float = 0.25
    residual: bool = True
    emb_dropout: float = 0.0

    def to_dict(self) -> dict[str, object]:
        return asdict(self)


class PitchAccentNet(nn.Module):
    """Multi-embedding input projection + Residual BiGRU + dual linear logit heads."""

    def __init__(self, vocab_sizes: Sequence[int], config: ModelConfig | None = None) -> None:
        super().__init__()
        if len(vocab_sizes) != len(FEATURE_NAMES):
            raise ValueError(f"Expected {len(FEATURE_NAMES)} vocab sizes, got {len(vocab_sizes)}")
        self.config = config or ModelConfig()
        self.vocab_sizes = tuple(int(v) for v in vocab_sizes)

        self.embeddings = nn.ModuleList()
        concat_dim = 0
        for name, size in zip(FEATURE_NAMES, self.vocab_sizes, strict=True):
            dim = EMBEDDING_DIMS[name]
            self.embeddings.append(nn.Embedding(size, dim, padding_idx=PAD_ID))
            concat_dim += dim

        h = self.config.hidden_size
        self.emb_drop = nn.Dropout(self.config.emb_dropout) if self.config.emb_dropout > 0.0 else nn.Identity()
        self.input_proj = nn.Sequential(
            nn.Linear(concat_dim, h),
            nn.LayerNorm(h),
            nn.GELU(),
            nn.Dropout(self.config.dropout),
        )

        self.gru_layers = nn.ModuleList()
        self.layer_norms = nn.ModuleList()
        self.dropouts = nn.ModuleList()
        in_dim = h
        for _ in range(self.config.num_layers):
            self.gru_layers.append(
                nn.GRU(in_dim, h, num_layers=1, bidirectional=True, batch_first=True)
            )
            self.layer_norms.append(nn.LayerNorm(h * 2))
            self.dropouts.append(nn.Dropout(self.config.dropout))
            in_dim = h * 2

        self.boundary_head = nn.Linear(h * 2, 1)
        self.nucleus_head = nn.Linear(h * 2, 1)

    def forward(
        self,
        feature_ids: torch.Tensor,
        lengths: torch.Tensor | None = None,
    ) -> tuple[torch.Tensor, torch.Tensor]:
        """Forward pass.

        Args:
            feature_ids: int64 tensor of shape [batch, seq_len, 19].
            lengths: Optional int64 CPU/GPU tensor of shape [batch]. Pass during padded training;
                omit (None) for unpadded single-sequence inference and clean ONNX export.
        """
        embedded = [
            emb(feature_ids[:, :, idx]) for idx, emb in enumerate(self.embeddings)
        ]
        x = self.input_proj(self.emb_drop(torch.cat(embedded, dim=-1)))
        seq_len = feature_ids.size(1)

        lengths_cpu = lengths.detach().to(device="cpu", dtype=torch.int64) if lengths is not None else None
        for layer_idx, (gru, norm, drop) in enumerate(
            zip(self.gru_layers, self.layer_norms, self.dropouts, strict=True)
        ):
            if lengths_cpu is not None:
                packed = pack_padded_sequence(x, lengths_cpu, batch_first=True, enforce_sorted=False)
                out_packed, _ = gru(packed)
                out, _ = pad_packed_sequence(out_packed, batch_first=True, total_length=seq_len)
            else:
                out, _ = gru(x)

            out = drop(norm(out))
            if self.config.residual and layer_idx > 0:
                x = x + out
            else:
                x = out

        boundary_logits = self.boundary_head(x).squeeze(-1)
        nucleus_logits = self.nucleus_head(x).squeeze(-1)
        return boundary_logits, nucleus_logits


class PitchAccentOnnxWrapper(nn.Module):
    """Single-input wrapper calling PitchAccentNet(feature_ids, lengths=None) for clean ONNX tracing."""

    def __init__(self, model: PitchAccentNet) -> None:
        super().__init__()
        self.model = model

    def forward(self, feature_ids: torch.Tensor) -> tuple[torch.Tensor, torch.Tensor]:
        return self.model(feature_ids, lengths=None)


def count_parameters(model: nn.Module) -> int:
    return sum(param.numel() for param in model.parameters() if param.requires_grad)
