import json
import sqlite3
import sys
from pathlib import Path

import numpy as np
import pytest

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

from make_demo_data import FEATURES, make  # noqa: E402
from stockml import exporter, metrics, splits  # noqa: E402
from stockml.data import list_datasets, load_features, feature_matrix  # noqa: E402
from stockml.trainers import TRAINERS  # noqa: E402


@pytest.fixture(scope="module")
def dataset(tmp_path_factory):
    folder = tmp_path_factory.mktemp("data")
    make(folder / "demo.db", rows=20000)
    return list_datasets(folder)[0]


def test_list_and_load(dataset):
    assert dataset.name == "demo" and dataset.hold_days == 10 and dataset.features == FEATURES
    df = load_features(dataset)
    assert len(df) == 20000 and df["trade_date"].is_monotonic_increasing
    assert str(df[FEATURES[0]].dtype) == "float32"


def test_split_embargo(dataset):
    df = load_features(dataset)
    train_end, valid_end = splits.default_dates(df)
    s = splits.time_split(df, train_end, valid_end)
    assert s.train["exit_date"].max() <= train_end < s.valid["trade_date"].min()
    assert s.valid["exit_date"].max() <= valid_end < s.test["trade_date"].min()
    assert s.dropped > 0 and len(s.train) + len(s.valid) + len(s.test) + s.dropped == len(df)
    with pytest.raises(ValueError):
        splits.time_split(df, valid_end, train_end)


def test_lightgbm_train_export_parity(dataset, tmp_path):
    df = load_features(dataset)
    train_end, valid_end = splits.default_dates(df)
    s = splits.time_split(df, train_end, valid_end)
    trainer = TRAINERS["lightgbm"]()
    params = {"n_estimators": 80, "early_stopping_rounds": 10}
    trainer.fit(feature_matrix(s.train, FEATURES), s.train["win"].to_numpy(), feature_matrix(s.valid, FEATURES), s.valid["win"].to_numpy(), FEATURES, params)
    p = trainer.predict_proba(feature_matrix(s.test, FEATURES))
    assert metrics.safe_auc(s.test["win"].to_numpy(), p) > 0.55   # 示範資料有弱規律

    folder, diff = exporter.export_model(trainer, "測試 模型!", dataset, FEATURES, feature_matrix(s.test, FEATURES), train_start=s.train_start,
                                         train_end=train_end, valid_end=valid_end, threshold=0.55, metrics={"auc_test": 0.6, "x": float("nan")}, model_dir=tmp_path)
    assert folder.name == "測試_模型" and diff < 1e-4          # 含 NaN 的樣本也一致
    meta = json.loads((folder / "meta.json").read_text(encoding="utf-8"))
    assert meta["features"] == FEATURES and meta["onnx"]["output_index"] == 1 and meta["metrics"]["x"] is None
    assert exporter.list_models(tmp_path)[0][1]["name"] == "測試 模型!"


def test_threshold_table():
    p = np.array([0.2, 0.4, 0.6, 0.8]); ret = np.array([-1.0, -0.5, 2.0, 4.0])
    t = metrics.threshold_table(p, ret, np.array([0.5]))
    assert t.iloc[0]["訊號數"] == 2 and t.iloc[0]["平均報酬 %"] == 3.0 and t.iloc[0]["勝率 %"] == 100.0
    assert metrics.suggest_threshold(p, ret, min_share=0.2) >= 0.6


def test_list_datasets_path_with_hash(tmp_path):
    """資料夾名稱含 # 時 (例如 E:\\Code\\C#\\...) 也要讀得到資料集 (SQLite URI 裡 # 是片段符號)"""
    import sqlite3
    from stockml.data import list_datasets

    folder = tmp_path / "C#" / "data"
    folder.mkdir(parents=True)
    con = sqlite3.connect(folder / "x.db")
    con.execute("CREATE TABLE Meta(key TEXT, value TEXT)")
    con.execute("INSERT INTO Meta VALUES('hold_days','10')")
    con.commit()
    con.close()
    assert [d.name for d in list_datasets(folder)] == ["x"]


