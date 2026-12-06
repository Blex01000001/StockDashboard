from datetime import datetime

import numpy as np
import plotly.graph_objects as go
import streamlit as st

from stockml import exporter, llm_report, metrics, theme
from stockml.data import feature_matrix, list_datasets

theme.page_header("評估與匯出", "用驗證集挑門檻、用測試集檢查樣本外表現，再匯出給 dashboard 回測")

run = st.session_state.get("run")
if not run:
    with theme.panel("none"):
        theme.empty_state("還沒有訓練結果", ["請先到「訓練」頁按「開始訓練」。"])
    st.stop()

sp = run["split"]
trainer = run["trainer"]
y_va, r_va, p_va = sp.valid["win"].to_numpy(), sp.valid["ret_net"].to_numpy(dtype="float64"), run["p_valid"]
y_te, r_te, p_te = sp.test["win"].to_numpy(), sp.test["ret_net"].to_numpy(dtype="float64"), run["p_test"]
has_test = len(p_te) > 0

# ── 門檻 ──
suggested = metrics.suggest_threshold(p_va, r_va)
with theme.panel("threshold"):
    theme.section("門檻", "分數（淨報酬 > 0 的機率）達到門檻才算模型訊號；預設是驗證集上平均報酬最高的門檻（訊號至少占 5% 且 300 筆，避免挑到小樣本的巧合）")
    mode = st.radio("門檻設定方式", ["直接指定分數", "驗證集分數前 N%"], horizontal=True, key="threshold_mode",
                    help="模型分數常擠在很窄的範圍（例如 0.40 ~ 0.50）；用「前 N%」比猜絕對分數直觀，而且只用驗證集決定，不偷看測試集")
    if mode == "直接指定分數":
        threshold = st.slider("門檻", 0.30, 0.90, float(min(max(suggested, 0.30), 0.90)), 0.01, key="threshold")
    else:
        top_pct = st.slider("驗證集分數前 N%", 1, 50, 10, 1, key="threshold_pct", format="%d%%")
        threshold = metrics.quantile_threshold(p_va, float(top_pct))
        st.caption(f"對應的分數門檻 = {threshold:.4f}")

    def row(p, ret, label):
        mask = p >= threshold
        n = int(mask.sum())
        return label, n, (float((ret[mask] > 0).mean() * 100) if n else float("nan")), (float(ret[mask].mean()) if n else float("nan"))

    for label, p, ret, ok in (("驗證集", p_va, r_va, True), ("測試集（樣本外）", p_te, r_te, has_test)):
        if not ok:
            continue
        _, n, win, avg = row(p, ret, label)
        base_win, base_avg = float((ret > 0).mean() * 100), float(ret.mean())
        st.markdown(f"**{label}**　全部 {len(ret):,} 筆：勝率 {base_win:.1f}%、平均 {base_avg:+.2f}%")
        theme.tiles([
            ("訊號數", f"{n:,}", f"占 {n / len(ret) * 100:.1f}%"),
            ("訊號勝率", "—" if n == 0 else f"{win:.1f}%", f"基準 {base_win:.1f}%", "" if n == 0 else theme.tone_of(win, base_win)),
            ("訊號平均淨報酬", "—" if n == 0 else f"{avg:+.2f}%", f"基準 {base_avg:+.2f}%", "" if n == 0 else theme.tone_of(avg, base_avg)),
        ])

with theme.panel("quantile"):
    theme.section("依分位數的門檻", "門檻由驗證集分數的前 N% 決定；看測試欄位是否仍比基準好（基準 = 全部樣本）")
    qt = metrics.quantile_table(p_va, r_va, p_te, r_te)
    st.dataframe(qt, hide_index=True, width="stretch", column_config={c: st.column_config.NumberColumn(format="%.2f") for c in qt.columns if "%" in c and c != "驗證集前 %"})
    st.caption(f"基準：驗證 勝率 {(r_va > 0).mean() * 100:.1f}%、平均 {r_va.mean():+.2f}%" + (f"；測試 勝率 {(r_te > 0).mean() * 100:.1f}%、平均 {r_te.mean():+.2f}%" if has_test else ""))

theme.tiles([("驗證 AUC", f'{run["auc_valid"]:.3f}', "", "accent"), ("測試 AUC", f'{run["auc_test"]:.3f}', "樣本外", theme.tone_of(run["auc_test"], 0.5))])

# ── 圖表 ──
c1, c2 = st.columns(2)
with c1, theme.panel("sweep"):
    theme.section("門檻與平均淨報酬", "越往右越挑剔；訊號太少時數字不可靠")
    grid = np.round(np.arange(0.30, 0.86, 0.02), 2)
    tv = metrics.threshold_table(p_va, r_va, grid)
    fig = go.Figure()
    fig.add_scatter(x=tv["門檻"], y=tv["平均報酬 %"], name="驗證集", mode="lines+markers", line=dict(color="#6f9bff"))
    if has_test:
        tt = metrics.threshold_table(p_te, r_te, grid)
        fig.add_scatter(x=tt["門檻"], y=tt["平均報酬 %"], name="測試集", mode="lines+markers", line=dict(color="#ffd54f"))
    fig.add_vline(x=threshold, line=dict(color=theme.MUTED, dash="dot"))
    fig.add_hline(y=float(r_va.mean()), line=dict(color=theme.BORDER, dash="dash"), annotation_text="驗證集基準", annotation_font_color=theme.MUTED)
    fig.update_yaxes(ticksuffix="%")
    st.plotly_chart(theme.style_figure(fig, 320), width="stretch")
