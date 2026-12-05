"""股票 ML 訓練介面 (Streamlit) 入口。從 dashboard 的「機器學習」頁啟動，也可自己執行：streamlit run app.py"""
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))

import streamlit as st  # noqa: E402

from stockml import theme  # noqa: E402
from stockml.config import DATA_DIR, MODEL_DIR  # noqa: E402

st.set_page_config(page_title="QUANT STACK · ML LAB", page_icon=":material/model_training:", layout="wide", initial_sidebar_state="expanded")
theme.apply_theme()
st.logo(str(Path(__file__).parent / "assets" / "brand.svg"), size="large")

pages = [
    st.Page("views/datasets.py", title="特徵資料集", icon=":material/database:", url_path="datasets", default=True),
    st.Page("views/training.py", title="訓練", icon=":material/tune:", url_path="training"),
    st.Page("views/evaluation.py", title="評估與匯出", icon=":material/query_stats:", url_path="evaluation"),
    st.Page("views/models.py", title="模型庫", icon=":material/inventory_2:", url_path="models"),
]
navigation = st.navigation(pages)
st.sidebar.markdown(f'<div class="qs-side-note">資料：{DATA_DIR}<br>模型：{MODEL_DIR}</div>', unsafe_allow_html=True)
navigation.run()
