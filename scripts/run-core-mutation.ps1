<#
.SYNOPSIS
  On-demand mutation testing of the editor host's C# core (src/WonderBuild.Hands.Host/Core) with Stryker.NET.

.DESCRIPTION
  Mutates only the Core folder and runs only the fast Core tests for each mutant (per-test coverage, Category=Slow and
  Category=Git left out), so a full pass takes minutes, not hours. Not part of CI. Reports land in
  tests/WonderBuild.Hands.Host.Tests/StrykerOutput/<timestamp>/reports (mutation-report.html, .json).
  -Since limits the pass to Core files changed against a git ref.
#>
param(
    [string]$Since,
    [int]$Concurrency = 0
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
Push-Location (Join-Path $repo 'tests/WonderBuild.Hands.Host.Tests')
try {
    dotnet tool restore
    if ($LASTEXITCODE -ne 0) { throw "dotnet tool restore failed ($LASTEXITCODE)." }
    $strykerArgs = @('dotnet-stryker', '--config-file', 'stryker-config.json')
    if ($Since) { $strykerArgs += @('--since', $Since) }
    if ($Concurrency -gt 0) { $strykerArgs += @('--concurrency', "$Concurrency") }
    dotnet tool run @strykerArgs
    exit $LASTEXITCODE
}
finally {
    Pop-Location
}
