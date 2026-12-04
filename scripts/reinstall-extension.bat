@echo off
setlocal
:: The repository root (this script lives in scripts\).
for %%I in ("%~dp0..") do set "ROOT=%%~fI"
:: ROOT is resolved before delayed expansion is on, so a ! in the path survives; the nested setlocal still ends with the script.
setlocal enabledelayedexpansion

:: Parse arguments: build mode (default: Debug; pass -release or --release for Release) and --bump.
:: INVARIANT: the version is bumped only with --bump, so a build from source leaves the tracked files unchanged.
:: Pass --bump while developing Contrepoint itself, to tell each installed build apart.
set "BUILD_MODE=Debug"
set "BUMP=0"
for %%A in (%*) do (
    if /i "%%A"=="-release" set "BUILD_MODE=Release"
    if /i "%%A"=="/release" set "BUILD_MODE=Release"
    if /i "%%A"=="--release" set "BUILD_MODE=Release"
    if /i "%%A"=="release" set "BUILD_MODE=Release"
    if /i "%%A"=="-bump" set "BUMP=1"
    if /i "%%A"=="--bump" set "BUMP=1"
)

echo ====================================================
echo  Contrepoint: Rebuilding and Reinstalling Extension
echo  Target Mode: !BUILD_MODE!
echo ====================================================

:: 1. Increment extension and Brain build version (only with --bump)
if "!BUMP!"=="1" (
    echo [1/4] Incrementing build version...
    call node "!ROOT!\scripts\bump-version.js" "!ROOT!"
    if !ERRORLEVEL! neq 0 (
        echo [ERROR] Failed to increment build version.
        exit /b !ERRORLEVEL!
    )
) else (
    echo [1/4] Keeping the current version [pass --bump to increment it]
)

:: 2. Terminate any running WonderBuild Brain instances to release file locks
echo [2/4] Terminating active Brain instances...
taskkill /IM Contrepoint.Wpf.exe /F 2>nul
taskkill /IM Contrepoint.Godot.exe /F 2>nul
taskkill /IM WonderBuild.Brain.Wpf.exe /F 2>nul
taskkill /IM WonderBuild.Brain.Godot.exe /F 2>nul
:: Godot Brains Hands runs from source are the Godot editor binary marked with --wb-brain (the editor itself is not).
powershell -NoProfile -NonInteractive -Command "Get-CimInstance Win32_Process -Filter \"Name LIKE 'Godot%%' AND CommandLine LIKE '%%--wb-brain%%'\" | ForEach-Object { Stop-Process -Id $_.ProcessId -Force }"

:: 3. Build Brain based on selected mode. Debug installs record the exe location in a marker file shipped with the
:: extension, because an installed extension cannot locate the repo build output on its own.
set "DEBUG_EXE=!ROOT!\src\WonderBuild.Brain.Wpf\bin\Debug\net8.0-windows\Contrepoint.Wpf.exe"
set "DEBUG_PATH_FILE=!ROOT!\WonderBuild.Hands\brain-debug-path.txt"
if "!BUILD_MODE!"=="Release" (
    echo [3/4] Publishing standalone Release Brain [win-x64]...
    dotnet publish "!ROOT!\src\WonderBuild.Brain.Wpf\WonderBuild.Brain.Wpf.csproj" -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o "!ROOT!\WonderBuild.Hands\bin"
    if !ERRORLEVEL! neq 0 (
        echo [ERROR] Failed to publish Release Brain.
        exit /b !ERRORLEVEL!
    )
    del /q "!DEBUG_PATH_FILE!" 2>nul
) else (
    echo [3/4] Building local Debug Brain binary [skipping Release publish]...
    dotnet build "!ROOT!\src\WonderBuild.Brain.Wpf\WonderBuild.Brain.Wpf.csproj" -c Debug
    if !ERRORLEVEL! neq 0 (
        echo [ERROR] Failed to build Debug Brain.
        exit /b !ERRORLEVEL!
    )
    if exist "!ROOT!\WonderBuild.Hands\bin" (
        rmdir /s /q "!ROOT!\WonderBuild.Hands\bin" 2>nul
    )
    if not exist "!DEBUG_EXE!" (
        echo [ERROR] Debug Brain executable not found at !DEBUG_EXE!
        exit /b 1
    )
    >"!DEBUG_PATH_FILE!" echo !DEBUG_EXE!
)

:: The Godot Brain project folder, for wb.appKind = godot: Hands runs it from source with the Godot editor
:: (wb.godotEditorPath or the GODOT environment variable). Written in both modes; it only names the repo folder.
>"!ROOT!\WonderBuild.Hands\godot-project-path.txt" echo(!ROOT!\src\WonderBuild.Brain.Godot

:: The Godot Brain's C# (Debug, in both modes): the Godot editor runs it from .godot\mono\temp\bin\Debug.
echo [3/4] Building the Godot Brain [Debug, run from source by the Godot editor]...
dotnet build "!ROOT!\src\WonderBuild.Brain.Godot\WonderBuild.Brain.Godot.csproj" -c Debug
if !ERRORLEVEL! neq 0 (
    echo [ERROR] Failed to build the Godot Brain.
    exit /b !ERRORLEVEL!
)

:: 4. Package, install and verify the extension: the same script used on its own (the version, if bumped, in step 1).
:: It installs missing dependencies with npm ci (as package-lock.json pins them) and fails unless VS Code reports
:: the version just packaged.
echo [4/4] Packaging and installing Contrepoint Hands [!BUILD_MODE!]...
powershell -NoProfile -ExecutionPolicy Bypass -File "!ROOT!\scripts\install-hands.ps1"
if !ERRORLEVEL! neq 0 (
    echo [ERROR] Packaging or installing the extension failed.
    exit /b !ERRORLEVEL!
)

echo ====================================================
echo  Contrepoint Hands and Brain reinstalled successfully.
echo  Mode: !BUILD_MODE!
echo  Restart or reload your VS Code window to apply.
echo ====================================================

pause
