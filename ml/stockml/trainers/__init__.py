"""訓練器登錄：新增模型 = 寫一個 Trainer 子類別並加到 TRAINERS (畫面自動出現)"""
from .base import Trainer
from .lightgbm_trainer import LightGbmTrainer
from .mlp_trainer import MlpTrainer

TRAINERS: dict[str, type[Trainer]] = {t.key: t for t in (LightGbmTrainer, MlpTrainer)}

__all__ = ["Trainer", "TRAINERS", "LightGbmTrainer", "MlpTrainer"]
