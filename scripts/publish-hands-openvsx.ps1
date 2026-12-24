<#
.SYNOPSIS
  Packages Contrepoint Hands for Open VSX (Cursor, VSCodium, Windsurf) with the WPF Brain bundled, and publishes it
  only when -Publish is given.

.DESCRIPTION
  The package is built in a staging copy (artifacts/openvsx/stage):
  - The Brain is published into the stage's bin. A Brain in WonderBuild.Hands/bin would win over the Debug Brain in
    every later dev install.
  - The dev marker files (brain-debug-path.txt, godot-project-path.txt), tests and sources stay out.
  - The package targets win32-x64 only: the Brain is a self-contained win-x64 exe.
  The result is artifacts/openvsx/contrepoint-<version>-win32-x64.vsix, checked before anything is published.

  -Universal packages Hands alone, for every platform: no Brain and no target platform, as the release workflow builds
  it (artifacts/openvsx/contrepoint-<version>.vsix). Hands then needs a Brain from the release or a self-built one.

  -Publish uploads that file with ovsx. -CreateNamespace claims the 'drealform' namespace first (needed once). Both
  read the access token from the OVSX_PAT environment variable; it is never passed on a command line.

.EXAMPLE
  ./scripts/publish-hands-openvsx.ps1
  ./scripts/publish-hands-openvsx.ps1 -Universal
  $env:OVSX_PAT = '<token>'; ./scripts/publish-hands-openvsx.ps1 -CreateNamespace -Publish
