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


def suggest_threshold(p: np.ndarray, ret: np.ndarray, min_share: float = 0.05, min_count: int = 300) -> float:
    """在驗證集上挑「平均淨報酬最高」的門檻。
    訊號至少要占全部 min_share 且至少 min_count 筆，避免挑到只有幾十筆湊出的高報酬 (那種數字到樣本外多半消失)；
    樣本太少湊不到 min_count 時只要求占比；還是挑不到回傳 0.5。"""
    table = threshold_table(p, ret).dropna(subset=["平均報酬 %"])
    big = table[table["占比 %"] >= min_share * 100]
    for cand in (big[big["訊號數"] >= min_count], big):
        if not cand.empty:
            return float(cand.sort_values("平均報酬 %", ascending=False).iloc[0]["門檻"])
    return 0.5


def quantile_threshold(p_valid: np.ndarray, top_pct: float) -> float:
    """「驗證集分數前 top_pct %」對應的分數門檻 (只用驗證集決定，不偷看測試集)"""
    return float(np.quantile(p_valid, 1 - top_pct / 100))


def quantile_table(p_valid: np.ndarray, r_valid: np.ndarray, p_test: np.ndarray, r_test: np.ndarray, pcts=(5, 10, 20, 30, 50)) -> pd.DataFrame:
    """依驗證集分位數決定門檻 (分數前 5%、10%…)，列出該門檻在驗證集與測試集的訊號數、勝率、平均淨報酬。
    模型分數常常擠在很窄的範圍，用分位數比直接猜 0.45 之類的絕對值直觀。"""
    rows = []
    for pct in pcts:
        t = quantile_threshold(p_valid, pct)
        row = {"驗證集前 %": pct, "門檻分數": round(t, 4)}
        for label, p, r in (("驗證", p_valid, r_valid), ("測試", p_test, r_test)):
            if len(p) == 0:
                continue
            m = p >= t
            n = int(m.sum())
            row[f"{label}訊號數"] = n
            row[f"{label}勝率 %"] = float((r[m] > 0).mean() * 100) if n else float("nan")
            row[f"{label}平均報酬 %"] = float(r[m].mean()) if n else float("nan")
        rows.append(row)
    return pd.DataFrame(rows)
