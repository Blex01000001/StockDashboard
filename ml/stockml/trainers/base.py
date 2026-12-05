"""訓練器介面：每種模型 (LightGBM、MLP …) 實作這個類別，畫面與匯出程式只認這個介面。

ONNX 約定 (C# 回測端依 meta.json 的 onnx 區塊使用，換模型時 C# 不用改)：
  - 輸入：float32 [N, 特徵數]，名稱 "features"，欄位順序 = meta.json 的 features
  - 輸出：「淨報酬 > 0 的機率」；可以是 [N, 2] (取 output_index 欄) 或 [N] / [N, 1]
  - 缺值與標準化：模型自己處理 (LightGBM) 或寫在 onnx.fill / onnx.mean / onnx.std，由 C# 在送進模型前套用
"""
from __future__ import annotations

from abc import ABC, abstractmethod
from pathlib import Path
from typing import Any

import numpy as np


class Trainer(ABC):
    key: str = ""
    label: str = ""

    @classmethod
    def available(cls) -> tuple[bool, str]:
        """(能不能用, 不能用的原因)：例如沒裝 PyTorch"""
        return True, ""

    @classmethod
    @abstractmethod
    def default_params(cls) -> dict[str, Any]: ...

    @classmethod
    def param_help(cls) -> dict[str, str]:
        return {}

    @abstractmethod
    def fit(self, x_train: np.ndarray, y_train: np.ndarray, x_valid: np.ndarray, y_valid: np.ndarray,
            feature_names: list[str], params: dict[str, Any], log=lambda msg: None) -> None: ...

    @abstractmethod
    def predict_proba(self, x: np.ndarray) -> np.ndarray:
        """回傳「淨報酬 > 0」的機率，形狀 [N]"""

    def feature_importance(self) -> dict[str, float] | None:
        return None

    @abstractmethod
    def export_onnx(self, path: Path, feature_names: list[str]) -> dict[str, Any]:
        """寫出 ONNX 檔，回傳 meta.json 的 onnx 區塊 (input / output / output_index / fill / mean / std)"""

    def training_curve(self) -> dict[str, list[float]] | None:
        """每輪的訓練／驗證損失 (畫學習曲線用)"""
        return None
