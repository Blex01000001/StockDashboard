"""各頁共用：目前選的資料集 (所有頁面共用同一份選擇) 與載入快取"""
from __future__ import annotations

import streamlit as st

from stockml.data import Dataset, list_datasets, load_features


@st.cache_resource(show_spinner="讀取特徵資料…", max_entries=2)
def load_cached(path: str, mtime: float):
    """依檔案路徑與修改時間快取 (重新匯出同名資料集後會自動重讀)；用 cache_resource 避免每次複製整份資料"""
    ds = next(d for d in list_datasets() if str(d.path) == path)
    return load_features(ds)


def pick_dataset(key: str = "dataset_name") -> Dataset | None:
    datasets = list_datasets()
    if not datasets:
        return None
    names = [d.name for d in datasets]
    if st.session_state.get(key) not in names:
        st.session_state[key] = names[0]
    chosen = st.selectbox("資料集", names, key=key)
    return next(d for d in datasets if d.name == chosen)


def load_dataset_df(ds: Dataset):
    return load_cached(str(ds.path), ds.path.stat().st_mtime)


def no_data_message() -> None:
    from stockml import theme
    from stockml.config import DATA_DIR

    with theme.panel("empty"):
        theme.empty_state("還沒有特徵資料集", [
            "請先到 dashboard 左側的「機器學習」頁，按「匯出特徵資料」。",
            f"匯出的檔案會放在：{DATA_DIR}",
            "沒有真實資料想先試用介面：在 ml 資料夾執行 python make_demo_data.py 產生示範資料。",
        ])
