[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$PayloadPath,
    [Parameter(Mandatory)][ValidatePattern('^[0-9A-Fa-f]{64}$')][string]$ExpectedAppSha256,
    [Parameter(Mandatory)][ValidatePattern('^[0-9A-Fa-f]{64}$')][string]$ExpectedBridgeInventorySha256,
    [ValidatePattern('^[0-9A-Fa-f]{64}$')][string]$ExpectedSemanticMcpSha256,
    [string]$InnoCompilerPath,
    [string]$OutputDirectory = (Join-Path (Split-Path -Parent $PSScriptRoot) 'artifacts\installer'),
    [switch]$VerifyOnly
)

$ErrorActionPreference = 'Stop'
if (-not (Test-Path -LiteralPath $PayloadPath -PathType Container)) { throw 'Payload directory not found.' }
$payload = (Resolve-Path -LiteralPath $PayloadPath).ProviderPath.TrimEnd('\')
foreach ($rel in @('OpsDock.App.exe','Receiver\OpsDock.ScreenReceiver.exe','ScreenBridge\bundle-inventory.json','ScreenBridge\opsdock-frame-companion.mjs','ScreenBridge\opsdock-screen-agent.mjs','ScreenBridge\LICENSE')) {
    if (-not (Test-Path -LiteralPath (Join-Path $payload $rel) -PathType Leaf)) { throw "Payload file missing: $rel" }
}
foreach ($rel in @('Assets','ScreenBridge\dist','ScreenBridge\node_modules')) {
    if (-not (Test-Path -LiteralPath (Join-Path $payload $rel) -PathType Container)) { throw "Payload directory missing: $rel" }
}
$allowedRoot = @('OpsDock.App.exe','Assets','Receiver','ScreenBridge','SemanticMcp')
$unexpected = @(Get-ChildItem -LiteralPath $payload -Force | Where-Object Name -NotIn $allowedRoot)
if ($unexpected.Count) { throw 'Unexpected files in the root of the payload.' }
$unsafe = @(Get-ChildItem -LiteralPath $payload -Force -Recurse | Where-Object { ($_.Attributes -band [IO.FileAttributes]::ReparsePoint) -or $_.Name -match '^(\.env(\..+)?|\.desktop-commander-device)$|\.(pfx|pem|db|log|jsonl)$' })
if ($unsafe.Count) { throw 'Payload contains a link, log, local state or key file.' }

$appSha = (Get-FileHash -LiteralPath (Join-Path $payload 'OpsDock.App.exe') -Algorithm SHA256).Hash
$bridgeSha = (Get-FileHash -LiteralPath (Join-Path $payload 'ScreenBridge\bundle-inventory.json') -Algorithm SHA256).Hash
if ($appSha -ne $ExpectedAppSha256) { throw 'App SHA-256 does not match the reviewed build.' }
if ($bridgeSha -ne $ExpectedBridgeInventorySha256) { throw 'Bridge inventory SHA-256 does not match the reviewed build.' }
$semanticPath = Join-Path $payload 'SemanticMcp'
if ((Test-Path -LiteralPath $semanticPath) -or $ExpectedSemanticMcpSha256) {
    $semanticExe = Join-Path $semanticPath 'OpsDock.SemanticMcp.exe'
    if (!$ExpectedSemanticMcpSha256 -or !(Test-Path -LiteralPath $semanticExe -PathType Leaf)) {
        throw 'A pointer-free payload requires a reviewed semantic MCP executable and SHA-256.'
    }
    if ((Get-FileHash -LiteralPath $semanticExe -Algorithm SHA256).Hash -ne $ExpectedSemanticMcpSha256) {
        throw 'Semantic MCP SHA-256 does not match the reviewed build.'
    }
}
if ($VerifyOnly) { Write-Output 'Payload layout and expected fingerprints verified.'; return }

if (-not $InnoCompilerPath) {
    $compiler = Get-Command ISCC.exe -ErrorAction SilentlyContinue
    if ($compiler) { $InnoCompilerPath = $compiler.Source }
}
if (-not $InnoCompilerPath -or -not (Test-Path -LiteralPath $InnoCompilerPath -PathType Leaf)) {
    throw 'Pass -InnoCompilerPath to ISCC.exe.'
}
$output = [IO.Path]::GetFullPath($OutputDirectory)
if ($output.Equals($payload, [StringComparison]::OrdinalIgnoreCase) -or
    $output.StartsWith(($payload + '\'), [StringComparison]::OrdinalIgnoreCase)) {
    throw 'Installer output must not be within the payload.'
}

$root = Split-Path -Parent $PSScriptRoot
$icon = Join-Path $root 'assets\brand\OpsDock.Taskbar.ico'
foreach ($p in @($payload,$output,$icon)) {
    if ($p -match '["{}\r\n]') { throw 'An installer path contains unsupported characters.' }
}
$setup = Join-Path $output 'OpsDock-Setup.exe'
$checksums = Join-Path $output 'SHA256SUMS.txt'
if ((Test-Path -LiteralPath $setup) -or (Test-Path -LiteralPath $checksums)) { throw 'Use an empty output directory; existing artifacts will not be overwritten.' }
[IO.Directory]::CreateDirectory($output) | Out-Null
$template = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'OpsDock-Consumer-QA.iss'))
if (!$template.Contains('..\consumer-payload\*') -or !$template.Contains('..\assets\brand\OpsDock.Taskbar.ico')) { throw 'Unexpected Inno Setup template.' }
$spec = Join-Path $output 'OpsDock-Consumer.iss'
if (Test-Path -LiteralPath $spec) { throw 'The output directory already contains an installer specification.' }
$template = $template.Replace('..\consumer-payload\*', ($payload + '\*')).Replace('..\assets\brand\OpsDock.Taskbar.ico', $icon)
[IO.File]::WriteAllText($spec, $template, [Text.UTF8Encoding]::new($true))
& $InnoCompilerPath ('/O' + $output) $spec
if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $setup -PathType Leaf)) { throw 'Inno Setup did not create an installer.' }
$sha = (Get-FileHash -LiteralPath $setup -Algorithm SHA256).Hash.ToLowerInvariant()
[IO.File]::WriteAllText($checksums, ($sha + '  OpsDock-Setup.exe' + [Environment]::NewLine), [Text.UTF8Encoding]::new($false))
Get-Item -LiteralPath $setup,$checksums
