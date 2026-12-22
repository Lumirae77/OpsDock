[CmdletBinding()]
param(
    [ValidateSet('measure', 'framework-dependent', 'self-contained')]
    [string]$Mode = 'measure',
    [string]$Runtime = 'win-x64',
    [switch]$LegacyPreview,
    [ValidatePattern('^[0-9A-Fa-f]{64}$')][string]$BridgeInventorySha256
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$project = Join-Path $repoRoot 'src\OpsDock.App\OpsDock.App.csproj'
$artifactRoot = Join-Path $repoRoot 'artifacts\publish'
$localDotnetRoot = Join-Path (Split-Path -Parent $repoRoot) '.dotnet'
$localDotnet = Join-Path $localDotnetRoot 'dotnet.exe'
if (Test-Path $localDotnet) {
    $env:DOTNET_ROOT = $localDotnetRoot
    $env:PATH = "$localDotnetRoot;$env:PATH"
    $dotnetCommand = $localDotnet
}
else {
    $dotnetCommand = (Get-Command dotnet -ErrorAction Stop).Source
}

if (-not (Test-Path $project)) { throw "OpsDock project not found: $project" }

function Invoke-OpsDockPublish {
    param([Parameter(Mandatory)][string]$Profile, [Parameter(Mandatory)][bool]$SelfContained)
    $output = Join-Path $artifactRoot $Profile
    New-Item -ItemType Directory -Force $output | Out-Null
    Write-Host "Publishing $Profile to $output"
    $compression = if ($SelfContained) { 'true' } else { 'false' }
    $appArgs = @("-p:OpsDockConsumer=$((-not $LegacyPreview).ToString().ToLowerInvariant())")
    if ($BridgeInventorySha256) { $appArgs += "-p:OpsDockBridgeInventorySha256=$BridgeInventorySha256" }
    & $dotnetCommand publish $project --configuration Release --runtime $Runtime --self-contained $SelfContained --output $output -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true "-p:EnableCompressionInSingleFile=$compression" -p:PublishTrimmed=false -p:DebugType=None -p:DebugSymbols=false @appArgs
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed for profile '$Profile' (exit $LASTEXITCODE)." }
    $receiverProject = Join-Path $repoRoot 'modules\ScreenView\Receiver\Receiver.csproj'
    $receiverOutput = Join-Path $output 'Receiver'
    & $dotnetCommand publish $receiverProject --configuration Release --runtime $Runtime --self-contained $SelfContained --output $receiverOutput -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true "-p:EnableCompressionInSingleFile=$compression" -p:PublishTrimmed=false -p:DebugType=None -p:DebugSymbols=false
    if ($LASTEXITCODE -ne 0 -or !(Test-Path -LiteralPath (Join-Path $receiverOutput 'OpsDock.ScreenReceiver.exe') -PathType Leaf)) {
        throw "Screen receiver was not published for '$Profile'."
    }
    $semanticProject = Join-Path $repoRoot 'modules\WindowActions\SemanticMcp\SemanticMcp.csproj'
    $semanticOutput = Join-Path $output 'SemanticMcp'
    & $dotnetCommand publish $semanticProject --configuration Release --runtime $Runtime --self-contained $SelfContained --output $semanticOutput -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true "-p:EnableCompressionInSingleFile=$compression" -p:PublishTrimmed=false -p:DebugType=None -p:DebugSymbols=false
    if ($LASTEXITCODE -ne 0 -or !(Test-Path -LiteralPath (Join-Path $semanticOutput 'OpsDock.SemanticMcp.exe') -PathType Leaf)) {
        throw "Local MCP executable was not published for '$Profile'."
    }
    $files = Get-ChildItem $output -File -Recurse
    $bytes = ($files | Measure-Object -Property Length -Sum).Sum
    [pscustomobject]@{ Profile=$Profile; Output=$output; FileCount=$files.Count; SizeBytes=[long]$bytes; SizeMiB=[math]::Round($bytes / 1MB, 1); SelfContained=$SelfContained }
}

$results = @()
switch ($Mode) {
    'framework-dependent' { $results += Invoke-OpsDockPublish -Profile 'framework-dependent' -SelfContained:$false }
    'self-contained' { $results += Invoke-OpsDockPublish -Profile 'self-contained' -SelfContained:$true }
    'measure' {
        $results += Invoke-OpsDockPublish -Profile 'framework-dependent' -SelfContained:$false
        $results += Invoke-OpsDockPublish -Profile 'self-contained' -SelfContained:$true
    }
}
$results | Format-Table Profile, FileCount, SizeMiB, SelfContained, Output -AutoSize
if ($Mode -eq 'measure') {
    Write-Host 'For a broad Windows audience, prefer the self-contained build; it does not require a separately installed .NET Desktop Runtime.'
    Write-Host 'The framework-dependent build is smaller but requires the matching .NET 10 Desktop Runtime.'
}
