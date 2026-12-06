"""產生「貼給 LLM 判斷」用的純文字報告 (Markdown)。

每個畫面都有一份：資料集檢查、訓練結果、評估與匯出。報告開頭固定附上任務背景，
結尾列出希望 LLM 回答的問題，使用者按「複製」後直接貼進對話即可。
這個檔案只組字串 (不碰 streamlit)，方便測試。
"""
from __future__ import annotations

import numpy as np
import pandas as pd

from . import metrics

BACKGROUND = """# 背景
我在做台股的機器學習選股輔助（個人專案，非資訊本科，請用繁體中文、白話說明）。
- 樣本：手寫 K 線型態成立的日子（一列 = 一檔股票的一個交易日），特徵都是比例／無單位數值，只用當天收盤以前的資料。
- 標籤 win：型態成立隔天開盤進場、持有 N 個交易日後收盤賣出，扣掉手續費與證交稅後淨報酬 > 0 為 1，否則 0（和我的回測規則一致）。
- 模型：輸出「淨報酬 > 0 的機率」，之後在回測裡當作過濾條件，只留下分數 ≥ 門檻的型態訊號。
- 切分：依日期先後切成 訓練／驗證／測試（標籤跨段的列已丟掉，不會洩漏）；門檻只用驗證集挑，測試集最後才看。
- 已知限制：股票池可能有存活者偏誤；特徵目前只有價量、技術指標與加權指數，沒有三大法人、基本面。"""


def _md_table(df: pd.DataFrame, floats: int = 2, limit: int | None = None) -> str:
    if limit is not None:
        df = df.head(limit)
    cols = list(df.columns)
    lines = ["| " + " | ".join(str(c) for c in cols) + " |", "|" + "|".join("---" for _ in cols) + "|"]
    for _, row in df.iterrows():
        cells = []
        for c in cols:
            v = row[c]
            if isinstance(v, (float, np.floating)):
                cells.append("—" if v != v else f"{v:.{floats}f}")
            else:
                cells.append(str(v))
        lines.append("| " + " | ".join(cells) + " |")
    return "\n".join(lines)


def _pct(x: float) -> str:
    return "—" if x != x else f"{x:.1f}%"


def dataset_report(ds, df: pd.DataFrame) -> str:
    """資料集檢查：樣本夠不夠、年度分布、缺值、報酬分布"""
    ret = df["ret_net"].to_numpy(dtype="float64")
    years = df.assign(年度=df["trade_date"].str[:4]).groupby("年度").agg(筆數=("win", "size"), 勝率=("win", lambda s: s.mean() * 100), 平均淨報酬=("ret_net", "mean")).reset_index()
    nan_rate = (df[ds.features].isna().mean() * 100).sort_values(ascending=False)
    nan_tbl = pd.DataFrame({"特徵": nan_rate.index, "缺值率 %": nan_rate.to_numpy()})
    nan_tbl = nan_tbl[nan_tbl["缺值率 %"] > 0]
    q = np.percentile(ret, [1, 5, 25, 50, 75, 95, 99])
    patterns = df["pattern_key"].fillna("(無)").value_counts() if "pattern_key" in df else pd.Series(dtype=int)

    parts = [BACKGROUND, "", "# 資料集概況",
             f"- 名稱：{ds.name}；樣本取法：{'型態訊號日' if ds.sample_mode == 'signal' else '全部交易日'}；還原股價：{'是' if ds.adjusted else '否'}；特徵版本：{ds.feature_version}",
             f"- 標籤：持有 {ds.hold_days} 個交易日、券商 {ds.fee_discount * 10:g} 折",
             f"- 列數：{len(df):,}；股票數：{df['stock_id'].nunique():,}；日期：{df['trade_date'].min()} ~ {df['trade_date'].max()}",
             f"- 基準勝率：{df['win'].mean() * 100:.2f}%；平均淨報酬：{ret.mean():+.2f}%；中位數：{np.median(ret):+.2f}%",
             f"- 淨報酬分位數（1/5/25/50/75/95/99%）：" + " / ".join(f"{v:+.1f}%" for v in q)]
    if len(patterns):
        parts.append("- 型態分布：" + "、".join(f"{k} {v:,}" for k, v in patterns.items()))
    parts += ["", "## 每年樣本數、勝率、平均淨報酬", _md_table(years)]
    parts += ["", "## 有缺值的特徵（缺值率 %）", _md_table(nan_tbl, limit=15) if len(nan_tbl) else "（沒有缺值）"]
    parts += ["", "# 請你判斷",
              "1. 樣本數與年度分布夠不夠訓練？有沒有哪幾年樣本特別少或勝率異常（例如極端行情、制度改變），需要排除或特別處理？",
              "2. 基準勝率與報酬分布有沒有異常（例如極端值、漲跌停鎖死造成的失真）？",
              "3. 缺值多的特徵建議保留還是取消？",
              "4. 訓練／驗證／測試的日期切分，你建議切在哪裡？理由？"]
    return "\n".join(parts)


