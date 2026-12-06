@echo off
rem Start the ML training UI (Windows). First run creates ml\.venv and installs packages (slow once).
rem Keep this file pure ASCII: cmd parses it with the OEM code page, UTF-8 text breaks it.
rem Env vars: STOCK_ML_DATA, STOCK_ML_MODELS (set by the dashboard), PYTHON (python path), PORT (default 8601)
cd /d "%~dp0"
if "%PYTHON%"=="" set PYTHON=python
if "%PORT%"=="" set PORT=8601
if not exist ".venv\Scripts\python.exe" (
  echo Creating virtual environment .venv ...
  "%PYTHON%" -m venv .venv || goto :error
)
if not exist ".venv\.installed" (
  echo Installing packages - first run only ...
  ".venv\Scripts\python.exe" -m pip install --quiet --upgrade pip
  ".venv\Scripts\python.exe" -m pip install --quiet -r requirements.txt || goto :error
  echo ok> ".venv\.installed"
)
".venv\Scripts\python.exe" -m streamlit run app.py --server.port %PORT% --server.headless true --browser.gatherUsageStats false
goto :eof
:error
echo.
echo Failed. Please make sure Python 3.10 or newer is installed (python --version).
if not defined QS_NO_PAUSE pause
