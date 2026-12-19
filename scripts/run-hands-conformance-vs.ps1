<#
.SYNOPSIS
  Runs the Hands conformance suite (docs/hands-protocol.md) against Hands for Visual Studio built from this repository.

.DESCRIPTION
  Builds the VSIX and deploys it into a Visual Studio root suffix of its own (default WbConformance: an isolated hive,
  so your normal Visual Studio, its settings and extensions are untouched). Starts the standalone in-app host
  (tests/WonderBuild.Hands.EditorHost), which serves the window's editor pipe and the Hands pipe the suite talks to as
  the app would, then that instance on a scratch copy of the fixture workspace (opened as a folder); Visual Studio
  connects to the editor pipe (docs/editor-protocol.md). Runs the suite, then closes both and removes the scratch
  folder unless -KeepOpen is given. The hive is kept, so only its first start shows Visual Studio's first-launch
  screens.

  -Filter limits the run to what this Hands can pass. The default leaves out the two tests that need the TypeScript
  fixture's symbols, which Visual Studio has no public API for; pass -Filter '' to run them all.

.EXAMPLE
  ./scripts/run-hands-conformance-vs.ps1
#>
param(
    [switch]$KeepOpen,
    [int]$PipeTimeoutSeconds = 180,
    [string]$RootSuffix = 'WbConformance',
    [string]$Filter = 'FullyQualifiedName!~SymbolMap_&FullyQualifiedName!~ReplacesAWholeSymbol'
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$fixture = Join-Path $repo 'tests\WonderBuild.Hands.Conformance\Fixture'
$suite = Join-Path $repo 'tests\WonderBuild.Hands.Conformance'

$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$devenv = & $vswhere -latest -prerelease -property productPath
if (-not $devenv -or -not (Test-Path $devenv)) { throw 'Visual Studio (devenv.exe) not found.' }

& (Join-Path $PSScriptRoot 'build-hands-vs.ps1') -DeployTo $RootSuffix

$id = [guid]::NewGuid().ToString('N').Substring(0, 8)
$scratch = Join-Path ([IO.Path]::GetTempPath()) "wb-conformance-vs-$id"
$workspace = Join-Path $scratch 'workspace'
$pipe = "WonderBuildConformance-$id"

Write-Host "Scratch folder: $scratch"
New-Item -ItemType Directory -Force $workspace | Out-Null
Copy-Item -Recurse -Force (Join-Path $fixture '*') $workspace

$editorHost = $null
$process = $null
$hostLog = Join-Path $scratch 'editor-host.log'
$hostErr = Join-Path $scratch 'editor-host.err'
# The last lines the editor host wrote, its errors included, for a failure message.
function Get-EditorHostTail {
    $tail = foreach ($file in $hostLog, $hostErr) {
        if (Test-Path $file) { Get-Content $file -Tail 20 }
    }
    ($tail | Where-Object { $_ }) -join [Environment]::NewLine
}

$exitCode = 1
try {
    # The window's editor pipe is its Hands pipe plus ".editor" once it has a profile of its own (EditorProtocol.PipeName).
    $hostProject = Join-Path $repo 'tests\WonderBuild.Hands.EditorHost'
    dotnet build $hostProject -v q -nologo
    if ($LASTEXITCODE -ne 0) { throw 'Building the editor host failed.' }
    $hostDll = Get-ChildItem (Join-Path $hostProject 'bin\Debug') -Recurse -Filter 'WonderBuild.Hands.EditorHost.dll' | Select-Object -First 1
    # The host writes the pipe's token file in the window's profile, as the app does; Visual Studio checks it there.
    $profileRoot = Join-Path $scratch 'profile'
    $editorHost = Start-Process dotnet -ArgumentList @("`"$($hostDll.FullName)`"", '--hands-pipe', $pipe, '--editor-pipe', "$pipe.editor", '--profile-root', "`"$profileRoot`"", '--timeout', $PipeTimeoutSeconds) `
        -PassThru -NoNewWindow -RedirectStandardOutput $hostLog -RedirectStandardError $hostErr

    Write-Host "Starting Visual Studio (/rootsuffix $RootSuffix) on the fixture folder..."
    $env:WB_HANDS_PIPE = $pipe
    $env:WB_BRAIN_PROFILE_ROOT = $profileRoot
    try {
        $process = Start-Process -FilePath $devenv -ArgumentList @('/rootsuffix', $RootSuffix, "`"$workspace`"") -PassThru
    }
    finally {
        Remove-Item Env:WB_HANDS_PIPE, Env:WB_BRAIN_PROFILE_ROOT -ErrorAction SilentlyContinue
    }

    # The editor host serves the Hands pipe once Visual Studio has connected to its editor pipe.
    Write-Host "Waiting for Hands on pipe '$pipe'..."
    $deadline = (Get-Date).AddSeconds($PipeTimeoutSeconds)
    while (-not (Test-Path "\\.\pipe\$pipe")) {
        if ($process.HasExited) { throw 'Visual Studio exited before it connected to the editor host.' }
        if ($editorHost.HasExited) { throw "The editor host exited: $(Get-EditorHostTail)" }
        if ((Get-Date) -gt $deadline) { throw "Hands did not open pipe '$pipe' within $PipeTimeoutSeconds s." }
        Start-Sleep -Milliseconds 500
    }

    Write-Host "Running the conformance suite..."
    $env:WB_CONFORMANCE_PIPE = $pipe
    $env:WB_CONFORMANCE_WORKSPACE = $workspace
    $testArgs = @($suite, '--nologo', '--logger', 'console;verbosity=normal')
    if ($Filter) { $testArgs += '--filter', $Filter }
    dotnet test @testArgs
    $exitCode = $LASTEXITCODE
}
finally {
    Remove-Item Env:WB_CONFORMANCE_PIPE, Env:WB_CONFORMANCE_WORKSPACE -ErrorAction SilentlyContinue
    if ($KeepOpen -and $process) {
        Write-Host "Left open: Visual Studio (/rootsuffix $RootSuffix) on $workspace."
    }
    else {
        if ($process -and -not $process.HasExited) { Stop-Process -Id $process.Id -Force -ErrorAction SilentlyContinue }
        if ($editorHost -and -not $editorHost.HasExited) { Stop-Process -Id $editorHost.Id -Force -ErrorAction SilentlyContinue }
        Start-Sleep -Seconds 2
        Remove-Item -Recurse -Force $scratch -ErrorAction SilentlyContinue
    }
}
exit $exitCode