def test_llm_reports(dataset):
    """三份「貼給 LLM」的報告：含背景、關鍵數字與問題，且不會因缺值或沒有測試集而出錯"""
    from stockml import llm_report

    df = load_features(dataset)
    text = llm_report.dataset_report(dataset, df)
    assert "# 背景" in text and "# 請你判斷" in text and "基準勝率" in text and "每年樣本數" in text

    train_end, valid_end = splits.default_dates(df)
    sp = splits.time_split(df, train_end, valid_end)
    trainer = TRAINERS["lightgbm"]()
    xs = [feature_matrix(d, FEATURES) for d in (sp.train, sp.valid, sp.test)]
    trainer.fit(xs[0], sp.train["win"].to_numpy(), xs[1], sp.valid["win"].to_numpy(), FEATURES, {"n_estimators": 30})
    p_va, p_te = trainer.predict_proba(xs[1]), trainer.predict_proba(xs[2])
    run = {"trainer": trainer, "dataset": dataset.name, "features": FEATURES, "params": {"n_estimators": 30}, "split": sp,
           "train_end": train_end, "valid_end": valid_end, "p_valid": p_va, "p_test": p_te, "auc_train": 0.6,
           "auc_valid": metrics.safe_auc(sp.valid["win"].to_numpy(), p_va), "auc_test": metrics.safe_auc(sp.test["win"].to_numpy(), p_te), "duration": 1.0}
    train_text = llm_report.training_report(run, dataset)
    assert "訓練 AUC：0.600" in train_text and "特徵重要度前 10" in train_text
    eval_text = llm_report.evaluation_report(run, dataset, 0.5)
    assert "門檻掃描：測試集" in eval_text and "校準" in eval_text and "逐年" in eval_text

    run["p_test"] = np.array([])   # 沒有測試集也要能產生
    run["split"] = splits.time_split(df, train_end, df["trade_date"].max())
    run["p_valid"] = trainer.predict_proba(feature_matrix(run["split"].valid, FEATURES))
    assert "門檻掃描：驗證集" in llm_report.evaluation_report(run, dataset, 0.5)


def test_suggest_threshold_avoids_tiny_sample():
    """預設門檻不能挑到只有幾十筆的高點 (訊號少於 300 筆或占比 < 5%)"""
    rng = np.random.default_rng(1)
    p = rng.uniform(0.3, 0.7, 10000)
    r = rng.normal(0, 10, 10000)
    r[p >= 0.66] += 400   # 分數最高的約 800 筆之外，再把最高約 100 筆灌成極端高報酬 → 純小樣本的假高點
    r[p >= 0.69] += 4000
    t = metrics.suggest_threshold(p, r)
    assert (p >= t).sum() >= 300
    # 樣本太少湊不到 300 筆時仍要有結果 (只要求占比)；完全沒有資料回傳 0.5
    assert 0.3 <= metrics.suggest_threshold(p[:1000], r[:1000]) <= 0.86
    assert metrics.suggest_threshold(np.array([]), np.array([])) == 0.5


def test_quantile_table():
    rng = np.random.default_rng(2)
    pv, pt = rng.uniform(0.4, 0.5, 1000), rng.uniform(0.4, 0.5, 500)
    rv, rt = rng.normal(0, 5, 1000), rng.normal(0, 5, 500)
    tbl = metrics.quantile_table(pv, rv, pt, rt)
    assert list(tbl["驗證集前 %"]) == [5, 10, 20, 30, 50]
    assert tbl["驗證訊號數"].iloc[0] == pytest.approx(50, abs=2)   # 驗證集前 5% ≈ 50 筆
    assert tbl["門檻分數"].is_monotonic_decreasing
    assert "測試平均報酬 %" in tbl.columns
    assert metrics.quantile_threshold(pv, 10) == pytest.approx(float(np.quantile(pv, 0.9)))
