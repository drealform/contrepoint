# Writes contrepoint-manifest.json, the list of a release's files that the editor extensions read: for each
# versioned file its kind, platform, size, SHA-256 and download link, plus the release's version,
# tag and source commit. Run by the release workflow's checksums job on the downloaded release files, before
# checksums.sha256, so the manifest is checksummed and attested like the rest.
#
# Only versioned names are listed (contrepoint-wpf-win-x64-0.9.0.zip); the fixed-name copies are the same bytes.
# INVARIANT: every versioned file has a kind below, and every kind is present unless named in -Optional; anything
# else fails the release, so a new build cannot ship unlisted and a missing one cannot ship silently.
# -Optional is for experimental builds (macOS) that may fail or find no runner without holding back the others.
param(
    [Parameter(Mandatory)] [string] $Folder,
    [Parameter(Mandatory)] [string] $Version,
    [Parameter(Mandatory)] [string] $Tag,
    [Parameter(Mandatory)] [string] $Commit,
    [Parameter(Mandatory)] [string] $Repository,
    [string] $Output = (Join-Path $Folder 'contrepoint-manifest.json'),
    [string[]] $Optional = @()
)

$ErrorActionPreference = 'Stop'

# Name stem (before -<version>) → what it is. `requires` is null when the file runs on its own.
# INVARIANT: the small WPF build's runtime is the major of ContrepointTargetFramework in Directory.Build.props
# (RuntimeRequirementTests pins it, with both editors' SmallBuildRuntimeMajor).
$kinds = [ordered]@{
    'contrepoint-vscode'            = @{ kind = 'extension-vscode';        platform = 'any';      requires = $null }
    'contrepoint-visualstudio'      = @{ kind = 'extension-visualstudio';  platform = 'win-x64';  requires = $null }
    'contrepoint-wpf-win-x64'       = @{ kind = 'app-wpf';                 platform = 'win-x64';  requires = $null }
    'contrepoint-wpf-win-x64-small' = @{ kind = 'app-wpf-small';           platform = 'win-x64';  requires = 'dotnet-desktop-runtime-10' }
    'contrepoint-godot-win-x64'     = @{ kind = 'app-godot';               platform = 'win-x64';  requires = $null }
    'contrepoint-godot-linux-x64'   = @{ kind = 'app-godot';               platform = 'linux-x64'; requires = $null }
    'contrepoint-godot-macos'       = @{ kind = 'app-godot';               platform = 'macos';    requires = $null }
}

$versionPattern = '^(?<stem>.+)-' + [regex]::Escape($Version) + '\.(?<ext>zip|tar\.gz|vsix)$'
$files = @()
$seen = @{}
foreach ($file in Get-ChildItem -LiteralPath $Folder -File | Sort-Object Name) {
    if ($file.Name -in 'checksums.sha256', 'contrepoint-manifest.json') { continue }
    $match = [regex]::Match($file.Name, $versionPattern)
    if (-not $match.Success) { continue } # a fixed-name copy
    $stem = $match.Groups['stem'].Value
    if (-not $kinds.Contains($stem)) { throw "No kind for the release file $($file.Name): add it to release-manifest.ps1." }
    $entry = $kinds[$stem]
    $seen[$stem] = $true
    $files += [ordered]@{
        name     = $file.Name
        kind     = $entry.kind
        platform = $entry.platform
        requires = $entry.requires
        size     = $file.Length
        sha256   = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
        url      = "https://github.com/$Repository/releases/download/$Tag/$($file.Name)"
    }
}

$unknown = @($Optional | Where-Object { -not $kinds.Contains($_) })
if ($unknown.Count -gt 0) { throw "-Optional names no release file kind: $($unknown -join ', ')." }
$missing = @($kinds.Keys | Where-Object { -not $seen.ContainsKey($_) -and $Optional -notcontains $_ })
if ($missing.Count -gt 0) { throw "The release has no file for: $($missing -join ', ')." }

$manifest = [ordered]@{
    schema     = 1
    version    = $Version
    tag        = $Tag
    commit     = $Commit
    repository = $Repository
    releaseUrl = "https://github.com/$Repository/releases/tag/$Tag"
    sourceUrl  = "https://github.com/$Repository/tree/$Commit"
    files      = $files
}
$manifest | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $Output -Encoding utf8NoBOM
Write-Host "Wrote $Output with $($files.Count) files."
