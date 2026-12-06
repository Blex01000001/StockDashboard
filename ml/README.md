# ml/：股票 ML 訓練端（Python）

dashboard 的「機器學習」頁負責**匯出特徵**與**啟動這個訓練介面**；這裡負責訓練、評估、匯出模型；匯出的模型由 dashboard 的「策略回測」選用。

```
dashboard ──匯出特徵 (C#)──▶ ml/data/<名稱>.db ──▶ 訓練介面 (Streamlit) ──匯出──▶ ml/models/<名稱>/{model.onnx, meta.json} ──▶ dashboard 回測
```

## 使用

1. 在 dashboard 開「機器學習」頁，設定訊號設定的範圍，按「匯出特徵資料」。
2. 按「啟動訓練介面」（第一次會在 `ml/.venv` 建立虛擬環境並安裝套件，約數分鐘），再按「開啟訓練介面」。
3. 訓練介面：特徵資料集 → 訓練（選時間切分、特徵、模型）→ 評估與匯出（挑門檻、看樣本外表現、匯出）→ 模型庫。
4. 回 dashboard 的「策略回測」：訊號來源選模型，勾「與手寫型態並排比較」。

單獨執行：`start-ml-ui.bat`（Windows）或 `./start-ml-ui.sh`；資料夾用環境變數 `STOCK_ML_DATA`、`STOCK_ML_MODELS` 指定（預設 `ml/data`、`ml/models`）。沒有真實資料想先試用介面：`python make_demo_data.py`。

## 約定（改動前要和 C# 端一起改）

- **特徵只在 C# 算**（`Services/Ml/FeatureBuilder.cs`），特徵名稱與順序寫在特徵資料庫的 `Meta.features`，這裡不重算特徵。特徵改版本，舊模型回測會被拒絕。
- **標籤**：持有 N 日（`Meta.hold_days`）扣成本後淨報酬是否 > 0（欄位 `win`；`ret_net` 是報酬 %，`exit_date` 是出場日）。
- **模型輸出** = 「淨報酬 > 0 的機率」。ONNX：輸入 `features` float32 `[N, 特徵數]`、順序同 `meta.json` 的 `features`；輸出見 `meta.json` 的 `onnx` 區塊（`output`、`output_index`、可選的缺值填補 `fill` 與標準化 `mean`／`std`，由 C# 在送進模型前套用）。
- **時間切分**：訓練／驗證／測試依日期先後；樣本出場日也要落在該段內（避免標籤重疊的資料洩漏）。

## 新增模型類型（例如 MLP）

寫一個 `stockml/trainers/xxx_trainer.py` 的 `Trainer` 子類別（`fit`、`predict_proba`、`export_onnx`，介面見 `trainers/base.py`），加進 `trainers/__init__.py` 的 `TRAINERS`，訓練頁就會出現。`mlp_trainer.py` 已是範例（PyTorch，有 CUDA 時自動用 GPU；缺值填補與標準化寫進 `meta.json`）；PyTorch 另外安裝（見 `requirements.txt` 最後的說明）。

## 測試

```bash
cd ml && python -m pytest -q tests          # 時間切分、LightGBM 訓練與 ONNX 預測一致（含缺值）、評估指標
python make_test_fixture.py                 # 重新產生 C# 測試用的固定模型 (tests/StockDashboard.Tests/Fixtures/ml)
```
