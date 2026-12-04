<#
.SYNOPSIS
  Packages Contrepoint Hands and installs it into VS Code, then verifies the installed version.

.DESCRIPTION
  The one way the extension is packaged and installed: scripts\reinstall-extension.bat runs it after building the Brain. On its
  own it neither rebuilds nor closes any running Brain, so it is safe while you work or while an e2e run uses its own
  test window. It fails (exit 1) unless VS Code reports exactly the version just packaged, so a silent install failure
  cannot go unnoticed. Windows that are already open keep the old version until they reload.

  Missing dependencies are installed with npm ci, exactly as package-lock.json pins them: never a newer TypeScript.

.PARAMETER Bump
  Increment the extension and Brain build version first (as scripts\reinstall-extension.bat --bump does).

.EXAMPLE
  powershell -NoProfile -File scripts\install-hands.ps1 -Bump
#>
param([switch]$Bump)

$ErrorActionPreference = 'Stop'
$repo  = Split-Path -Parent $PSScriptRoot
$hands = Join-Path $repo 'WonderBuild.Hands'

if ($Bump) {
    & node (Join-Path $repo 'scripts\bump-version.js') $repo
    if ($LASTEXITCODE -ne 0) { throw 'Version bump failed.' }
}

$version = (Get-Content (Join-Path $hands 'package.json') -Raw | ConvertFrom-Json).version
$vsix    = Join-Path $hands "contrepoint-$version.vsix"

Push-Location $hands
try {
    if (-not (Test-Path 'node_modules\typescript\bin\tsc')) {
        Write-Host 'Dependencies missing: installing them from package-lock.json (npm ci)...'
        & npm ci
        if ($LASTEXITCODE -ne 0) { throw 'npm ci failed.' }
    }

    Get-ChildItem -Filter '*.vsix' | Remove-Item -Force
    & npm run package
    if ($LASTEXITCODE -ne 0) { throw 'Packaging failed.' }
}
finally {
    Pop-Location
}

if (-not (Test-Path $vsix)) { throw "Expected package not found: $vsix" }

# The extension id changed three times: a copy under an old id would serve the same pipe, so it goes first.
foreach ($old in 'wonderbuild.wonderbuild-hands', 'wonderbuild.wonderbuild', 'contrepoint.contrepoint') {
    if (@(& code --list-extensions) -contains $old) {
        & code --uninstall-extension $old
        if ($LASTEXITCODE -ne 0) { throw "VS Code could not uninstall the old extension $old." }
    }
}

& code --install-extension $vsix --force
if ($LASTEXITCODE -ne 0) { throw "VS Code could not install $vsix." }

$installed = & code --list-extensions --show-versions | Where-Object { $_ -like 'drealform.contrepoint@*' }
if ($installed -ne "drealform.contrepoint@$version") {
    Write-Error "Install not confirmed: expected drealform.contrepoint@$version, VS Code reports '$installed'."
    exit 1
}

Write-Host "Installed and verified: $installed"
