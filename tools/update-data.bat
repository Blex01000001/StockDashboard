@echo off
rem One-click update to today WITHOUT opening Visual Studio:
rem   full-market daily prices -> institutional (TWSE) -> TAIEX -> SOX (Yahoo).  Same as the "one-click update" on the web page.
rem Usage: double-click it, or schedule it with Windows Task Scheduler ("update-data.bat /silent" = do not wait for a key at the end).
rem Needs the .NET 8 SDK (installed with Visual Studio). Reads appsettings.json in the project folder (same database as the web site).
chcp 65001 >nul
cd /d "%~dp0.."
dotnet run --project StockDashboard.csproj -c Release -- --update
set RC=%ERRORLEVEL%
echo.
echo Exit code: %RC%  (0 = OK, 1 = a step failed, 2 = interrupted)
if /i not "%~1"=="/silent" pause
exit /b %RC%
