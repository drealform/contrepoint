<#
.SYNOPSIS
  Runs the Hands conformance suite (docs/hands-protocol.md) against VS Code Hands built from this repository.

.DESCRIPTION
  Starts a separate VS Code instance (its own user-data and extensions folders, so your own windows and extensions are
  untouched) with WonderBuild.Hands loaded from source as a development extension, on a scratch copy of the fixture
  workspace. Hands listens on a pipe of its own there; the suite connects to it as the Brain would. The instance is
  closed and the scratch folder removed afterwards unless -KeepOpen is given.

.EXAMPLE
  ./scripts/run-hands-conformance.ps1
#>
param(
    [switch]$KeepOpen,
    [int]$PipeTimeoutSeconds = 120,
    [string]$CodeExe
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$hands = Join-Path $repo 'WonderBuild.Hands'
$fixture = Join-Path $repo 'tests\WonderBuild.Hands.Conformance\Fixture'
$suite = Join-Path $repo 'tests\WonderBuild.Hands.Conformance'

if (-not $CodeExe) {
    $cli = (Get-Command code.cmd -ErrorAction SilentlyContinue).Source
    if (-not $cli) { throw 'VS Code CLI (code.cmd) is not on PATH; pass -CodeExe <path to Code.exe>.' }
    $CodeExe = Join-Path (Split-Path -Parent (Split-Path -Parent $cli)) 'Code.exe'
}
if (-not (Test-Path $CodeExe)) { throw "VS Code not found at $CodeExe." }

$id = [guid]::NewGuid().ToString('N').Substring(0, 8)
$scratch = Join-Path ([IO.Path]::GetTempPath()) "wb-conformance-$id"
$workspace = Join-Path $scratch 'workspace'
$userData = Join-Path $scratch 'user-data'
$extensions = Join-Path $scratch 'extensions'
$profile = Join-Path $scratch 'brain-profile'
$pipe = "WonderBuildConformance-$id"

Write-Host "Compiling Hands..."
Push-Location $hands
try { npm run compile --silent; if ($LASTEXITCODE -ne 0) { throw 'Hands did not compile.' } } finally { Pop-Location }

Write-Host "Scratch folder: $scratch"
New-Item -ItemType Directory -Force $workspace, (Join-Path $userData 'User'), $extensions, $profile | Out-Null
Copy-Item -Recurse -Force (Join-Path $fixture '*') $workspace
# The marker (git-ignored, so not in the fixture) makes Hands open its pipe when the window starts.
New-Item -ItemType Directory -Force (Join-Path $workspace '.contrepoint') | Out-Null
New-Item -ItemType File -Force (Join-Path $workspace '.contrepoint\listen-on-startup') | Out-Null

$settings = [ordered]@{
    'security.workspace.trust.enabled' = $false
    'workbench.startupEditor'          = 'none'
    'extensions.autoUpdate'            = $false
    'update.mode'                      = 'none'
    'telemetry.telemetryLevel'         = 'off'
    'files.autoSave'                   = 'off'
    'wb.pipeName'                      = $pipe
    'wb.brainProfileRoot'              = $profile
    'wb.warmupOnStartup'               = 'never'
}
$settings | ConvertTo-Json | Set-Content -Encoding utf8 (Join-Path $userData 'User\settings.json')

$codeArgs = @(
    "--user-data-dir=$userData", "--extensions-dir=$extensions", "--extensionDevelopmentPath=$hands",
    '--new-window', '--skip-welcome', '--skip-release-notes', '--disable-workspace-trust', $workspace
)
Write-Host "Starting VS Code with Hands from source..."
$env:ELECTRON_RUN_AS_NODE = $null
Start-Process -FilePath $CodeExe -ArgumentList ($codeArgs | ForEach-Object { if ($_ -match '\s') { "`"$_`"" } else { $_ } }) | Out-Null

$exitCode = 1
try {
    Write-Host "Waiting for Hands on pipe '$pipe'..."
    $deadline = (Get-Date).AddSeconds($PipeTimeoutSeconds)
    while (-not (Test-Path "\\.\pipe\$pipe")) {
        if ((Get-Date) -gt $deadline) { throw "Hands did not open pipe '$pipe' within $PipeTimeoutSeconds s." }
        Start-Sleep -Milliseconds 500
    }

    Write-Host "Running the conformance suite..."
    $env:WB_CONFORMANCE_PIPE = $pipe
    $env:WB_CONFORMANCE_WORKSPACE = $workspace
    dotnet test $suite --nologo --logger 'console;verbosity=normal'
    $exitCode = $LASTEXITCODE
}
finally {
    Remove-Item Env:WB_CONFORMANCE_PIPE, Env:WB_CONFORMANCE_WORKSPACE -ErrorAction SilentlyContinue
    if ($KeepOpen) {
        Write-Host "Left open: VS Code on $workspace (user data $userData)."
    }
    else {
        # Only the processes of this scratch instance: their command line names its user-data folder.
        $escaped = $userData.Replace("'", "''")
        Get-CimInstance Win32_Process -Filter "Name='Code.exe'" |
            Where-Object { $_.CommandLine -and $_.CommandLine.Contains($escaped) } |
            ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
        Start-Sleep -Seconds 2
        Remove-Item -Recurse -Force $scratch -ErrorAction SilentlyContinue
    }
}
exit $exitCode
