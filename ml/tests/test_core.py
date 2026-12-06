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
