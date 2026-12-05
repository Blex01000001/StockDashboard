"""評估：AUC、依門檻的訊號績效 (與回測同樣看「淨報酬」)、校準、逐年績效。"""
from __future__ import annotations

import numpy as np
import pandas as pd
from sklearn.metrics import roc_auc_score, roc_curve


def safe_auc(y: np.ndarray, p: np.ndarray) -> float:
    """只有一種標籤時 AUC 無定義，回傳 nan"""
    return float(roc_auc_score(y, p)) if len(np.unique(y)) == 2 else float("nan")


def roc_points(y: np.ndarray, p: np.ndarray) -> tuple[np.ndarray, np.ndarray]:
    fpr, tpr, _ = roc_curve(y, p)
    return fpr, tpr


def threshold_table(p: np.ndarray, ret: np.ndarray, thresholds: np.ndarray | None = None) -> pd.DataFrame:
    """每個門檻下「分數 ≥ 門檻」的訊號：筆數、占全部比例、勝率、平均與中位淨報酬 (%)"""
    if thresholds is None:
        thresholds = np.round(np.arange(0.30, 0.86, 0.02), 2)
    rows = []
    n_all = len(p)
    for t in thresholds:
        mask = p >= t
        n = int(mask.sum())
        rows.append({
            "門檻": float(t),
            "訊號數": n,
            "占比 %": n / n_all * 100 if n_all else 0.0,
            "勝率 %": float((ret[mask] > 0).mean() * 100) if n else float("nan"),
            "平均報酬 %": float(ret[mask].mean()) if n else float("nan"),
            "中位報酬 %": float(np.median(ret[mask])) if n else float("nan"),
        })
    return pd.DataFrame(rows)


def calibration_table(y: np.ndarray, p: np.ndarray, bins: int = 10) -> pd.DataFrame:
    """預測機率分成 bins 等分位 (每格筆數相近)，比較「平均預測機率」與「實際勝率」"""
    df = pd.DataFrame({"p": p, "y": y})
    df["bin"] = pd.qcut(df["p"], q=bins, duplicates="drop")
    g = df.groupby("bin", observed=True).agg(預測=("p", "mean"), 實際=("y", "mean"), 筆數=("y", "size")).reset_index(drop=True)
    return g


def yearly_table(dates: pd.Series, p: np.ndarray, ret: np.ndarray, threshold: float) -> pd.DataFrame:
    """依年度比較「全部樣本」與「分數 ≥ 門檻的訊號」的勝率與平均報酬"""
    df = pd.DataFrame({"year": dates.str[:4].to_numpy(), "p": p, "ret": ret})
    rows = []
    for year, g in df.groupby("year"):
        sel = g[g["p"] >= threshold]
        rows.append({
            "年度": year,
            "全部筆數": len(g), "全部勝率 %": float((g["ret"] > 0).mean() * 100), "全部平均報酬 %": float(g["ret"].mean()),
            "訊號筆數": len(sel),
            "訊號勝率 %": float((sel["ret"] > 0).mean() * 100) if len(sel) else float("nan"),
            "訊號平均報酬 %": float(sel["ret"].mean()) if len(sel) else float("nan"),
        })
    return pd.DataFrame(rows)


def suggest_threshold(p: np.ndarray, ret: np.ndarray, min_share: float = 0.02) -> float:
    """在驗證集上挑「平均淨報酬最高」的門檻 (訊號至少占全部 min_share，避免只剩幾筆湊出的高報酬)；挑不到回傳 0.5"""
    table = threshold_table(p, ret)
    table = table[table["占比 %"] >= min_share * 100].dropna(subset=["平均報酬 %"])
    if table.empty:
        return 0.5
    return float(table.sort_values("平均報酬 %", ascending=False).iloc[0]["門檻"])
