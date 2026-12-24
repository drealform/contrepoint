<#
.SYNOPSIS
  Moves a published .NET program one folder up, out of the folder that keeps its files: app\X.exe becomes X.exe.
.DESCRIPTION
  A download then shows its programs at the top, with the .NET files they share in one folder below.

  A .NET program file is a small starter that holds the path of its .dll, relative to itself, in a field of 1024 bytes
  the SDK fills in at build time (the start files of .NET global tools point into a subfolder the same way). This
  writes "<folder>/X.dll" there. Not for a single-file program, which has no .dll, or a signed one.
.EXAMPLE
  .\scripts\lift-program.ps1 artifacts\publish\wpf-win-x64-standalone\app\Contrepoint.Wpf.exe
#>
param([Parameter(Mandatory)][string]$Program)

$ErrorActionPreference = 'Stop'
$file = Get-Item -LiteralPath $Program
$isWindowsProgram = $file.Extension -eq '.exe'
$dll = $(if ($isWindowsProgram) { $file.BaseName } else { $file.Name }) + '.dll'
if (-not (Test-Path (Join-Path $file.DirectoryName $dll))) { throw "$dll is not beside ${Program}: not a program with its files beside it." }

$utf8 = New-Object System.Text.UTF8Encoding $false
$latin1 = [Text.Encoding]::GetEncoding(28591) # one character per byte, so a text search finds a byte's place
$bytes = [IO.File]::ReadAllBytes($file.FullName)
$text = $latin1.GetString($bytes)
$at = $text.IndexOf("$dll`0", [StringComparison]::Ordinal)
if ($at -lt 0 -or $text.IndexOf("$dll`0", $at + 1, [StringComparison]::Ordinal) -ge 0) { throw "The path of $dll was not found once in $Program." }
$path = $utf8.GetBytes($file.Directory.Name + $(if ($isWindowsProgram) { '\' } else { '/' }) + $dll)
# The rest of the field is empty; anything else there means this is not the field.
if ($path.Length -ge 1024 -or $text.Substring($at + $dll.Length, 1024 - $dll.Length).Trim([char]0).Length -gt 0) { throw "No room for the new path in $Program." }
[Array]::Copy($path, 0, $bytes, $at, $path.Length)

$lifted = Join-Path $file.Directory.Parent.FullName $file.Name
[IO.File]::WriteAllBytes($lifted, $bytes)
if ($env:OS -ne 'Windows_NT') { chmod +x $lifted }
Remove-Item -LiteralPath $file.FullName
