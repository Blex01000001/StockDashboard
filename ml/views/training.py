import time

import numpy as np
import streamlit as st

from stockml import llm_report, metrics, splits, theme
from stockml.data import FEATURE_GROUPS, feature_matrix
from stockml.trainers import TRAINERS
from views._common import load_dataset_df, no_data_message, pick_dataset

theme.page_header("訓練", "選擇資料切分、特徵與模型，按「開始訓練」")

with theme.panel("pick"):
    ds = pick_dataset()
if ds is None:
    no_data_message()
    st.stop()
df = load_dataset_df(ds)
dates = sorted(df["trade_date"].unique())
def_train_end, def_valid_end = splits.default_dates(df)

# ── 資料切分 ──
col_split, col_model = st.columns([1, 1])
with col_split, theme.panel("split"):
    theme.section("資料切分", "依日期先後切；標籤跨段的列自動丟掉（避免資料洩漏）")
    c1, c2 = st.columns(2)
    train_end = c1.select_slider("訓練截止日", options=dates, value=st.session_state.get("train_end", def_train_end), key="train_end")
    valid_idx = [d for d in dates if d > train_end]
    if not valid_idx:
        st.error("訓練截止日太晚，沒有資料可當驗證與測試。")
        st.stop()
    valid_default = st.session_state.get("valid_end", def_valid_end)
    valid_end = c2.select_slider("驗證截止日", options=valid_idx, value=valid_default if valid_default in valid_idx else valid_idx[len(valid_idx) // 2], key="valid_end")
    sp = splits.time_split(df, train_end, valid_end)
    theme.tiles([
        ("訓練", f"{len(sp.train):,}", f"{sp.train_start} ~ {train_end}"),
        ("驗證", f"{len(sp.valid):,}", f"~ {valid_end}（調參、決定門檻）"),
        ("測試", f"{len(sp.test):,}", f"> {valid_end}（最後才看）"),
        ("丟掉的列", f"{sp.dropped:,}", f"標籤跨段（持有 {ds.hold_days} 日）"),
    ])
    st.caption("測試集只用來最後評估，不參與訓練與門檻選擇；在 dashboard 回測時，請把「樣本切分日」設為驗證截止日之後。")

# ── 模型 ──
with col_model, theme.panel("model"):
    theme.section("模型")
    options = {k: t for k, t in TRAINERS.items()}
    labels = {}
    for k, t in options.items():
        ok, why = t.available()
        labels[k] = t.label + ("" if ok else "（未安裝）")
    key = st.radio("模型類型", list(options), format_func=lambda k: labels[k], horizontal=True, key="trainer_key")
    trainer_cls = options[key]
    ok, why = trainer_cls.available()
    if not ok:
        st.warning(why)
    params = {}
    defaults = trainer_cls.default_params()
    helps = trainer_cls.param_help()
    with st.expander("模型參數", expanded=False):
        cols = st.columns(2)
        for i, (name, value) in enumerate(defaults.items()):
            widget_key = f"param_{key}_{name}"
            with cols[i % 2]:
                if isinstance(value, bool):
                    params[name] = st.checkbox(name, value, key=widget_key, help=helps.get(name))
                elif isinstance(value, int):
                    params[name] = st.number_input(name, value=value, step=1, key=widget_key, help=helps.get(name))
                elif isinstance(value, float):
                    params[name] = st.number_input(name, value=value, format="%g", key=widget_key, help=helps.get(name))
                else:
                    params[name] = st.text_input(name, value=value, key=widget_key, help=helps.get(name))

# ── 特徵 ──
with theme.panel("features"):
    theme.section("特徵", "取消勾選的特徵不參與訓練（匯出模型後，回測會依模型記錄的特徵清單計算）")
    available = set(ds.features)
    selected: list[str] = []
    for group, names in FEATURE_GROUPS.items():
        names = [n for n in names if n in available]
        if not names:
            continue
        c_label, c_pills = st.columns([1, 9])
        c_label.markdown(f"**{group}**")
        chosen = c_pills.pills(group, names, selection_mode="multi", default=names, key=f"feat_{group}", label_visibility="collapsed")
        selected += chosen or []
    # 資料集有、但不在分組裡的新特徵一律加上 (以後 C# 新增特徵時不會被漏掉)
    grouped = {n for names in FEATURE_GROUPS.values() for n in names}
    extra = [n for n in ds.features if n not in grouped]
    selected += extra
    ordered = [n for n in ds.features if n in set(selected)]
    st.caption(f"已選 {len(ordered)} / {len(ds.features)} 個特徵")

st.markdown("")
run_clicked = st.button("開始訓練", type="primary", disabled=not ok or len(ordered) == 0 or len(sp.train) < 100 or len(sp.valid) < 50)
if len(sp.train) < 100 or len(sp.valid) < 50:
    st.markdown('<span class="qs-chip warn">訓練或驗證樣本太少，請調整切分日期</span>', unsafe_allow_html=True)

if run_clicked:
    trainer = trainer_cls()
    logs: list[str] = []
    started = time.time()
    with st.status("訓練中…", expanded=True) as status:
        try:
            x_tr, x_va, x_te = (feature_matrix(d, ordered) for d in (sp.train, sp.valid, sp.test))
            y_tr, y_va = sp.train["win"].to_numpy(), sp.valid["win"].to_numpy()
            trainer.fit(x_tr, y_tr, x_va, y_va, ordered, params, log=lambda m: (logs.append(m), st.write(m)))
            p_va = trainer.predict_proba(x_va)
            p_te = trainer.predict_proba(x_te) if len(x_te) else np.array([])
            status.update(label=f"完成（{time.time() - started:.1f} 秒）", state="complete")
        except Exception as ex:  # noqa: BLE001 - 把任何訓練錯誤顯示給使用者
            status.update(label="訓練失敗", state="error")
            st.exception(ex)
            st.stop()
    p_te = np.asarray(p_te, dtype="float64")
    st.session_state["run"] = {
        "trainer": trainer, "dataset": ds.name, "features": ordered, "params": params, "split": sp,
        "train_end": train_end, "valid_end": valid_end,
        "p_valid": p_va, "p_test": p_te,
        "auc_train": metrics.safe_auc(y_tr, trainer.predict_proba(x_tr)),
        "auc_valid": metrics.safe_auc(y_va, p_va),
        "auc_test": metrics.safe_auc(sp.test["win"].to_numpy(), p_te) if len(p_te) else float("nan"),
        "duration": time.time() - started,
    }

run = st.session_state.get("run")
if run and run["dataset"] == ds.name:
    with theme.panel("result"):
        theme.section("訓練結果", f'{TRAINERS[run["trainer"].key].label} · {len(run["features"])} 個特徵 · {run["duration"]:.1f} 秒')
        theme.tiles([
            ("驗證 AUC", f'{run["auc_valid"]:.3f}', "0.5 = 無預測力", "accent"),
            ("測試 AUC", f'{run["auc_test"]:.3f}', "樣本外", theme.tone_of(run["auc_test"], 0.5)),
        ])
        st.info("到左側「評估與匯出」看門檻、報酬、特徵重要度，並把模型匯出給回測使用。")
    theme.copy_panel("llm_train", "給 LLM 判斷：訓練結果", llm_report.training_report(run, ds))
