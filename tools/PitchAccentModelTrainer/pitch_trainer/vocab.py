"""Deterministic per-feature vocabulary encoding aligned to schemas/feature_schema.json."""

from __future__ import annotations

import json
from collections import Counter
from dataclasses import dataclass
from pathlib import Path
from typing import Mapping, Sequence

from .feature_schema import FEATURE_NAMES, SCHEMA_VERSION

PAD_TOKEN = "<PAD>"
UNK_TOKEN = "<UNK>"
PAD_ID = 0
UNK_ID = 1

DEFAULT_MIN_FREQ_OVERRIDES: dict[str, int] = {
    "a_type_raw": 2,
    "a_con_type": 2,
}


@dataclass(frozen=True)
class FeatureVocab:
    """Per-feature string-to-integer vocabulary for all 19 mora features."""

    schema_version: int
    feature_names: tuple[str, ...]
    vocabs: dict[str, dict[str, int]]

    @property
    def vocab_sizes(self) -> list[int]:
        return [len(self.vocabs[name]) for name in self.feature_names]

    @classmethod
    def build_from_records(
        cls,
        records: Sequence[Mapping[str, object]],
        min_freq_overrides: Mapping[str, int] | None = None,
    ) -> "FeatureVocab":
        """Build sorted deterministic vocabularies strictly from training records."""
        overrides = DEFAULT_MIN_FREQ_OVERRIDES if min_freq_overrides is None else min_freq_overrides
        counters: dict[str, Counter[str]] = {name: Counter() for name in FEATURE_NAMES}

        for record in records:
            features = record.get("features")
            if not isinstance(features, Sequence):
                continue
            for row in features:
                if not isinstance(row, Mapping):
                    continue
                for name in FEATURE_NAMES:
                    value = str(row.get(name, "*"))
                    counters[name][value] += 1

        vocabs: dict[str, dict[str, int]] = {}
        for name in FEATURE_NAMES:
            min_freq = overrides.get(name, 1)
            mapping: dict[str, int] = {PAD_TOKEN: PAD_ID, UNK_TOKEN: UNK_ID}
            kept_values = sorted(
                value
                for value, count in counters[name].items()
                if count >= min_freq and value not in (PAD_TOKEN, UNK_TOKEN)
            )
            for idx, value in enumerate(kept_values, start=2):
                mapping[value] = idx
            vocabs[name] = mapping

        return cls(schema_version=SCHEMA_VERSION, feature_names=FEATURE_NAMES, vocabs=vocabs)

    def encode_features(self, features: Sequence[Mapping[str, str]]) -> list[list[int]]:
        """Encode a sequence of per-mora feature dicts into [seq_len, 19] integer IDs."""
        encoded: list[list[int]] = []
        for row in features:
            ids = [self.vocabs[name].get(str(row.get(name, "*")), UNK_ID) for name in self.feature_names]
            encoded.append(ids)
        return encoded

    def to_dict(self) -> dict[str, object]:
        return {
            "schema_version": self.schema_version,
            "feature_names": list(self.feature_names),
            "pad_token": PAD_TOKEN,
            "unk_token": UNK_TOKEN,
            "pad_id": PAD_ID,
            "unk_id": UNK_ID,
            "vocabs": self.vocabs,
        }

    def save(self, path: Path) -> None:
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(json.dumps(self.to_dict(), ensure_ascii=False, indent=2) + "\n", encoding="utf-8")

    @classmethod
    def load(cls, path: Path) -> "FeatureVocab":
        payload = json.loads(path.read_text(encoding="utf-8"))
        version = int(payload["schema_version"])
        if version != SCHEMA_VERSION:
            raise ValueError(f"Unsupported vocab schema_version {version}; expected {SCHEMA_VERSION}")
        names = tuple(str(n) for n in payload["feature_names"])
        if names != FEATURE_NAMES:
            raise ValueError(f"Feature order mismatch in vocab '{path}'")
        vocabs = {
            name: {str(k): int(v) for k, v in payload["vocabs"][name].items()}
            for name in names
        }
        return cls(schema_version=version, feature_names=names, vocabs=vocabs)
