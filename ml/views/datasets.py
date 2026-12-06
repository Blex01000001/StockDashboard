import numpy as np
import pandas as pd
import plotly.graph_objects as go
import streamlit as st

from stockml import llm_report, theme
from stockml.data import FEATURE_GROUPS, list_datasets
from views._common import load_dataset_df, no_data_message, pick_dataset

theme.page_header("特徵資料集", "dashboard 匯出的訓練資料：一列 = 一檔股票的一個交易日（特徵 + 標籤）")

datasets = list_datasets()
if not datasets:
    no_data_message()
    st.stop()

with theme.panel("datasets"):
    theme.section("資料集清單", "選擇後，訓練與評估頁都用這一份")
    table = pd.DataFrame([{
        "名稱": d.name, "列數": int(d.meta.get("rows", 0)), "股票數": int(d.meta.get("stocks", 0)),
        "日期範圍": f'{d.meta.get("first_date", "")} ~ {d.meta.get("last_date", "")}', "持有天數": d.hold_days,
        "樣本": "型態訊號日" if d.sample_mode == "signal" else "全部交易日", "還原股價": "是" if d.adjusted else "否",
        "基準勝率 %": float(d.meta.get("win_rate", 0) or 0), "特徵版本": d.feature_version, "匯出時間": d.meta.get("created", ""),
    } for d in datasets])
    st.dataframe(table, hide_index=True, width="stretch", column_config={"列數": st.column_config.NumberColumn(format="%d"), "基準勝率 %": st.column_config.NumberColumn(format="%.2f")})
    ds = pick_dataset()

if ds is None:
    st.stop()
df = load_dataset_df(ds)
win = float(df["win"].mean() * 100)
ret = df["ret_net"].to_numpy(dtype="float64")

theme.tiles([
    ("資料列數", f"{len(df):,}", f'{df["stock_id"].nunique():,} 檔股票'),
    ("日期範圍", f'{df["trade_date"].min()[:7]} ~ {df["trade_date"].max()[:7]}', f'{df["trade_date"].nunique():,} 個交易日'),
    ("標籤", f"持有 {ds.hold_days} 日", f"扣成本 · 券商 {ds.fee_discount * 10:g} 折"),
    ("基準勝率", f"{win:.1f}%", "淨報酬 > 0 的比例", theme.tone_of(win, 50)),
    ("平均淨報酬", f"{ret.mean():+.2f}%", f"中位數 {np.median(ret):+.2f}%", theme.tone_of(ret.mean())),
    ("特徵數", f"{len(ds.features)}", f"版本 {ds.feature_version}"),
])
if ds.sample_mode == "signal":
    st.markdown('<span class="qs-chip warn">型態訊號日樣本：只含手寫多頭型態成立的日子，訓練出的模型適合用來「過濾」型態訊號</span>', unsafe_allow_html=True)

left, right = st.columns(2)
with left, theme.panel("by_year"):
    theme.section("每年樣本數與勝率")
    years = df.assign(year=df["trade_date"].str[:4]).groupby("year").agg(筆數=("win", "size"), 勝率=("win", "mean")).reset_index()
    fig = go.Figure()
    fig.add_bar(x=years["year"], y=years["筆數"], name="樣本數", marker_color="#2b3a67")
    fig.add_scatter(x=years["year"], y=years["勝率"] * 100, name="勝率 %", yaxis="y2", mode="lines+markers", line=dict(color="#6f9bff"))
    fig.update_layout(yaxis2=dict(overlaying="y", side="right", showgrid=False, ticksuffix="%"))
    st.plotly_chart(theme.style_figure(fig, 300), width="stretch")
with right, theme.panel("hist"):
    theme.section("淨報酬分布", "超出 ±30% 的併入兩端")
    clipped = np.clip(ret, -30, 30)
    counts, edges = np.histogram(clipped, bins=60, range=(-30, 30))
    centers = (edges[:-1] + edges[1:]) / 2
    fig = go.Figure(go.Bar(x=centers, y=counts, marker_color=[theme.UP if c > 0 else theme.DOWN for c in centers]))
    fig.update_xaxes(ticksuffix="%")
    st.plotly_chart(theme.style_figure(fig, 300, legend=False), width="stretch")

with theme.panel("missing"):
    theme.section("特徵缺值率", "缺值太多的特徵（例如沒有大盤資料時的 twii_*）可在訓練頁取消勾選")
    missing = (df[ds.features].isna().mean() * 100).sort_values(ascending=False)
    group_of = {f: g for g, names in FEATURE_GROUPS.items() for f in names}
    top = missing.head(25)
    fig = go.Figure(go.Bar(x=top.values, y=top.index, orientation="h", marker_color=[theme.ACCENT if v > 0 else "#2a2e39" for v in top.values],
                           hovertext=[group_of.get(f, "") for f in top.index]))
    fig.update_yaxes(autorange="reversed")
    fig.update_xaxes(ticksuffix="%")
    st.plotly_chart(theme.style_figure(fig, max(260, 22 * len(top) + 60), legend=False), width="stretch")

theme.copy_panel("llm_data", "給 LLM 判斷：資料集夠不夠用", llm_report.dataset_report(ds, df))
