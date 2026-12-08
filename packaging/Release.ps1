[CmdletBinding()]
param(
    [string]$InnoCompilerPath
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$publishScript = Join-Path $PSScriptRoot 'Publish.ps1'
$installerScript = Join-Path $PSScriptRoot 'OpsDock.iss'
$publishExe = Join-Path $repoRoot 'artifacts\publish\self-contained\OpsDock.App.exe'
$installerOutput = Join-Path $repoRoot 'artifacts\installer\OpsDock-Setup-2.0.1-x64.exe'
$releaseRoot = Join-Path $repoRoot 'artifacts\release'
$version = '2.0.1'

if ([string]::IsNullOrWhiteSpace($InnoCompilerPath)) {
    if ($env:INNO_SETUP_COMPILER -and (Test-Path $env:INNO_SETUP_COMPILER)) {
        $InnoCompilerPath = $env:INNO_SETUP_COMPILER
    }
    else {
        $command = Get-Command ISCC.exe -ErrorAction SilentlyContinue
        if ($command) {
            $InnoCompilerPath = $command.Source
        }
        else {
            $candidates = @(
                (Join-Path $env:ProgramFiles 'Inno Setup 6\ISCC.exe'),
                (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe')
            ) | Where-Object { $_ -and (Test-Path $_) }
            if ($candidates.Count -gt 0) { $InnoCompilerPath = $candidates[0] }
        }
    }
}

if (-not $InnoCompilerPath -or -not (Test-Path $InnoCompilerPath)) {
    throw 'ISCC.exe was not found. Pass -InnoCompilerPath or set INNO_SETUP_COMPILER.'
}

Write-Host '0/4 Generating the multi-resolution application icon...'
& (Join-Path $repoRoot 'BuildOpsDockIcon.ps1')

Write-Host '1/4 Publishing self-contained application...'
& $publishScript -Mode self-contained
if ($LASTEXITCODE -ne 0) { throw "Publish failed with exit code $LASTEXITCODE." }
if (-not (Test-Path $publishExe)) { throw 'Self-contained executable was not created.' }

Write-Host '2/4 Compiling Windows installer...'
if (Test-Path $installerOutput) { Remove-Item -LiteralPath $installerOutput -Force }
& $InnoCompilerPath $installerScript
if ($LASTEXITCODE -ne 0) { throw "Inno Setup compilation failed with exit code $LASTEXITCODE." }
if (-not (Test-Path $installerOutput)) { throw 'Installer executable was not created.' }

Write-Host '3/4 Creating portable and source archives...'
New-Item -ItemType Directory -Force $releaseRoot | Out-Null
foreach ($artifact in @(
    (Join-Path $releaseRoot "OpsDock-Setup-$version-x64.exe"),
    (Join-Path $releaseRoot "OpsDock-$version-win-x64.zip"),
    (Join-Path $releaseRoot "OpsDock-$version-source.zip")
)) {
    if (Test-Path $artifact) { Remove-Item -LiteralPath $artifact -Force }
}

$stagingRoot = Join-Path $env:TEMP ('OpsDock-release-' + [guid]::NewGuid().ToString('N'))
$portableRoot = Join-Path $stagingRoot "OpsDock-$version-win-x64"
$sourceRoot = Join-Path $stagingRoot "OpsDock-$version-source"
New-Item -ItemType Directory -Force $portableRoot, $sourceRoot | Out-Null

try {
    Copy-Item -LiteralPath $publishExe -Destination $portableRoot
    $receiverRoot = Join-Path (Split-Path -Parent $publishExe) 'Receiver'
    $receiverExe = Join-Path $receiverRoot 'OpsDock.ScreenReceiver.exe'
    if (!(Test-Path -LiteralPath $receiverExe -PathType Leaf)) { throw 'Screen receiver executable is missing.' }
    Copy-Item -LiteralPath $receiverRoot -Destination (Join-Path $portableRoot 'Receiver') -Recurse
    Copy-Item -LiteralPath (Join-Path $repoRoot 'OpsDock.ico') -Destination $portableRoot
    Copy-Item -LiteralPath (Join-Path $repoRoot 'README.md') -Destination $portableRoot
    Copy-Item -LiteralPath (Join-Path $repoRoot 'docs') -Destination (Join-Path $portableRoot 'docs') -Recurse

    $rootFiles = @(
        '.gitignore',
        'Directory.Build.props', 'WINDOW-ACTIONS-PREVIEW.md', 'Launch-WindowActionsPreview.cmd',
        'global.json',
        'OpsDock.sln',
        'README.md',
        'OpsDock.ico',
        'OpsDock.png',
        'BuildOpsDockIcon.ps1',
        'OpsDock.ps1',
        'OpsDock-Extras.ps1',
        'StartOpsDock.vbs',
        'Start-DesktopCommander-Agent.cmd'
    )
    foreach ($file in $rootFiles) {
        $source = Join-Path $repoRoot $file
        if (Test-Path $source -PathType Leaf) {
            Copy-Item -LiteralPath $source -Destination $sourceRoot
        }
    }

    $excludedDirectories = @('.git', '.vs', 'bin', 'obj', 'artifacts', 'backups', '.superpowers', 'node_modules', '.venv')
    $excludedFiles = @(
        'Settings.json',
        'UsageSnapshot.json',
        'UsageHistory.json',
        'StartupDisabledBackup.json',
        'tool-history.jsonl',
        'config.json'
    )
    $excludedExtensions = @('.log', '.bak', '.tmp', '.db', '.sqlite', '.suo', '.user')

    function Copy-FilteredTree {
        param([string]$Source, [string]$Destination)
        New-Item -ItemType Directory -Force $Destination | Out-Null
        foreach ($item in Get-ChildItem -LiteralPath $Source -Force) {
            if ($item.PSIsContainer) {
                if ($excludedDirectories -contains $item.Name) { continue }
                Copy-FilteredTree -Source $item.FullName -Destination (Join-Path $Destination $item.Name)
                continue
            }
            if ($excludedFiles -contains $item.Name) { continue }
            if ($excludedExtensions -contains $item.Extension.ToLowerInvariant()) { continue }
            Copy-Item -LiteralPath $item.FullName -Destination $Destination
        }
    }

    foreach ($directory in @('src', 'tests', 'docs', 'packaging', 'WindowActions', 'VoiceActions', 'WindowsShell', 'ScreenView')) {
        Copy-FilteredTree -Source (Join-Path $repoRoot $directory) -Destination (Join-Path $sourceRoot $directory)
    }

    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $portableZip = Join-Path $releaseRoot "OpsDock-$version-win-x64.zip"
    $sourceZip = Join-Path $releaseRoot "OpsDock-$version-source.zip"
    [System.IO.Compression.ZipFile]::CreateFromDirectory(
        $portableRoot, $portableZip, [System.IO.Compression.CompressionLevel]::Optimal, $true)
    [System.IO.Compression.ZipFile]::CreateFromDirectory(
        $sourceRoot, $sourceZip, [System.IO.Compression.CompressionLevel]::Optimal, $true)

    $releaseInstaller = Join-Path $releaseRoot "OpsDock-Setup-$version-x64.exe"
    Copy-Item -LiteralPath $installerOutput -Destination $releaseInstaller

    $sumPath = Join-Path $releaseRoot 'SHA256SUMS.txt'
    $existingSums = @()
    if (Test-Path $sumPath) {
        $existingSums = @(Get-Content -LiteralPath $sumPath | Where-Object { $_ -notlike "*$version*" })
    }
    $hashLines = @(
        "SHA256  OpsDock-Setup-$version-x64.exe  $((Get-FileHash $releaseInstaller -Algorithm SHA256).Hash)",
        "SHA256  OpsDock-$version-win-x64.zip  $((Get-FileHash $portableZip -Algorithm SHA256).Hash)",
        "SHA256  OpsDock-$version-source.zip  $((Get-FileHash $sourceZip -Algorithm SHA256).Hash)"
    )
    Set-Content -LiteralPath $sumPath -Value @($existingSums + $hashLines) -Encoding ASCII

    Write-Host '4/4 Release artifacts:'
    Get-ChildItem -LiteralPath $releaseRoot -File |
        Select-Object Name, Length, @{Name='SizeMiB';Expression={[math]::Round($_.Length / 1MB, 1)}} |
        Format-Table -AutoSize
}
finally {
    if (Test-Path $stagingRoot) {
        Remove-Item -LiteralPath $stagingRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
}
