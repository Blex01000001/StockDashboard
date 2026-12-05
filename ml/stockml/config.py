"""路徑設定：dashboard 啟動訓練介面時以環境變數傳入 (與 appsettings.json 的 Ml:DataDir / Ml:ModelDir 一致)；單獨執行時用 ml/ 底下的預設資料夾。"""
import os
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
DATA_DIR = Path(os.environ.get("STOCK_ML_DATA") or ROOT / "data")
MODEL_DIR = Path(os.environ.get("STOCK_ML_MODELS") or ROOT / "models")

# meta.json 的格式版本 (C# 端 ModelMeta.Schema 要看得懂)
META_SCHEMA = 1
