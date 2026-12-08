[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$publish = Join-Path $root 'artifacts\preview-framework-dependent'
if (-not (Test-Path (Join-Path $publish 'OpsDock.App.exe'))) { throw 'Run the framework-dependent Release publish first.' }
$launcher = @'
@echo off
setlocal
set "OPSDOCK_DATA_HOME=%LOCALAPPDATA%\OpsDockV2-ComputerControl-RC5"
start "" "%~dp0OpsDock.App.exe"
'@
[IO.File]::WriteAllText((Join-Path $publish 'Launch-WindowActionsPreview.cmd'), ($launcher -replace '\r?\n', "`r`n"), [Text.Encoding]::ASCII)
Copy-Item (Join-Path $root 'WINDOW-ACTIONS-PREVIEW.md') $publish
Write-Output $publish
