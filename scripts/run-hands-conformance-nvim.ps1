<#
.SYNOPSIS
  Runs the Hands conformance suite (docs/hands-protocol.md) against Neovim with contrepoint.nvim, through the in-app
  Hands host (docs/editor-protocol.md): Neovim inside WSL (default), or Neovim on Windows with -Native.

.DESCRIPTION
  Copies the fixture workspace to a scratch folder, starts the standalone in-app host
  (tests/WonderBuild.Hands.EditorHost), starts headless Neovim on the workspace with the plugin from this repository,
  waits for the Hands pipe, runs the suite, then stops both and removes the scratch folder unless -KeepScratch is given.
  - WSL: the host watches a discovery folder of its own; the plugin listens on TCP in WSL mode.
  - -Native: the host serves an editor pipe of its own; Windows Neovim (-Nvim, default from PATH) connects to it.
  - -Nvim is the Neovim to run: a Windows path with -Native, a Linux path in the distribution otherwise (for example an
    older Neovim unpacked in the home folder), default nvim from PATH.

  For WSL the scratch folder must be one WSL can see as the app does: not under a virtualized AppData (the Claude
  desktop app's shell sees one), hence -ScratchRoot.

  -PluginPath is the contrepoint.nvim checkout to load. By default: the repository's own contrepoint.nvim folder when
  there is one, otherwise a clone next to the repository (../contrepoint.nvim): the public repository does not carry
  the plugin, which is published on its own (https://github.com/drealform/contrepoint.nvim).

  -Filter leaves out the two tests that need the TypeScript fixture's symbols by default (they need a TypeScript
  language server); pass -Filter '' to run them all.

.EXAMPLE
  ./scripts/run-hands-conformance-nvim.ps1 -ScratchRoot G:\WSL\conformance
.EXAMPLE
  ./scripts/run-hands-conformance-nvim.ps1 -Native
#>
param(
    [switch]$Native,
    [string]$Nvim = 'nvim',
    [string]$Distro = 'Ubuntu',
    [string]$ScratchRoot = [IO.Path]::GetTempPath(),
    [string]$PluginPath,
    [int]$PipeTimeoutSeconds = 60,
    [switch]$KeepScratch,
    [string]$Filter = 'FullyQualifiedName!~SymbolMap_&FullyQualifiedName!~ReplacesAWholeSymbol'
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$fixture = Join-Path $repo 'tests\WonderBuild.Hands.Conformance\Fixture'
$suite = Join-Path $repo 'tests\WonderBuild.Hands.Conformance'
$hostProject = Join-Path $repo 'tests\WonderBuild.Hands.EditorHost'

if (-not $PluginPath) {
    $PluginPath = @((Join-Path $repo 'contrepoint.nvim'), (Join-Path (Split-Path -Parent $repo) 'contrepoint.nvim')) |
        Where-Object { Test-Path -LiteralPath (Join-Path $_ 'lua\contrepoint\init.lua') } | Select-Object -First 1
    if (-not $PluginPath) {
        throw "No contrepoint.nvim found in $repo or next to it: clone https://github.com/drealform/contrepoint.nvim to $(Join-Path (Split-Path -Parent $repo) 'contrepoint.nvim'), or pass -PluginPath."
    }
}
elseif (-not (Test-Path -LiteralPath (Join-Path $PluginPath 'lua\contrepoint\init.lua'))) {
    throw "-PluginPath '$PluginPath' is not a contrepoint.nvim checkout (no lua\contrepoint\init.lua)."
}
$PluginPath = (Resolve-Path -LiteralPath $PluginPath).Path
Write-Host "Plugin: $PluginPath"

function ConvertTo-WslPath([string]$path) {
    $converted = (& wsl.exe -d $Distro -- wslpath -u ($path -replace '\\', '/')) -replace "`0", ''
    if (-not $converted) { throw "wslpath could not convert $path." }
    return $converted.Trim()
}

dotnet build $hostProject -v q -nologo
if ($LASTEXITCODE -ne 0) { throw 'Building the editor host failed.' }
$hostDll = Get-ChildItem (Join-Path $hostProject 'bin\Debug') -Recurse -Filter 'WonderBuild.Hands.EditorHost.dll' | Select-Object -First 1

$id = [guid]::NewGuid().ToString('N').Substring(0, 8)
$scratch = Join-Path $ScratchRoot "wb-conformance-nvim-$id"
$workspace = Join-Path $scratch 'workspace'
$discovery = Join-Path $scratch 'discovery'
# The host writes the editor pipe's token file in this profile, as the app does; the plugin reads it (pipe_token_dir).
$profileRoot = Join-Path $scratch 'brain-profile'
$pipeTokenDir = (Join-Path $profileRoot 'Contrepoint\pipe') -replace '\\', '/'
$pipe = "WonderBuildConformance-nvim-$id"
$editorPipe = "ContrepointEditor-conformance-$id"
New-Item -ItemType Directory -Force $workspace, $discovery | Out-Null
Copy-Item -Recurse -Force (Join-Path $fixture '*') $workspace
Write-Host "Scratch folder: $scratch"

$init = Join-Path $scratch 'init.lua'
$hostLog = Join-Path $scratch 'editor-host.log'
$hostArgs = @($hostDll.FullName, '--hands-pipe', $pipe, '--timeout', $PipeTimeoutSeconds)
$nvimOut = @{ RedirectStandardOutput = (Join-Path $scratch 'nvim.out'); RedirectStandardError = (Join-Path $scratch 'nvim.err') }

if ($Native) {
    $plugin = $PluginPath -replace '\\', '/'
    @"
vim.opt.rtp:prepend('$plugin')
vim.o.swapfile = false
vim.o.shadafile = 'NONE'
vim.o.hidden = true
require('contrepoint').setup({ wsl = 'off', pipe_name = '$editorPipe', pipe_token_dir = '$pipeTokenDir', auto_connect = true, reconnect_interval_ms = 500, start_app = false, set_title = false })
"@ | Set-Content -Path $init -Encoding ascii
    $hostArgs += '--editor-pipe', $editorPipe, '--profile-root', "`"$profileRoot`""
}
else {
    $wslPlugin = ConvertTo-WslPath $PluginPath
    $wslWorkspace = ConvertTo-WslPath $workspace
    $wslDiscovery = ConvertTo-WslPath $discovery
    @"
vim.opt.rtp:prepend('$wslPlugin')
vim.o.swapfile = false
vim.o.shadafile = 'NONE'
vim.o.hidden = true
require('contrepoint').setup({ wsl = 'on', wsl_discovery_dir = '$wslDiscovery', auto_connect = true, start_app = false, set_title = false })
"@ | Set-Content -Path $init -Encoding ascii
    $hostArgs += '--wsl-folder', $discovery
}

$exitCode = 1
$editorHost = $null
$neovim = $null
$wslInit = $null
try {
    # Started inside the try, so a Neovim that cannot start still stops the host below.
    $editorHost = Start-Process dotnet -ArgumentList $hostArgs -PassThru -NoNewWindow `
        -RedirectStandardOutput $hostLog -RedirectStandardError (Join-Path $scratch 'editor-host.err')
    if ($Native) {
        $neovim = Start-Process $Nvim -ArgumentList @('--headless', '-u', "`"$init`"") -WorkingDirectory $workspace -PassThru -NoNewWindow @nvimOut
    }
    else {
        $wslInit = ConvertTo-WslPath $init
        # --cd, not "bash -c 'cd ...'": Start-Process joins the arguments without quoting them.
        $neovim = Start-Process wsl.exe -ArgumentList @('-d', $Distro, '--cd', $wslWorkspace, '--', $Nvim, '--headless', '-u', $wslInit) -PassThru -NoNewWindow @nvimOut
    }

    Write-Host "Waiting for the Hands pipe '$pipe'..."
    $deadline = (Get-Date).AddSeconds($PipeTimeoutSeconds)
    while (-not (Test-Path "\\.\pipe\$pipe")) {
        if ($editorHost.HasExited) { throw "The editor host exited: $(Get-Content $hostLog -Raw)" }
        if ($neovim.HasExited) { throw 'Neovim exited before connecting.' }
        if ((Get-Date) -gt $deadline) { throw "No Hands pipe within $PipeTimeoutSeconds s: $(Get-Content $hostLog -Raw)" }
        Start-Sleep -Milliseconds 250
    }

    Write-Host 'Running the conformance suite...'
    $env:WB_CONFORMANCE_PIPE = $pipe
    $env:WB_CONFORMANCE_WORKSPACE = $workspace
    $testArgs = @($suite, '--nologo', '--logger', 'console;verbosity=normal')
    if ($Filter) { $testArgs += '--filter', $Filter }
    dotnet test @testArgs
    $exitCode = $LASTEXITCODE
}
finally {
    Remove-Item Env:WB_CONFORMANCE_PIPE, Env:WB_CONFORMANCE_WORKSPACE -ErrorAction SilentlyContinue
    if ($wslInit) { & wsl.exe -d $Distro -- pkill -f "nvim --headless -u $wslInit" 2>$null | Out-Null }
    foreach ($process in @($neovim, $editorHost)) {
        if ($process -and -not $process.HasExited) { Stop-Process -Id $process.Id -Force -ErrorAction SilentlyContinue }
    }
    if ($KeepScratch) { Write-Host "Kept: $scratch" }
    else {
        Start-Sleep -Seconds 1
        Remove-Item -Recurse -Force $scratch -ErrorAction SilentlyContinue
    }
}
exit $exitCode