#>
param(
    [switch]$Publish,
    [switch]$CreateNamespace,
    [switch]$SkipTests,
    [switch]$Universal
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$hands = Join-Path $repo 'WonderBuild.Hands'
$outRoot = Join-Path $repo 'artifacts\openvsx'
$stage = Join-Path $outRoot 'stage'
# The bundled Brain is a self-contained win-x64 exe; a universal package has none and no target.
$target = if ($Universal) { $null } else { 'win32-x64' }

function Invoke-Checked([string]$what, [scriptblock]$command) {
    # Windows PowerShell turns a native tool's stderr (vsce and npm print warnings there) into a terminating error
    # under 'Stop'; the exit code decides instead.
    $ErrorActionPreference = 'Continue'
    & $command 2>&1 | ForEach-Object { "$_" }
    if ($LASTEXITCODE -ne 0) { throw "$what failed (exit code $LASTEXITCODE)." }
}

if (($Publish -or $CreateNamespace) -and -not $env:OVSX_PAT) {
    throw 'Set the OVSX_PAT environment variable to your Open VSX access token first.'
}

$package = Get-Content (Join-Path $hands 'package.json') -Raw | ConvertFrom-Json
$version = $package.version
$vsix = Join-Path $outRoot ($(if ($target) { "contrepoint-$version-$target.vsix" } else { "contrepoint-$version.vsix" }))
$vsce = Join-Path $hands 'node_modules\.bin\vsce.cmd'
$ovsx = Join-Path $hands 'node_modules\.bin\ovsx.cmd'

Push-Location $hands
try {
    if (-not (Test-Path $vsce) -or -not (Test-Path $ovsx)) {
        Write-Host 'Installing the pinned dependencies (npm ci)...'
        Invoke-Checked 'npm ci' { npm ci --no-audit --no-fund }
    }
    Write-Host 'Compiling Hands...'
    Invoke-Checked 'Compile' { npm run compile --silent }
    if (-not $SkipTests) {
        Write-Host 'Running the extension tests...'
        Invoke-Checked 'Tests' { npm test --silent }
    }
}
finally {
    Pop-Location
}

Write-Host "Staging $stage..."
if (Test-Path $stage) { Remove-Item -Recurse -Force $stage }
New-Item -ItemType Directory -Force $stage, (Join-Path $stage 'images') | Out-Null
foreach ($file in 'README.md', 'LICENSE') { Copy-Item (Join-Path $hands $file) $stage }
Copy-Item (Join-Path $repo 'CHANGELOG.md') $stage   # the product's What's new, shown as the extension's Changelog
Copy-Item (Join-Path $hands 'images\icon.png') (Join-Path $stage 'images')
Copy-Item -Recurse (Join-Path $hands 'out') (Join-Path $stage 'out')
Remove-Item -Recurse -Force (Join-Path $stage 'out\test') -ErrorAction SilentlyContinue
Get-ChildItem (Join-Path $stage 'out') -Recurse -Filter *.map | Remove-Item -Force
# The stage holds only what ships; the file just tells vsce so.
[IO.File]::WriteAllText((Join-Path $stage '.vscodeignore'), "**/*.map`n**/*.pdb`n")

# Already compiled, and the stage has no node_modules: no prepublish step and no dependencies to list.
$staged = Get-Content (Join-Path $hands 'package.json') -Raw | ConvertFrom-Json
$staged.scripts = [pscustomobject]@{}
$staged.PSObject.Properties.Remove('devDependencies')
[IO.File]::WriteAllText((Join-Path $stage 'package.json'), ($staged | ConvertTo-Json -Depth 32), (New-Object Text.UTF8Encoding $false))

if (-not $Universal) {
    Write-Host 'Publishing the WPF Brain (Release, self-contained win-x64)...'
    $brainProject = Join-Path $repo 'src\WonderBuild.Brain.Wpf\WonderBuild.Brain.Wpf.csproj'
    Invoke-Checked 'Brain publish' {
        dotnet publish $brainProject -c Release -r win-x64 --self-contained true -nologo -v q `
            -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true `
            -o (Join-Path $stage 'bin')
    }
    Get-ChildItem (Join-Path $stage 'bin') -Recurse -Filter *.pdb | Remove-Item -Force
}

Write-Host "Packaging $vsix..."
if (Test-Path $vsix) { Remove-Item -Force $vsix }
Push-Location $stage
try {
    $targetArgs = if ($target) { @('--target', $target) } else { @() }
    Invoke-Checked 'vsce package' { & $vsce package @targetArgs --no-dependencies --out $vsix }
}
finally {
    Pop-Location
}

Write-Host 'Checking the package...'
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = [IO.Compression.ZipFile]::OpenRead($vsix)
try {
    $entries = $zip.Entries | ForEach-Object { $_.FullName }
    $manifest = (New-Object IO.StreamReader ($zip.GetEntry('extension.vsixmanifest').Open())).ReadToEnd()
}
finally {
    $zip.Dispose()
}
$problems = @()
$hasBrain = $entries -contains 'extension/bin/Contrepoint.Wpf.exe'
if (-not $Universal -and -not $hasBrain) { $problems += 'the Brain (extension/bin/Contrepoint.Wpf.exe) is missing' }
if ($Universal -and ($entries -match '^extension/bin/')) { $problems += 'a universal package must not carry a Brain (extension/bin)' }
if ($entries -notcontains 'extension/out/extension.js') { $problems += 'the compiled extension (extension/out/extension.js) is missing' }
if (-not ($entries -match '^extension/changelog\.md$')) { $problems += 'the changelog (extension/changelog.md) is missing' }
$leaked = $entries | Where-Object { $_ -match '(brain-debug-path|godot-project-path)\.txt$|^extension/(src|out/test)/|\.map$|\.pdb$' }
if ($leaked) { $problems += "files that must stay out: $($leaked -join ', ')" }
if ($target -and $manifest -notmatch "TargetPlatform=`"$target`"") { $problems += "the manifest does not target $target" }
if (-not $target -and $manifest -match 'TargetPlatform=') { $problems += 'a universal package must not name a target platform' }
if ($problems) { throw "The package is not fit to publish: $($problems -join '; ')." }

$size = (Get-Item $vsix).Length / 1MB
Write-Host ("Package OK: {0} ({1:N1} MB, {2} files, target {3})." -f $vsix, $size, $entries.Count, ($(if ($target) { $target } else { 'universal' })))

if ($CreateNamespace) {
    Write-Host "Creating the Open VSX namespace '$($package.publisher)'..."
    Invoke-Checked 'ovsx create-namespace' { & $ovsx create-namespace $package.publisher }
}

if ($Publish) {
    Write-Host "Publishing $version to Open VSX..."
    Invoke-Checked 'ovsx publish' { & $ovsx publish $vsix }
    Write-Host "Published: https://open-vsx.org/extension/$($package.publisher)/$($package.name)"
}
else {
    Write-Host 'Not published (pass -Publish). Try the package first: Install from VSIX in Cursor.'
}
