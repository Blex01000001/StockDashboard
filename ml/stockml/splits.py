"""時間切分 (訓練 / 驗證 / 測試依日期先後，絕不隨機切)。

標籤要看未來 N 個交易日 (出場日 exit_date)，所以訓練、驗證各自要求「出場日也在該段結束日以前」：
這樣訓練標籤不會跨進驗證期、驗證標籤不會跨進測試期 (等於自動留了 N 日的空隙，避免標籤重疊造成的資料洩漏)。
"""
from __future__ import annotations

from dataclasses import dataclass

import pandas as pd


@dataclass
class Split:
    train: pd.DataFrame
    valid: pd.DataFrame
    test: pd.DataFrame
    train_start: str
    train_end: str
    valid_end: str
    dropped: int  # 因留空隙 (標籤跨段) 而丟掉的列數


def default_dates(df: pd.DataFrame, train_frac: float = 0.6, valid_frac: float = 0.2) -> tuple[str, str]:
    """依「不重複的交易日」切分：前 60% 訓練、接著 20% 驗證、最後 20% 測試"""
    dates = sorted(df["trade_date"].unique())
    train_end = dates[max(0, int(len(dates) * train_frac) - 1)]
    valid_end = dates[max(0, int(len(dates) * (train_frac + valid_frac)) - 1)]
    return train_end, valid_end


def time_split(df: pd.DataFrame, train_end: str, valid_end: str) -> Split:
    if train_end >= valid_end:
        raise ValueError("訓練截止日必須早於驗證截止日。")
    train = df[(df["trade_date"] <= train_end) & (df["exit_date"] <= train_end)]
    valid = df[(df["trade_date"] > train_end) & (df["trade_date"] <= valid_end) & (df["exit_date"] <= valid_end)]
    test = df[df["trade_date"] > valid_end]
    first = df["trade_date"].min() if len(df) else ""
    dropped = len(df[df["trade_date"] <= valid_end]) - len(train) - len(valid)
    return Split(train, valid, test, first, train_end, valid_end, dropped)
