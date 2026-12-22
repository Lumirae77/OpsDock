param(
    [string]$ProfileRoot,
    [string]$ServerExe,
    [string]$PluginZip
)
$ErrorActionPreference = 'Stop'
if ([string]::IsNullOrWhiteSpace($ProfileRoot)) {
    $ProfileRoot = if (-not [string]::IsNullOrWhiteSpace($env:OPSDOCK_DATA_HOME)) { $env:OPSDOCK_DATA_HOME } else {
        Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'OpsDockV2-ScreenView'
    }
}
if ([string]::IsNullOrWhiteSpace($ServerExe)) {
    $ServerExe = Join-Path $PSScriptRoot 'SemanticMcp\OpsDock.SemanticMcp.exe'
}
$exe = Get-Item -LiteralPath $ServerExe
if ($exe.Name -ne 'OpsDock.SemanticMcp.exe' -or $exe.PSIsContainer) { throw 'Choose OpsDock.SemanticMcp.exe from this app package.' }
$profileRootFull = [IO.Path]::GetFullPath($ProfileRoot)
$config = Join-Path (Join-Path $profileRootFull 'data') 'semantic-connection.json'
$pipe = & $exe.FullName '--setup' $config
if ($LASTEXITCODE -ne 0 -or $pipe -isnot [string] -or $pipe -cnotmatch '^OpsDock\.Semantic\.[0-9a-f]{48}$') {
    throw 'Connection setup failed. Existing config was not replaced. Check the selected profile and permissions.'
}
# Print one copyable PowerShell command; do not edit the user's Codex config.
$quotedExe = "'" + $exe.FullName.Replace("'","''") + "'"
$quotedConfig = "'" + $config.Replace("'","''") + "'"
Write-Output ("codex mcp add opsdock-semantic -- " + $quotedExe + " --config " + $quotedConfig)
if (-not [string]::IsNullOrWhiteSpace($PluginZip)) {
    & (Join-Path $PSScriptRoot 'Create-Plugin.ps1') -Pipe $pipe -ServerExe $exe.FullName -OutputZip $PluginZip | Out-Null
}
