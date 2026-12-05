#!/usr/bin/env bash
# 啟動 ML 訓練介面 (Linux / macOS)。第一次會在 ml/.venv 建立虛擬環境並安裝套件。
# 環境變數：STOCK_ML_DATA、STOCK_ML_MODELS (資料夾)、PYTHON (python 路徑)、PORT (預設 8601)
set -e
cd "$(dirname "$0")"
PY="${PYTHON:-python3}"
if [ ! -x .venv/bin/python ]; then
  echo "建立虛擬環境 (.venv)…"
  "$PY" -m venv .venv
fi
if [ ! -f .venv/.installed ] || [ requirements.txt -nt .venv/.installed ]; then
  echo "安裝套件 (第一次約需數分鐘)…"
  .venv/bin/python -m pip install --quiet --upgrade pip
  .venv/bin/python -m pip install --quiet -r requirements.txt
  touch .venv/.installed
fi
exec .venv/bin/python -m streamlit run app.py --server.port "${PORT:-8601}" --server.headless true --browser.gatherUsageStats false
