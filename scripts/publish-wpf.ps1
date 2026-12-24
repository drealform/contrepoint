<#
.SYNOPSIS
  Builds a Windows app download as it is released, the terminal included, in artifacts\publish\wpf-win-x64-<kind>.
.DESCRIPTION
  standalone: .NET included. Contrepoint.Wpf.exe and Contrepoint.Terminal.exe at the top, everything they share (.NET
  too) once in app\. small: two single-file programs that use the installed .NET.
.EXAMPLE
  .\scripts\publish-wpf.ps1 standalone -SelfTest
#>
param(
    [Parameter(Mandatory)][ValidateSet('standalone', 'small')][string]$Kind,
    # Starts both programs once with a throwaway profile.
    [switch]$SelfTest
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$folder = Join-Path $repo "artifacts\publish\wpf-win-x64-$Kind"
if (Test-Path $folder) { Remove-Item $folder -Recurse -Force }

dotnet publish (Join-Path $repo 'src\WonderBuild.Brain.Wpf') "-p:PublishProfile=win-x64-$Kind"
if ($LASTEXITCODE -ne 0) { throw "Publishing the WPF app failed (exit code $LASTEXITCODE)." }

$terminal = @{ Rid = 'win-x64'; Into = $folder; SelfTest = $SelfTest }
if ($Kind -eq 'small') {
    & (Join-Path $PSScriptRoot 'publish-terminal.ps1') @terminal -Small
} else {
    $app = Join-Path $folder 'app'
    & (Join-Path $PSScriptRoot 'lift-program.ps1') (Join-Path $app 'Contrepoint.Wpf.exe')
    Move-Item (Join-Path $app 'LICENSE'), (Join-Path $app 'THIRD-PARTY-NOTICES.md') $folder
    & (Join-Path $PSScriptRoot 'publish-terminal.ps1') @terminal -Share $app
}

# INVARIANT: every download carries the licence and the third-party notices (PolyForm Shield, Notices).
foreach ($required in 'Contrepoint.Wpf.exe', 'Contrepoint.Terminal.exe', 'LICENSE', 'THIRD-PARTY-NOTICES.md') {
    if (-not (Test-Path (Join-Path $folder $required))) { throw "$required is missing from $folder." }
}

if ($SelfTest) {
    $testProfile = Join-Path ([IO.Path]::GetTempPath()) "contrepoint-wpf-$([guid]::NewGuid().ToString('N'))"
    $process = Start-Process (Join-Path $folder 'Contrepoint.Wpf.exe') -PassThru -ArgumentList '--self-test-no-keystore', '--profile-root', "`"$testProfile`"", '--hands-pipe', 'ContrepointWpfSelfTest'
    $null = $process.Handle # without the handle taken at once, ExitCode can read empty after the exit
    $finished = $process.WaitForExit(120000)
    if (-not $finished) { $process.Kill() }
    if (-not $finished -or $process.ExitCode -ne 0) {
        Get-ChildItem $testProfile -Recurse -Filter '*.log' -ErrorAction SilentlyContinue | ForEach-Object { Get-Content $_.FullName -Tail 200 }
        throw "The WPF app's self-test failed ($(if ($finished) { "exit code $($process.ExitCode)" } else { 'not finished in 2 minutes' }))."
    }
    Write-Host 'WPF self-test passed.'
}
