from __future__ import annotations

from pathlib import Path
from typing import Any

import warnings

import numpy as np

from .base import Trainer

# lightgbm 4.6 以上建議改用 eval_X / eval_y，但舊版沒有這兩個參數；為了相容兩邊，維持 eval_set 並略過這個棄用提示
warnings.filterwarnings("ignore", message="The argument 'eval_set' is deprecated")


class LightGbmTrainer(Trainer):
    key = "lightgbm"
    label = "LightGBM（梯度提升樹）"

    @classmethod
    def available(cls):
        try:
            import lightgbm  # noqa: F401
            import onnxmltools  # noqa: F401
            return True, ""
        except ImportError as ex:
            return False, f"缺少套件：{ex.name}"

    @classmethod
    def default_params(cls) -> dict[str, Any]:
        return {
            "n_estimators": 600, "learning_rate": 0.03, "num_leaves": 31, "min_child_samples": 200,
            "subsample": 0.8, "colsample_bytree": 0.8, "reg_lambda": 5.0, "early_stopping_rounds": 50, "seed": 42,
        }

    @classmethod
    def param_help(cls) -> dict[str, str]:
        return {
            "n_estimators": "最多幾棵樹 (會被提早停止限制)",
            "learning_rate": "學習率：越小越穩、需要越多棵樹",
            "num_leaves": "每棵樹最多幾片葉子：越大越容易過擬合",
            "min_child_samples": "每片葉子至少幾筆樣本：越大越保守 (金融資料雜訊多，建議不要太小)",
            "subsample": "每棵樹隨機取用的樣本比例",
            "colsample_bytree": "每棵樹隨機取用的特徵比例",
            "reg_lambda": "L2 正則化強度",
            "early_stopping_rounds": "驗證集 AUC 連續幾輪沒進步就停止",
            "seed": "隨機種子 (固定後結果可重現)",
        }

    def fit(self, x_train, y_train, x_valid, y_valid, feature_names, params, log=lambda msg: None):
        import lightgbm as lgb

        p = {**self.default_params(), **params}
        self.model = lgb.LGBMClassifier(
            n_estimators=int(p["n_estimators"]), learning_rate=float(p["learning_rate"]), num_leaves=int(p["num_leaves"]),
            min_child_samples=int(p["min_child_samples"]), subsample=float(p["subsample"]), subsample_freq=1,
            colsample_bytree=float(p["colsample_bytree"]), reg_lambda=float(p["reg_lambda"]),
            random_state=int(p["seed"]), n_jobs=-1, verbose=-1,
        )
        self._evals: dict = {}
        self.model.fit(
            x_train, y_train, eval_set=[(x_train, y_train), (x_valid, y_valid)], eval_names=["train", "valid"], eval_metric="auc",
            callbacks=[lgb.early_stopping(int(p["early_stopping_rounds"]), verbose=False), lgb.record_evaluation(self._evals)],
        )
        self.feature_names = list(feature_names)
        log(f"完成：{self.model.best_iteration_} 棵樹")

    def predict_proba(self, x):
        return self.model.predict_proba(x)[:, 1]

    def feature_importance(self):
        gain = self.model.booster_.feature_importance(importance_type="gain")
        total = float(gain.sum()) or 1.0
        return {name: float(g) / total for name, g in zip(self.feature_names, gain)}

    def training_curve(self):
        if not getattr(self, "_evals", None):
            return None
        return {"train AUC": self._evals["train"]["auc"], "valid AUC": self._evals["valid"]["auc"]}

    def export_onnx(self, path: Path, feature_names):
        from onnxmltools import convert_lightgbm
        from onnxmltools.convert.common.data_types import FloatTensorType

        onx = convert_lightgbm(self.model, initial_types=[("features", FloatTensorType([None, len(feature_names)]))], zipmap=False, target_opset=15)
        path.write_bytes(onx.SerializeToString())
        # 缺值 (NaN) 由 LightGBM 樹自己處理，不需要填補或標準化
        return {"file": path.name, "input": "features", "output": "probabilities", "output_index": 1, "fill": None, "mean": None, "std": None}
