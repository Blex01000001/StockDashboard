@echo off
rem Backfill full-market daily prices from 2004 (about 5 hours in total) WITHOUT opening Visual Studio.
rem Press Ctrl+C any time to pause; run it again later and it continues where it stopped (days already checked are skipped).
chcp 65001 >nul
cd /d "%~dp0.."
dotnet run --project StockDashboard.csproj -c Release -- --backfill
set RC=%ERRORLEVEL%
echo.
echo Exit code: %RC%  (0 = done, 1 = failed/blocked, 2 = paused)
if /i not "%~1"=="/silent" pause
exit /b %RC%
