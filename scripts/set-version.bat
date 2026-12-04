@echo off
setlocal
:: The repository root (this script lives in scripts\).
for %%I in ("%~dp0..") do set "ROOT=%%~fI"
:: ROOT is resolved before delayed expansion is on, so a ! in the path survives; the nested setlocal still ends with the script.
setlocal enabledelayedexpansion

if "%~1"=="" (
    echo [ERROR] No version parameter provided.
    echo.
    echo Usage:   scripts\set-version.bat ^<version^>
    echo Example: scripts\set-version.bat 0.3.0
    echo          scripts\set-version.bat 1.2.5
    exit /b 1
)

call node "!ROOT!\scripts\set-version.js" "%~1" "!ROOT!"
if %ERRORLEVEL% neq 0 (
    echo [ERROR] Failed to set version.
    exit /b %ERRORLEVEL%
)

exit /b 0
