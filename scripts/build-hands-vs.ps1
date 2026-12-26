<#
.SYNOPSIS
  Builds Contrepoint Hands for Visual Studio (the VSIX) with Visual Studio's MSBuild.

.DESCRIPTION
  A VSIX builds with Visual Studio's own MSBuild, not with `dotnet build`, so it is not part of Contrepoint.slnx. It
  carries WonderBuild.Hands.Plugin and the contracts only: no locator script, so no npm step.

  -DeployTo <suffix> also deploys the extension into that Visual Studio root suffix (an isolated hive such as
  WbConformance or WbE2E, started with `devenv /rootsuffix <suffix>`).

  -Install installs the built .vsix into your normal Visual Studio with VSIXInstaller. Close Visual Studio first: the
  installer refuses (exit code 2004) while any process of that Visual Studio runs, and that includes the MSBuild
  worker nodes an earlier Visual Studio or command-line build leaves idle for a while. The script lists them before
  installing; -StopBuildNodes ends those MSBuild nodes for you. Without -Install or -DeployTo, nothing is installed
  anywhere.

  A Hands built here finds the WPF Brain built in this repository (src/WonderBuild.Brain.Wpf/bin/Debug or Release)
  unless Tools > Options > Contrepoint names another.

.EXAMPLE
  ./scripts/build-hands-vs.ps1
  ./scripts/build-hands-vs.ps1 -DeployTo WbConformance
  ./scripts/build-hands-vs.ps1 -Install
  ./scripts/build-hands-vs.ps1 -Install -StopBuildNodes
#>
param(
    [string]$Configuration = 'Release',
    [string]$DeployTo,
    [switch]$Install,
    [switch]$StopBuildNodes
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$project = Join-Path $repo 'src\WonderBuild.Hands.VisualStudio\WonderBuild.Hands.VisualStudio.csproj'

$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
if (-not (Test-Path $vswhere)) { throw 'Visual Studio is not installed (vswhere.exe not found).' }
$msbuild = & $vswhere -latest -prerelease -requires Microsoft.Component.MSBuild -find 'MSBuild\**\Bin\MSBuild.exe' | Select-Object -First 1
if (-not $msbuild) { throw 'No Visual Studio with MSBuild found.' }

$properties = @("/p:Configuration=$Configuration")
if ($DeployTo) { $properties += '/p:DeployExtension=true', "/p:VSSDKTargetPlatformRegRootSuffix=$DeployTo" }

# No node reuse: idle worker nodes left behind would block VSIXInstaller below.
& $msbuild $project /restore /nologo /v:m /nodeReuse:false @properties
if ($LASTEXITCODE -ne 0) { throw "The VSIX did not build (MSBuild exit code $LASTEXITCODE)." }

$vsix = Join-Path (Split-Path -Parent $project) "bin\$Configuration\net472\WonderBuild.Hands.VisualStudio.vsix"
Write-Host "VSIX: $vsix"
if ($DeployTo) {
    # MSBuild can succeed without deploying (the hive's extension folder was once left empty), so the DLLs built now are
    # looked for there.
    $output = Split-Path -Parent $vsix
    $extensions = Join-Path $env:LOCALAPPDATA "Microsoft\VisualStudio\*$DeployTo\Extensions"
    foreach ($name in 'WonderBuild.Hands.VisualStudio.dll', 'WonderBuild.Hands.Plugin.dll') {
        $hash = (Get-FileHash (Join-Path $output $name)).Hash
        $deployed = Get-ChildItem $extensions -Recurse -Filter $name -ErrorAction SilentlyContinue |
            Where-Object { (Get-FileHash $_.FullName).Hash -eq $hash } | Select-Object -First 1
        if (-not $deployed) { throw "MSBuild reported success, but the $name built now is not in Visual Studio root suffix '$DeployTo'." }
    }
    Write-Host "Deployed to Visual Studio root suffix '$DeployTo': $($deployed.DirectoryName)"
}

if ($Install) {
    $installPath = & $vswhere -latest -prerelease -property installationPath
    $installer = Join-Path $installPath 'Common7\IDE\VSIXInstaller.exe'
    if (-not (Test-Path $installer)) { throw "VSIXInstaller.exe not found at $installer." }

    # VSIXInstaller refuses while any process of this Visual Studio runs: devenv and its helpers, and idle MSBuild nodes.
    function Get-BlockingProcesses {
        $prefix = $installPath.TrimEnd('\') + '\'
        Get-Process | Where-Object {
            $path = $null
            try { $path = $_.Path } catch { }
            $path -and $path.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)
        }
    }

    $blocking = @(Get-BlockingProcesses)
    if ($StopBuildNodes) {
        $nodes = @($blocking | Where-Object { $_.ProcessName -eq 'MSBuild' })
        if ($nodes.Count -gt 0) {
            Write-Host "Stopping $($nodes.Count) idle MSBuild node(s) of this Visual Studio..."
            $nodes | Stop-Process -Force -ErrorAction SilentlyContinue
            Start-Sleep -Seconds 1
        }
        $blocking = @(Get-BlockingProcesses)
    }
    if ($blocking.Count -gt 0) {
        $list = ($blocking | ForEach-Object { "  - $($_.ProcessName) ($($_.Id))" }) -join "`n"
        $hint = if ($blocking | Where-Object { $_.ProcessName -eq 'devenv' }) { 'Close Visual Studio, then run this again.' }
                else { 'Close them (add -StopBuildNodes to end idle MSBuild nodes), then run this again.' }
        throw "VSIXInstaller cannot install while these processes of Visual Studio run:`n$list`n$hint"
    }

    Write-Host "Installing into Visual Studio ($installPath)..."
    $process = Start-Process -FilePath $installer -ArgumentList @('/quiet', "`"$vsix`"") -Wait -PassThru
    if ($process.ExitCode -ne 0) { throw "VSIXInstaller failed (exit code $($process.ExitCode)); see the newest dd_VSIXInstaller_*.log in %TEMP%." }
    Write-Host 'Installed. Start Visual Studio; Hands serves the WonderBuildBridge pipe once it has started.'
}
