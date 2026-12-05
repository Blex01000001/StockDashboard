"""把訓練好的模型寫成模型庫資料夾：model.onnx + meta.json，並用 onnxruntime 驗證與原模型的預測一致。"""
from __future__ import annotations

import json
import re
import shutil
from datetime import datetime
from pathlib import Path

import numpy as np

from .config import META_SCHEMA, MODEL_DIR
from .data import Dataset
from .trainers.base import Trainer


def safe_name(name: str) -> str:
    """資料夾名稱：只留中英文、數字、底線、減號"""
    cleaned = re.sub(r"[^\w\-]+", "_", name.strip(), flags=re.UNICODE).strip("_")
    return cleaned


def onnx_predict(path: Path, onnx_meta: dict, x: np.ndarray) -> np.ndarray:
    """用 onnxruntime 照 meta.json 的約定做推論 (C# 端做的是同一件事)"""
    import onnxruntime as ort

    x = x.astype("float32", copy=True)
    if onnx_meta.get("fill") is not None:
        fill = np.asarray(onnx_meta["fill"], dtype="float32")
        x = np.where(np.isnan(x), fill, x)
    if onnx_meta.get("mean") is not None:
        x = (x - np.asarray(onnx_meta["mean"], dtype="float32")) / np.asarray(onnx_meta["std"], dtype="float32")
    sess = ort.InferenceSession(str(path), providers=["CPUExecutionProvider"])
    out = sess.run([onnx_meta["output"]], {onnx_meta["input"]: x.astype("float32")})[0]
    out = np.asarray(out)
    if out.ndim == 2 and out.shape[1] > 1:
        out = out[:, onnx_meta.get("output_index", 1)]
    return out.reshape(-1)


def export_model(trainer: Trainer, name: str, dataset: Dataset, features: list[str], x_check: np.ndarray, *, train_start: str, train_end: str,
                 valid_end: str, threshold: float, metrics: dict[str, float], model_dir: Path | None = None) -> tuple[Path, float]:
    """寫出模型資料夾，回傳 (資料夾, 原模型與 ONNX 預測的最大差距)；差距超過 1e-3 視為轉換失敗並丟出例外。"""
    folder = (model_dir or MODEL_DIR) / safe_name(name)
    if not safe_name(name):
        raise ValueError("模型名稱不能是空的。")
    if folder.exists():
        shutil.rmtree(folder)
    folder.mkdir(parents=True)
    try:
        onnx_meta = trainer.export_onnx(folder / "model.onnx", features)
        sample = x_check[: min(2000, len(x_check))]
        diff = float(np.max(np.abs(onnx_predict(folder / "model.onnx", onnx_meta, sample) - trainer.predict_proba(sample)))) if len(sample) else 0.0
        if diff > 1e-3:
            raise RuntimeError(f"ONNX 預測與原模型不一致 (最大差距 {diff:.5f})，已取消匯出。")
        meta = {
            "schema": META_SCHEMA, "name": name, "created": datetime.now().strftime("%Y-%m-%d %H:%M:%S"), "model_type": trainer.key,
            "feature_version": dataset.feature_version, "features": features, "hold_days": dataset.hold_days, "fee_discount": dataset.fee_discount,
            "adjusted": dataset.adjusted, "sample_mode": dataset.sample_mode, "train_start": train_start, "train_end": train_end,
            "valid_end": valid_end, "threshold": threshold, "metrics": {k: (None if v != v else v) for k, v in metrics.items()}, "onnx": onnx_meta,
        }
        (folder / "meta.json").write_text(json.dumps(meta, ensure_ascii=False, indent=2), encoding="utf-8")
        return folder, diff
    except Exception:
        shutil.rmtree(folder, ignore_errors=True)
        raise


def list_models(model_dir: Path | None = None) -> list[tuple[Path, dict]]:
    folder = model_dir or MODEL_DIR
    result = []
    if folder.exists():
        for meta_path in sorted(folder.glob("*/meta.json")):
            try:
                result.append((meta_path.parent, json.loads(meta_path.read_text(encoding="utf-8"))))
            except (OSError, ValueError):
                continue
    return result
