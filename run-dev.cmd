@echo off
REM ============================================================================
REM  Nanako web app - local dev launcher.
REM  Double-click this to start the app, then open http://localhost:5099
REM  Press Ctrl+C in this window to stop it.
REM
REM  Runtime state (settings.json with your Hydrus API key, thumbnails) lives in
REM  the gitignored .localdev folder next to this script, so it is never
REM  committed. On the very first run, if there is no settings.json yet, it will
REM  import desktop-app settings if NANAKO_IMPORT_USERCONFIG is set to the
REM  path of the old app's user.config.
REM ============================================================================

setlocal
cd /d "%~dp0"

set "PATH=%LOCALAPPDATA%\Microsoft\dotnet;%PATH%"
set "NANAKO_CONFIG_DIR=%~dp0.localdev\config"
set "NANAKO_DATA_DIR=%~dp0.localdev\data"
set "NANAKO_MODELS_DIR=%~dp0.localdev\models"
set "ASPNETCORE_ENVIRONMENT=Development"

echo Starting Nanako web app on http://localhost:5099 ...
dotnet run --project "src\Nanako.Web\Nanako.Web.csproj" -c Debug --urls http://localhost:5099

endlocal
