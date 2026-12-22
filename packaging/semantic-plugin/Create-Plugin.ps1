param(
    [Parameter(Mandatory)][string]$Pipe,
    [Parameter(Mandatory)][string]$ServerExe,
    [Parameter(Mandatory)][string]$OutputZip
)
$ErrorActionPreference = 'Stop'
if ($Pipe -cnotmatch '^OpsDock\.Semantic\.[0-9a-f]{48}$') { throw 'Use the stable connection pipe supplied by Connect-MCP.ps1.' }
$exe = Get-Item -LiteralPath $ServerExe
if ($exe.Name -ne 'OpsDock.SemanticMcp.exe' -or $exe.PSIsContainer) { throw 'Choose the reviewed SemanticMcp executable from this build.' }
$skill = Get-Item -LiteralPath (Join-Path $PSScriptRoot 'skills/opsdock-control/SKILL.md')
if ($skill.PSIsContainer -or $skill.Length -gt 16384) { throw 'Invalid reviewed control skill.' }
$skillAgent = Get-Item -LiteralPath (Join-Path $PSScriptRoot 'skills/opsdock-control/agents/openai.yaml')
if ($skillAgent.PSIsContainer -or $skillAgent.Length -gt 4096) { throw 'Invalid reviewed skill metadata.' }
$out = [IO.Path]::GetFullPath($OutputZip)
if ([IO.Path]::GetExtension($out) -ne '.zip' -or (Test-Path -LiteralPath $out)) { throw 'Choose a new ZIP path; existing files are not changed.' }
Add-Type -AssemblyName System.IO.Compression.FileSystem
$stream = [IO.File]::Open($out,[IO.FileMode]::CreateNew)
try {
    $zip = [IO.Compression.ZipArchive]::new($stream,[IO.Compression.ZipArchiveMode]::Create,$true)
    try {
        $manifest = @{
            '$schema' = 'https://agent-plugins.org/schemas/1.0.0/plugin.schema.json'
            name = 'opsdock-semantic-local'
            version = '0.3.1'
            description = 'Natural-language operation of a locally armed Windows scope through OpsDock. No automatic app launch.'
            extensions = @{'com.openai' = @{requires_local_executor = $true}}
        }
        $mcp = @{
            '$schema' = 'https://agent-plugins.org/schemas/1.0.0/mcp.schema.json'
            mcpServers = @{'opsdock-semantic' = @{type = 'stdio'; command = '${PLUGIN_ROOT}/server/OpsDock.SemanticMcp.exe'; args = @('--pipe',$Pipe); cwd = '${PLUGIN_ROOT}'}}
        }
        foreach ($item in @(@{name='plugin.json';data=$manifest},@{name='mcp.json';data=$mcp})) {
            $entry = $zip.CreateEntry($item.name)
            $writer = [IO.StreamWriter]::new($entry.Open(),[Text.UTF8Encoding]::new($false))
            try { $writer.Write(($item.data | ConvertTo-Json -Depth 10)) } finally { $writer.Dispose() }
        }
        [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,$exe.FullName,'server/OpsDock.SemanticMcp.exe')
        [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,$skill.FullName,'skills/opsdock-control/SKILL.md')
        [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,$skillAgent.FullName,'skills/opsdock-control/agents/openai.yaml')
    } finally { $zip.Dispose() }
} finally { $stream.Dispose() }
Get-Item -LiteralPath $out
