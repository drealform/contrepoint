<#
.SYNOPSIS
  Publishes the terminal front end (Contrepoint.Terminal) into the folder of an app download.
.DESCRIPTION
  -Share <folder>: the app's files, .NET included, lie loose in that folder of the download (app\ of the WPF build,
  data_* of a Godot export). The terminal adds under 1 MB there and its program at the top. The app must be published
  from the same sources with the same .NET SDK.

  -Small: one file that uses the installed .NET (beside the small WPF build). Neither: one file with its own .NET (macOS:
  the files of the .app are signed), plus the default prompts when the folder has none.

  The release jobs call it for every download (publish-wpf.ps1 in release.yml; godot.yml).

  For macOS give both platforms: Contrepoint.Terminal is then a two-line script that starts the program for the Mac's
  chip (a single-file .NET program cannot be a universal one).
.EXAMPLE
  .\scripts\publish-terminal.ps1 -Rid win-x64 -Into artifacts\terminal -SelfTest
  .\scripts\publish-terminal.ps1 -Rid win-x64 -Into artifacts\godot -Share artifacts\godot\data_WonderBuild.Brain.Godot_windows_x86_64
#>
param(
    [Parameter(Mandatory)][ValidateSet('win-x64', 'linux-x64', 'osx-x64', 'osx-arm64')][string[]]$Rid,
    [Parameter(Mandatory)][string]$Into,
    [switch]$Small,
    # A folder directly in -Into that holds the app's own files and .NET.
    [string]$Share,
    # Starts the published program once with a throwaway profile; only a program this computer can run.
    [switch]$SelfTest
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$project = Join-Path $repo 'src/WonderBuild.Brain.Terminal/WonderBuild.Brain.Terminal.csproj'
New-Item -ItemType Directory -Force $Into | Out-Null
$Into = (Resolve-Path $Into).Path

if ($Share) {
    $Share = (Resolve-Path $Share).Path
    if ($Small -or $Rid.Count -ne 1 -or (Split-Path $Share -Parent) -ne $Into) { throw '-Share takes one platform, no -Small, and a folder directly in -Into.' }
    $out = Join-Path $repo "artifacts/publish/terminal-$Rid-shared"
    if (Test-Path $out) { Remove-Item $out -Recurse -Force }
    dotnet publish $project -c Release -r $Rid[0] --self-contained true -o $out `
        -p:DebugType=embedded -p:CopyOutputSymbolsToPublishDirectory=false -p:AllowedReferenceRelatedFileExtensions=none
    if ($LASTEXITCODE -ne 0) { throw "Publishing the terminal for $Rid failed (exit code $LASTEXITCODE)." }

    # INVARIANT: only the terminal's own files are copied. The app's copy of a shared one stays, even where they differ (its
    # WindowsBase.dll is the real one, the terminal's an empty stand-in); one the app lacks, or has older, stops the build.
    $own = Get-ChildItem $out -File -Filter 'Contrepoint.Terminal*'
    foreach ($file in Get-ChildItem $out -File | Where-Object { $_.Name -notlike 'Contrepoint.Terminal*' }) {
        $theirs = Join-Path $Share $file.Name
        if (-not (Test-Path $theirs)) { throw "The terminal needs $($file.Name), which the app does not have in $Share." }
        if ($file.Extension -ne '.dll') { continue }
        try { $needed = [Reflection.AssemblyName]::GetAssemblyName($file.FullName).Version } catch [BadImageFormatException] { continue } # native
        $has = [Reflection.AssemblyName]::GetAssemblyName($theirs).Version
        if ($has -lt $needed) { throw "The terminal needs $($file.Name) $needed; the app has $has in $Share." }
    }
    $own | Copy-Item -Destination $Share -Force
    & (Join-Path $PSScriptRoot 'lift-program.ps1') (Join-Path $Share $(if ($Rid[0] -eq 'win-x64') { 'Contrepoint.Terminal.exe' } else { 'Contrepoint.Terminal' }))
}

foreach ($one in $Rid | Where-Object { -not $Share }) {
    $out = Join-Path $repo "artifacts/publish/terminal-$one$(if ($Small) { '-small' })"
    if (Test-Path $out) { Remove-Item $out -Recurse -Force }
    $selfContained = if ($Small) { 'false' } else { 'true' }
    # Compression needs a self-contained build. Symbols stay inside the assemblies, as in the WPF publish profiles.
    dotnet publish $project -c Release -r $one --self-contained $selfContained -o $out `
        -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true "-p:EnableCompressionInSingleFile=$selfContained" `
        -p:DebugType=embedded -p:CopyOutputSymbolsToPublishDirectory=false -p:AllowedReferenceRelatedFileExtensions=none
    if ($LASTEXITCODE -ne 0) { throw "Publishing the terminal for $one failed (exit code $LASTEXITCODE)." }

    $program = if ($one -eq 'win-x64') { 'Contrepoint.Terminal.exe' } else { 'Contrepoint.Terminal' }
    $name = switch ($one) { 'osx-x64' { "$program-x86_64" } 'osx-arm64' { "$program-arm64" } default { $program } }
    Copy-Item (Join-Path $out $program) (Join-Path $Into $name) -Force
    if (-not (Test-Path (Join-Path $Into 'Prompts'))) { Copy-Item (Join-Path $out 'Prompts') $Into -Recurse }
}

if ($Rid -like 'osx-*') {
    $script = Join-Path $Into 'Contrepoint.Terminal'
    [IO.File]::WriteAllText($script, "#!/bin/sh`nexec `"`$(dirname `"`$0`")/Contrepoint.Terminal-`$(uname -m)`" `"`$@`"`n")
    chmod +x $script
}

if ($SelfTest) {
    $program = Join-Path $Into $(if ($Rid -contains 'win-x64') { 'Contrepoint.Terminal.exe' } else { 'Contrepoint.Terminal' })
    $testProfile = Join-Path ([IO.Path]::GetTempPath()) "contrepoint-terminal-$([guid]::NewGuid().ToString('N'))"
    # The key store is the apps' own code, tested by their self-test.
    & $program --self-test-no-keystore --profile-root $testProfile --hands-pipe ContrepointTerminalSelfTest
    if ($LASTEXITCODE -ne 0) {
        Get-ChildItem $testProfile -Recurse -Filter '*.log' -ErrorAction SilentlyContinue | ForEach-Object { Get-Content $_.FullName -Tail 200 }
        throw "The terminal's self-test failed (exit code $LASTEXITCODE)."
    }
}
