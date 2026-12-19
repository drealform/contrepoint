<#
.SYNOPSIS
  Runs the Hands conformance suite (docs/hands-protocol.md) against the VS Code extension built from this repository,
  through the in-app Hands host (docs/editor-protocol.md).

.DESCRIPTION
  Compiles the extension, starts the standalone in-app host (tests/WonderBuild.Hands.EditorHost), which serves the
  window's editor pipe and the Hands pipe the suite talks to as the app would, then a separate VS Code instance (its
  own user-data and extensions folders, so your own windows and extensions are untouched) with the extension loaded
  from source as a development extension, on a scratch copy of the fixture workspace. The extension connects to the
  editor pipe at start (wb.pipeName with wb.brainProfileRoot: the pipe name plus ".editor"). Runs the suite, then
  closes both and removes the scratch folder unless -KeepOpen is given.

  All tests run by default, the two that need the TypeScript fixture's symbols included (VS Code's built-in TypeScript
  support gives them); -Filter limits the run.

  -UseBuiltReferences builds only the editor host and the suite themselves, against the last build of the projects it references (for
  when another build holds their output folders).

.EXAMPLE
  ./scripts/run-hands-conformance.ps1
.EXAMPLE
  ./scripts/run-hands-conformance.ps1 -CodeExe 'C:\Dev\Microsoft VS Code\Code.exe'
