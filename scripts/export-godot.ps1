<#
.SYNOPSIS
  Exports the Godot Brain to artifacts\godot\Contrepoint.Godot.exe (preset "Windows Desktop").

.DESCRIPTION
  Uses the Godot 4.8 .NET editor from -GodotPath, else the GODOT environment variable. Needs the matching export
  templates (Godot editor: Editor > Manage Export Templates). Hands picks the export up with wb.appKind = godot when
  no Godot editor is configured, or always when wb.godotAppExecutablePath points at it.

.EXAMPLE
  .\scripts\export-godot.ps1
  .\scripts\export-godot.ps1 -Release -GodotPath C:\Tools\Godot\Godot_v4.8-stable_mono_win64.exe
#>
param(
    [string]$GodotPath = $env:GODOT,
    [switch]$Release
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$project = Join-Path $repo 'src\WonderBuild.Brain.Godot'
$output = Join-Path $repo 'artifacts\godot\Contrepoint.Godot.exe'

if ([string]::IsNullOrWhiteSpace($GodotPath) -or -not (Test-Path $GodotPath)) {
    throw "Godot editor not found ('$GodotPath'). Set the GODOT environment variable or pass -GodotPath."
}

# The console build of the editor prints the export log here; the GUI build would print nothing.
$console = $GodotPath -replace '\.exe$', '_console.exe'
if (-not (Test-Path $console)) { $console = $GodotPath }

# Templates live in %APPDATA%\Godot\export_templates\<version>, e.g. 4.8.stable.mono.
$version = (& $console --version | Select-Object -Last 1).Trim()
$versionKey = ($version -split '\.' | Select-Object -First 4) -join '.' -replace '\.official$', ''
$templates = Join-Path $env:APPDATA "Godot\export_templates\$versionKey"
if (-not (Test-Path $templates) -or -not (Get-ChildItem $templates -Filter 'windows_*_x86_64.exe' -ErrorAction SilentlyContinue)) {
    throw "Export templates for Godot $version are not installed ($templates). Install them in the Godot editor: Editor > Manage Export Templates."
}

New-Item -ItemType Directory -Force (Split-Path $output) | Out-Null

# Godot adds to an existing export instead of replacing it, so files a newer build no longer has (such as other
# platforms' Whisper libraries) would stay. Remove the previous export first: the exe, its .pck and its data folder
# (data_<assembly>_<platform>: named after the C# project, not after the exe).
$exportFolder = Split-Path $output
$exportName = [IO.Path]::GetFileNameWithoutExtension($output)
Get-ChildItem $exportFolder -ErrorAction SilentlyContinue |
    Where-Object { $_.Name -like "$exportName.*" -or $_.Name -like 'data_*' } |
    Remove-Item -Recurse -Force

$mode = if ($Release) { '--export-release' } else { '--export-debug' }
Write-Host "Exporting the Godot Brain ($mode) with Godot $version to $output"
# INVARIANT: no shared compiler server during the export. The export's dotnet publish would start VBCSCompiler, which
# inherits the console editor's output pipe and outlives the build, so the console editor waited for it after the
# export had finished. Restored afterwards: the script runs in the caller's session.
$sharedCompilation = $env:UseSharedCompilation
$env:UseSharedCompilation = 'false'
try {
    & $console --headless --path $project $mode 'Windows Desktop' $output
} finally {
    $env:UseSharedCompilation = $sharedCompilation
}
if ($LASTEXITCODE -ne 0 -or -not (Test-Path $output)) {
    throw "Godot export failed (exit code $LASTEXITCODE)."
}
# Godot exits 0 even when its dotnet publish failed, and leaves an exe without the app's code.
if (-not (Get-ChildItem (Join-Path $exportFolder 'data_*\WonderBuild.Brain.Godot.dll') -ErrorAction SilentlyContinue)) {
    throw "Godot export failed: the C# project was not published. See the error above and $env:APPDATA\Godot\mono\build_logs."
}
Write-Host "Exported: $output"
