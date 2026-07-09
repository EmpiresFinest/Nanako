@echo off
REM ============================================================================
REM  Hatate web app - local dev launcher.
REM  Double-click this to start the app, then open http://localhost:5099
REM  Press Ctrl+C in this window to stop it.
REM
REM  Runtime state (settings.json with your Hydrus API key, thumbnails) lives in
REM  the gitignored .localdev folder next to this script, so it is never
REM  committed. On the very first run, if there is no settings.json yet, it will
REM  import your existing desktop-app settings from HATATE_IMPORT_USERCONFIG.
REM ============================================================================

setlocal
cd /d "%~dp0"

set "PATH=%LOCALAPPDATA%\Microsoft\dotnet;%PATH%"
set "HATATE_CONFIG_DIR=%~dp0.localdev\config"
set "HATATE_DATA_DIR=%~dp0.localdev\data"
set "HATATE_MODELS_DIR=%~dp0.localdev\models"
set "ASPNETCORE_ENVIRONMENT=Development"

REM First-run settings import source (only used if no settings.json exists yet).
set "HATATE_IMPORT_USERCONFIG=%LOCALAPPDATA%\Hatate\Hatate.exe_Url_2xbcfy2i4gjljoenh3a3unoqmhon54mk\1.0.0.0\user.config"

echo Starting Hatate web app on http://localhost:5099 ...
dotnet run --project "src\Hatate.Web\Hatate.Web.csproj" -c Debug --urls http://localhost:5099

endlocal