def training_report(run: dict, ds) -> str:
    """訓練結果：切分、參數、特徵、AUC（含訓練集，用來看過擬合）"""
    sp = run["split"]
    auc_tr = run.get("auc_train", float("nan"))
    trainer = run["trainer"]
    n_trees = getattr(getattr(trainer, "model", None), "best_iteration_", None)
    parts = [BACKGROUND, "", "# 訓練設定",
             f"- 資料集：{ds.name}（持有 {ds.hold_days} 日，基準勝率 {sp.train['win'].mean() * 100:.1f}%（訓練集））",
             f"- 切分：訓練 {sp.train_start} ~ {run['train_end']}（{len(sp.train):,} 筆）；驗證 ~ {run['valid_end']}（{len(sp.valid):,} 筆）；測試 > {run['valid_end']}（{len(sp.test):,} 筆）；因標籤跨段丟掉 {sp.dropped:,} 筆",
             f"- 模型：{trainer.label}" + (f"，實際使用 {n_trees} 棵樹（提早停止）" if n_trees else ""),
             "- 參數：" + "、".join(f"{k}={v}" for k, v in run["params"].items()),
             f"- 特徵（{len(run['features'])} 個）：" + "、".join(run["features"]),
             "", "# 結果",
             f"- 訓練 AUC：{auc_tr:.3f}；驗證 AUC：{run['auc_valid']:.3f}；測試 AUC：{run['auc_test']:.3f}（0.5 = 沒有預測力）",
             f"- 訓練耗時：{run['duration']:.1f} 秒"]
    imp = trainer.feature_importance()
    if imp:
        top = sorted(imp.items(), key=lambda kv: kv[1], reverse=True)[:10]
        parts.append("- 特徵重要度前 10：" + "、".join(f"{k} {v * 100:.1f}%" for k, v in top))
    parts += ["", "# 請你判斷",
              "1. 訓練 AUC 與驗證／測試 AUC 的差距，代表有過擬合嗎？該怎麼調整參數（num_leaves、min_child_samples、學習率、正則化）？",
              "2. 驗證與測試 AUC 差很多的話，可能原因是什麼（市場環境改變、樣本太少、切分位置）？",
              "3. 重要度集中在哪些特徵？有沒有看起來只是在區分「哪種股票」而不是型態好壞的特徵（例如成交金額），建議移除嗎？",
              "4. 下一輪我該先改什麼？（請給具體數值）"]
    return "\n".join(parts)


def evaluation_report(run: dict, ds, threshold: float) -> str:
    """評估：門檻掃描、選定門檻的樣本外績效、逐年、校準、重要度"""
    sp = run["split"]
    y_te, r_te, p_te = sp.test["win"].to_numpy(), sp.test["ret_net"].to_numpy(dtype="float64"), run["p_test"]
    r_va, p_va = sp.valid["ret_net"].to_numpy(dtype="float64"), run["p_valid"]
    has_test = len(p_te) > 0
    grid = np.round(np.arange(0.40, 0.76, 0.05), 2)

    def stat(p, r, label):
        m = p >= threshold
        n = int(m.sum())
        win = float((r[m] > 0).mean() * 100) if n else float("nan")
        avg = float(r[m].mean()) if n else float("nan")
        return f"- {label}：全部 {len(r):,} 筆，勝率 {(r > 0).mean() * 100:.1f}%、平均 {r.mean():+.2f}%；門檻 {threshold:.2f} 的訊號 {n:,} 筆（{n / len(r) * 100 if len(r) else 0:.1f}%），勝率 {_pct(win)}、平均淨報酬 {'—' if avg != avg else f'{avg:+.2f}%'}"

    parts = [BACKGROUND, "", "# 模型與門檻",
             f"- 資料集 {ds.name}，持有 {ds.hold_days} 日；{run['trainer'].label}；特徵 {len(run['features'])} 個",
             f"- AUC：驗證 {run['auc_valid']:.3f}、測試 {run['auc_test']:.3f}（訓練 {run.get('auc_train', float('nan')):.3f}）",
             f"- 選定門檻：{threshold:.2f}（預設由驗證集挑平均報酬最高者）",
             stat(p_va, r_va, "驗證集")]
    if has_test:
        parts.append(stat(p_te, r_te, "測試集（樣本外）"))
        parts += ["", "## 門檻掃描：測試集", _md_table(metrics.threshold_table(p_te, r_te, grid))]
    parts += ["", "## 依驗證集分位數的門檻（分數常擠在很窄的範圍，用前 N% 比較直觀）", _md_table(metrics.quantile_table(p_va, r_va, p_te, r_te), floats=2)]
    parts += ["", "## 門檻掃描：驗證集", _md_table(metrics.threshold_table(p_va, r_va, grid))]
    if has_test:
        parts += ["", "## 測試集逐年（訊號 = 分數 ≥ 門檻）", _md_table(metrics.yearly_table(sp.test["trade_date"], p_te, r_te, threshold))]
        parts += ["", "## 校準（測試集，預測機率分 10 等分位）", _md_table(metrics.calibration_table(y_te, p_te), floats=3)]
    imp = run["trainer"].feature_importance()
    if imp:
        top = sorted(imp.items(), key=lambda kv: kv[1], reverse=True)[:15]
        parts += ["", "## 特徵重要度前 15", "、".join(f"{k} {v * 100:.1f}%" for k, v in top)]
    parts += ["", "# 請你判斷",
              "1. 這個模型在樣本外有沒有真的比基準好？差異是否大到不像運氣（考慮訊號筆數與逐年是否一致）？",
              "2. 門檻選得合理嗎（訊號筆數夠不夠、有沒有挑到小樣本的巧合）？驗證集與測試集在各門檻下的趨勢一致嗎？有沒有過擬合門檻的跡象？",
              "3. 校準是否大致單調（預測機率越高、實際勝率越高）？",
              "4. 要不要匯出到 dashboard 回測？如果要，建議的回測驗證方式與要注意什麼？如果不要，下一步怎麼改？"]
    return "\n".join(parts)
