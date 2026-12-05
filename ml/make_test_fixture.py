"""產生 C# 測試用的固定資料 (tests/StockDashboard.Tests/Fixtures/ml/)：一個小 LightGBM 模型 (只用 8 個特徵、順序刻意打亂) 與 Python 算出的預期分數。
C# 的 OnnxModelScorer 必須對同樣輸入算出同樣分數 (含缺值 NaN)。只有改了模型約定或特徵清單時才需要重新產生。

  python make_test_fixture.py
"""
from __future__ import annotations

import json
import sys
import tempfile
from pathlib import Path

import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parent))
from make_demo_data import FEATURES, make  # noqa: E402
from stockml import exporter, splits  # noqa: E402
from stockml.data import feature_matrix, list_datasets, load_features  # noqa: E402
from stockml.trainers import TRAINERS  # noqa: E402

SUBSET = ["rsi_6", "ret_5", "ma20_dev", "kd_k", "vol_ratio_5", "twii_ret_5", "ma_bull", "gap"]   # 順序刻意與特徵清單不同
OUT = Path(__file__).resolve().parents[1] / "tests" / "StockDashboard.Tests" / "Fixtures" / "ml" / "demo_model"


def main() -> None:
    with tempfile.TemporaryDirectory() as tmp:
        tmp_path = Path(tmp)
        make(tmp_path / "demo.db", rows=6000, seed=3)
        ds = list_datasets(tmp_path)[0]
        df = load_features(ds)
        te, ve = splits.default_dates(df)
        sp = splits.time_split(df, te, ve)
        trainer = TRAINERS["lightgbm"]()
        trainer.fit(feature_matrix(sp.train, SUBSET), sp.train["win"].to_numpy(), feature_matrix(sp.valid, SUBSET), sp.valid["win"].to_numpy(), SUBSET,
                    {"n_estimators": 25, "num_leaves": 7, "min_child_samples": 50, "early_stopping_rounds": 5})
        if OUT.exists():
            for f in OUT.iterdir():
                f.unlink()
        folder, diff = exporter.export_model(trainer, "demo_model", ds, SUBSET, feature_matrix(sp.valid, SUBSET), train_start=sp.train_start, train_end=te,
                                             valid_end=ve, threshold=0.5, metrics={"auc_test": 0.6}, model_dir=OUT.parent)
        print("匯出到", folder, "最大差距", diff)

        x = feature_matrix(sp.test, SUBSET)[:40]
        x[3, 0] = np.nan; x[7, 2] = np.nan; x[11, :] = np.nan   # 缺值要一致
        meta = json.loads((folder / "meta.json").read_text(encoding="utf-8"))
        expected = exporter.onnx_predict(folder / "model.onnx", meta["onnx"], x)
        cases = [{"values": {n: (None if np.isnan(v) else float(v)) for n, v in zip(SUBSET, row)}, "expected": float(p)} for row, p in zip(x, expected)]
        (folder / "expected.json").write_text(json.dumps(cases, indent=1), encoding="utf-8")
        print("固定資料", len(cases), "筆；檔案大小", (folder / "model.onnx").stat().st_size, "bytes")


if __name__ == "__main__":
    main()