with c2, theme.panel("count"):
    theme.section("門檻與訊號數 / 勝率")
    fig = go.Figure()
    base = tt if has_test else tv
    fig.add_bar(x=base["門檻"], y=base["訊號數"], name="訊號數", marker_color="#2b3a67")
    fig.add_scatter(x=base["門檻"], y=base["勝率 %"], name="勝率 %", yaxis="y2", mode="lines+markers", line=dict(color="#6f9bff"))
    fig.update_layout(yaxis2=dict(overlaying="y", side="right", showgrid=False, ticksuffix="%"))
    fig.add_vline(x=threshold, line=dict(color=theme.MUTED, dash="dot"))
    st.plotly_chart(theme.style_figure(fig, 320), width="stretch")

c3, c4 = st.columns(2)
with c3, theme.panel("importance"):
    theme.section("特徵重要度", "樹模型：該特徵帶來的分裂增益占比")
    imp = trainer.feature_importance()
    if imp:
        top = sorted(imp.items(), key=lambda kv: kv[1], reverse=True)[:20]
        fig = go.Figure(go.Bar(x=[v * 100 for _, v in top], y=[k for k, _ in top], orientation="h", marker_color=theme.ACCENT))
        fig.update_yaxes(autorange="reversed")
        fig.update_xaxes(ticksuffix="%")
        st.plotly_chart(theme.style_figure(fig, 420, legend=False), width="stretch")
    else:
        curve = trainer.training_curve()
        if curve:
            fig = go.Figure([go.Scatter(y=v, name=k, mode="lines") for k, v in curve.items()])
            st.plotly_chart(theme.style_figure(fig, 420), width="stretch")
        else:
            st.caption("這個模型沒有特徵重要度。")
with c4, theme.panel("calib"):
    theme.section("校準與 ROC", "校準：預測機率越高，實際勝率是否也越高")
    pe, ye = (p_te, y_te) if has_test else (p_va, y_va)
    cal = metrics.calibration_table(ye, pe)
    fig = go.Figure()
    fig.add_scatter(x=[cal["預測"].min(), cal["預測"].max()], y=[cal["預測"].min(), cal["預測"].max()], mode="lines", line=dict(color=theme.BORDER, dash="dash"), name="理想")
    fig.add_scatter(x=cal["預測"], y=cal["實際"], mode="lines+markers", name="實際勝率", line=dict(color="#ffd54f"))
    fig.update_layout(xaxis_title="平均預測機率", yaxis_title="實際勝率")
    st.plotly_chart(theme.style_figure(fig, 200), width="stretch")
    fpr, tpr = metrics.roc_points(ye, pe)
    fig = go.Figure()
    fig.add_scatter(x=[0, 1], y=[0, 1], mode="lines", line=dict(color=theme.BORDER, dash="dash"), name="隨機")
    fig.add_scatter(x=fpr, y=tpr, mode="lines", name="ROC", line=dict(color="#6f9bff"))
    fig.update_layout(xaxis_title="False positive", yaxis_title="True positive")
    st.plotly_chart(theme.style_figure(fig, 200), width="stretch")

if has_test:
    with theme.panel("yearly"):
        theme.section("測試集逐年表現", "訊號 = 分數 ≥ 門檻；看是否每年都贏過全部樣本")
        st.dataframe(metrics.yearly_table(sp.test["trade_date"], p_te, r_te, threshold), hide_index=True, width="stretch",
                     column_config={c: st.column_config.NumberColumn(format="%.2f") for c in ("全部勝率 %", "全部平均報酬 %", "訊號勝率 %", "訊號平均報酬 %")})

# ── 給 LLM 判斷 ──
_ds = next((d for d in list_datasets() if d.name == run["dataset"]), None)
if _ds is not None:
    theme.copy_panel("llm_eval", "給 LLM 判斷：這個模型值不值得用", llm_report.evaluation_report(run, _ds, float(threshold)))

# ── 匯出 ──
with theme.panel("export"):
    theme.section("匯出給 dashboard 回測", "寫出 model.onnx 與 meta.json 到模型庫，並驗證 ONNX 預測與原模型一致")
    default_name = f'{trainer.key}_{run["dataset"]}_{datetime.now():%m%d_%H%M}'
    name = st.text_input("模型名稱", default_name, key="export_name")
    if st.button("匯出模型", type="primary"):
        ds = next((d for d in list_datasets() if d.name == run["dataset"]), None)
        if ds is None:
            st.error("找不到原本的資料集檔案。")
        else:
            at = metrics.threshold_table(p_te, r_te, np.array([threshold])).iloc[0] if has_test else None
            result_metrics = {
                "auc_valid": run["auc_valid"], "auc_test": run["auc_test"], "valid_avg_return": float(r_va.mean()),
                "test_signals": float(at["訊號數"]) if at is not None else float("nan"),
                "test_signal_win_rate": float(at["勝率 %"]) if at is not None else float("nan"),
                "test_signal_avg_return": float(at["平均報酬 %"]) if at is not None else float("nan"),
                "test_base_win_rate": float((r_te > 0).mean() * 100) if has_test else float("nan"),
            }
            try:
                folder, diff = exporter.export_model(trainer, name, ds, run["features"], feature_matrix(sp.valid, run["features"]), train_start=sp.train_start,
                                                     train_end=run["train_end"], valid_end=run["valid_end"], threshold=float(threshold), metrics=result_metrics)
                st.success(f"已匯出到 {folder}（ONNX 與原模型最大差距 {diff:.2e}）。到 dashboard 的「策略回測」選這個模型即可。")
            except Exception as ex:  # noqa: BLE001
                st.error(f"匯出失敗：{ex}")
