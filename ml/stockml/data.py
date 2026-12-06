"""讀取 dashboard 匯出的特徵資料庫 (SQLite)：資料表 Features (一列 = 一檔股票的一個交易日) 與 Meta。"""
from __future__ import annotations

import sqlite3
from dataclasses import dataclass, field
from pathlib import Path

import numpy as np
import pandas as pd

from .config import DATA_DIR

# 不是模型輸入的欄位：識別、標籤、分析用
NON_FEATURE_COLUMNS = ["stock_id", "trade_date", "ret_net", "win", "exit_date", "is_signal", "pattern_key", "strength"]

# 特徵分組 (只用在畫面上方便勾選；名稱來自 C# FeatureBuilder.Names)
FEATURE_GROUPS = {
    "報酬": ["ret_1", "ret_3", "ret_5", "ret_10", "ret_20", "ret_60"],
    "K 棒": ["gap", "body", "upper_shadow", "lower_shadow", "day_range", "close_pos"],
    "均線": ["ma5_dev", "ma10_dev", "ma20_dev", "ma60_dev", "ma5_slope", "ma20_slope", "ma_bull"],
    "波動與位置": ["vol_20", "atr_14", "dist_high_60", "dist_low_60", "bb_pos"],
    "成交量": ["vol_ratio_5", "vol_ratio_20", "log_amount_20"],
    "技術指標": ["rsi_6", "rsi_12", "macd_dif", "macd_osc", "kd_k", "kd_d", "kd_diff"],
    "大盤": ["twii_ret_1", "twii_ret_5", "twii_ret_20", "twii_ma20_dev", "rel_ret_20"],
}


@dataclass
class Dataset:
    name: str
    path: Path
    meta: dict[str, str] = field(default_factory=dict)

    @property
    def features(self) -> list[str]:
        return [f for f in self.meta.get("features", "").split(",") if f]

    @property
    def hold_days(self) -> int:
        return int(self.meta.get("hold_days", "0") or 0)

    @property
    def fee_discount(self) -> float:
        return float(self.meta.get("fee_discount", "0.2") or 0.2)

    @property
    def adjusted(self) -> bool:
        return self.meta.get("adjusted") == "1"

    @property
    def sample_mode(self) -> str:
        return self.meta.get("sample_mode", "")

    @property
    def feature_version(self) -> int:
        return int(self.meta.get("feature_version", "0") or 0)


def _ro_uri(path: Path) -> str:
    """唯讀 SQLite URI；路徑要做百分比編碼 (資料夾名稱含 # 或 ? 時，直接串字串會被當成 URI 的片段而打不開)"""
    return path.resolve().as_uri() + "?mode=ro"


def _read_meta(path: Path) -> dict[str, str]:
    with sqlite3.connect(_ro_uri(path), uri=True) as con:
        return dict(con.execute("SELECT key, value FROM Meta").fetchall())


def list_datasets(data_dir: Path | None = None) -> list[Dataset]:
    """資料夾裡所有特徵資料庫 (讀不了的檔案略過)"""
    result: list[Dataset] = []
    folder = data_dir or DATA_DIR
    if not folder.exists():
        return result
    for path in sorted(folder.glob("*.db")):
        try:
            result.append(Dataset(path.stem, path, _read_meta(path)))
        except sqlite3.Error:
            continue
    return result


def load_features(dataset: Dataset) -> pd.DataFrame:
    """讀整份特徵資料：特徵欄位轉 float32 (省記憶體；ONNX 推論本來就是 float32)，缺值為 NaN"""
    with sqlite3.connect(_ro_uri(dataset.path), uri=True) as con:
        df = pd.read_sql_query("SELECT * FROM Features", con)
    cols = [c for c in dataset.features if c in df.columns]
    df[cols] = df[cols].astype("float32")
    df["ret_net"] = df["ret_net"].astype("float32")
    return df.sort_values(["trade_date", "stock_id"], kind="stable").reset_index(drop=True)


def feature_matrix(df: pd.DataFrame, features: list[str]) -> np.ndarray:
    return df[features].to_numpy(dtype="float32", copy=True)
