@echo off
rem 啟動 ML 訓練介面 (Windows)。第一次會在 ml\.venv 建立虛擬環境並安裝套件 (約需數分鐘)。
rem 環境變數 (dashboard 啟動時自動帶入)：STOCK_ML_DATA、STOCK_ML_MODELS (資料夾)、PYTHON (python 路徑，預設 python)、PORT (預設 8601)
chcp 65001 >nul
cd /d "%~dp0"
if "%PYTHON%"=="" set PYTHON=python
if "%PORT%"=="" set PORT=8601
if not exist ".venv\Scripts\python.exe" (
  echo 建立虛擬環境 (.venv)...
  "%PYTHON%" -m venv .venv || goto :error
)
if not exist ".venv\.installed" (
  echo 安裝套件 (第一次約需數分鐘)...
  ".venv\Scripts\python.exe" -m pip install --quiet --upgrade pip
  ".venv\Scripts\python.exe" -m pip install --quiet -r requirements.txt || goto :error
  echo ok> ".venv\.installed"
)
".venv\Scripts\python.exe" -m streamlit run app.py --server.port %PORT% --server.headless true --browser.gatherUsageStats false
goto :eof
:error
echo.
echo 失敗了，請確認已安裝 Python 3.10 以上 (python --version)。
if not defined QS_NO_PAUSE pause
