import json
import shutil

import pandas as pd
import streamlit as st

from stockml import exporter, theme
from stockml.config import MODEL_DIR

theme.page_header("模型庫", "已匯出的模型（dashboard 回測頁可直接選用）")

models = exporter.list_models()
if not models:
    with theme.panel("none"):
        theme.empty_state("模型庫是空的", [f"位置：{MODEL_DIR}", "訓練完成後，在「評估與匯出」頁匯出。"])
    st.stop()

with theme.panel("list"):
    theme.section("模型清單")
    rows = []
    for folder, meta in models:
        m = meta.get("metrics", {})
        rows.append({
            "名稱": meta.get("name", folder.name), "類型": meta.get("model_type", ""), "持有天數": meta.get("hold_days"), "特徵數": len(meta.get("features", [])),
            "訓練期": f'{meta.get("train_start", "")} ~ {meta.get("train_end", "")}', "驗證截止": meta.get("valid_end", ""), "門檻": meta.get("threshold"),
            "測試 AUC": m.get("auc_test"), "測試訊號勝率 %": m.get("test_signal_win_rate"), "測試訊號平均報酬 %": m.get("test_signal_avg_return"),
            "匯出時間": meta.get("created", ""),
        })
    st.dataframe(pd.DataFrame(rows), hide_index=True, width="stretch", column_config={
        "門檻": st.column_config.NumberColumn(format="%.2f"), "測試 AUC": st.column_config.NumberColumn(format="%.3f"),
        "測試訊號勝率 %": st.column_config.NumberColumn(format="%.1f"), "測試訊號平均報酬 %": st.column_config.NumberColumn(format="%.2f")})

with theme.panel("detail"):
    theme.section("詳細內容與管理")
    names = {folder.name: (folder, meta) for folder, meta in models}
    chosen = st.selectbox("模型", list(names), key="model_pick")
    folder, meta = names[chosen]
    st.markdown(f'<span class="qs-chip">特徵版本 {meta.get("feature_version")}</span><span class="qs-chip">{"還原股價" if meta.get("adjusted") else "原始價"}</span>'
                f'<span class="qs-chip">樣本：{"型態訊號日" if meta.get("sample_mode") == "signal" else "全部交易日"}</span>', unsafe_allow_html=True)
    with st.expander("meta.json"):
        st.code(json.dumps(meta, ensure_ascii=False, indent=2), language="json")
    confirm = st.checkbox(f"我要刪除「{chosen}」", key=f"del_{chosen}")
    if st.button("刪除模型", disabled=not confirm):
        shutil.rmtree(folder, ignore_errors=True)
        st.rerun()