#>
param(
    [switch]$KeepOpen,
    [int]$PipeTimeoutSeconds = 120,
    [string]$CodeExe,
    [string]$Filter = '',
    [switch]$UseBuiltReferences
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$hands = Join-Path $repo 'WonderBuild.Hands'
$fixture = Join-Path $repo 'tests\WonderBuild.Hands.Conformance\Fixture'
$suite = Join-Path $repo 'tests\WonderBuild.Hands.Conformance'
$hostProject = Join-Path $repo 'tests\WonderBuild.Hands.EditorHost'

if (-not $CodeExe) {
    $cli = (Get-Command code.cmd -ErrorAction SilentlyContinue).Source
    if (-not $cli) { throw 'VS Code CLI (code.cmd) is not on PATH; pass -CodeExe <path to Code.exe>.' }
    $CodeExe = Join-Path (Split-Path -Parent (Split-Path -Parent $cli)) 'Code.exe'
}
if (-not (Test-Path $CodeExe)) { throw "VS Code not found at $CodeExe." }

Write-Host "Compiling the extension..."
Push-Location $hands
try { npm run compile --silent; if ($LASTEXITCODE -ne 0) { throw 'The extension did not compile.' } } finally { Pop-Location }

$buildArgs = @($hostProject, '-v', 'q', '-nologo')
if ($UseBuiltReferences) { $buildArgs += '-p:BuildProjectReferences=false' }
dotnet build @buildArgs
if ($LASTEXITCODE -ne 0) { throw 'Building the editor host failed.' }
$hostDll = Get-ChildItem (Join-Path $hostProject 'bin\Debug') -Recurse -Filter 'WonderBuild.Hands.EditorHost.dll' | Select-Object -First 1

$id = [guid]::NewGuid().ToString('N').Substring(0, 8)
$scratch = Join-Path ([IO.Path]::GetTempPath()) "wb-conformance-$id"
$workspace = Join-Path $scratch 'workspace'
$userData = Join-Path $scratch 'user-data'
$extensions = Join-Path $scratch 'extensions'
$profile = Join-Path $scratch 'brain-profile'
$pipe = "WonderBuildConformance-$id"

Write-Host "Scratch folder: $scratch"
New-Item -ItemType Directory -Force $workspace, (Join-Path $userData 'User'), $extensions, $profile | Out-Null
Copy-Item -Recurse -Force (Join-Path $fixture '*') $workspace

$settings = [ordered]@{
    'security.workspace.trust.enabled' = $false
    'workbench.startupEditor'          = 'none'
    'extensions.autoUpdate'            = $false
    'update.mode'                      = 'none'
    'telemetry.telemetryLevel'         = 'off'
    'files.autoSave'                   = 'off'
    'wb.pipeName'                      = $pipe
    'wb.brainProfileRoot'              = $profile
}
$settings | ConvertTo-Json | Set-Content -Encoding utf8 (Join-Path $userData 'User\settings.json')

$hostLog = Join-Path $scratch 'editor-host.log'
$hostErr = Join-Path $scratch 'editor-host.err'
function Get-EditorHostTail {
    $tail = foreach ($file in $hostLog, $hostErr) {
        if (Test-Path $file) { Get-Content $file -Tail 20 }
    }
    ($tail | Where-Object { $_ }) -join [Environment]::NewLine
}

$exitCode = 1
$editorHost = $null
try {
    # The window's editor pipe is its Hands pipe plus ".editor" once it has a profile of its own (EditorProtocol.PipeName).
    # The host writes the pipe's token file in that profile, as the app does, and the extension checks it.
    $editorHost = Start-Process dotnet -ArgumentList @("`"$($hostDll.FullName)`"", '--hands-pipe', $pipe, '--editor-pipe', "$pipe.editor", '--profile-root', "`"$profile`"", '--timeout', $PipeTimeoutSeconds) `
        -PassThru -NoNewWindow -RedirectStandardOutput $hostLog -RedirectStandardError $hostErr

    $codeArgs = @(
        "--user-data-dir=$userData", "--extensions-dir=$extensions", "--extensionDevelopmentPath=$hands",
        '--new-window', '--skip-welcome', '--skip-release-notes', '--disable-workspace-trust', $workspace
    )
    Write-Host "Starting VS Code with the extension from source..."
    $env:ELECTRON_RUN_AS_NODE = $null
    Start-Process -FilePath $CodeExe -ArgumentList ($codeArgs | ForEach-Object { if ($_ -match '\s') { "`"$_`"" } else { $_ } }) | Out-Null

    # The editor host serves the Hands pipe once VS Code has connected to its editor pipe.
    Write-Host "Waiting for the Hands pipe '$pipe'..."
    $deadline = (Get-Date).AddSeconds($PipeTimeoutSeconds)
    while (-not (Test-Path "\\.\pipe\$pipe")) {
        if ($editorHost.HasExited) { throw "The editor host exited: $(Get-EditorHostTail)" }
        if ((Get-Date) -gt $deadline) { throw "No Hands pipe '$pipe' within $PipeTimeoutSeconds s: $(Get-EditorHostTail)" }
        Start-Sleep -Milliseconds 500
    }

    Write-Host "Running the conformance suite..."
    $env:WB_CONFORMANCE_PIPE = $pipe
    $env:WB_CONFORMANCE_WORKSPACE = $workspace
    $testArgs = @($suite, '--nologo', '--logger', 'console;verbosity=normal')
    if ($Filter) { $testArgs += '--filter', $Filter }
    if ($UseBuiltReferences) { $testArgs += '-p:BuildProjectReferences=false' }
    dotnet test @testArgs
    $exitCode = $LASTEXITCODE
}
finally {
    Remove-Item Env:WB_CONFORMANCE_PIPE, Env:WB_CONFORMANCE_WORKSPACE -ErrorAction SilentlyContinue
    if ($KeepOpen) {
        Write-Host "Left open: VS Code on $workspace (user data $userData); editor host log $hostLog."
    }
    else {
        # Only the processes of this scratch instance: their command line names its user-data folder.
        $escaped = $userData.Replace("'", "''")
        Get-CimInstance Win32_Process -Filter "Name='Code.exe'" |
            Where-Object { $_.CommandLine -and $_.CommandLine.Contains($escaped) } |
            ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
        if ($editorHost -and -not $editorHost.HasExited) { Stop-Process -Id $editorHost.Id -Force -ErrorAction SilentlyContinue }
        Start-Sleep -Seconds 2
        Remove-Item -Recurse -Force $scratch -ErrorAction SilentlyContinue
    }
}
exit $exitCode
