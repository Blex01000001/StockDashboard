@echo off
rem Start the dashboard web site (http://localhost:8888) WITHOUT opening Visual Studio; the browser opens by itself.
rem Before starting it pulls the latest code from GitHub master (see update-app.bat); use "start-dashboard.bat /noupdate" to skip that.
rem If the full-market daily history was backfilled before, the site also runs the one-click update about 20 seconds after start
rem (set "Twse": { "AutoUpdateMarketDaily": false } in appsettings.json to turn that off).
rem Close this window (or press Ctrl+C) to stop the site.
rem Whole body is one block so cmd parses it before git replaces this file.
chcp 65001 >nul
cd /d "%~dp0.."
(
  if /i not "%~1"=="/noupdate" call "%~dp0update-app.bat"
  dotnet run --project StockDashboard.csproj -c Release --launch-profile http
  exit /b
)
