param(
    [string]$Version = '',
    [string]$OutDir = '',
    [Alias('SourceZip')]
    [string]$ZipPath = '',
    [string]$ExePath = ''
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$proj = Join-Path $repoRoot 'src\Start.Cli\Start.Cli.csproj'
if ([string]::IsNullOrWhiteSpace($Version)) {
    [xml]$projXml = Get-Content -LiteralPath $proj -Raw
    $Version = ([string]$projXml.Project.PropertyGroup.Version | Select-Object -First 1).Trim()
    if ([string]::IsNullOrWhiteSpace($Version)) {
        throw "Failed to resolve <Version> from $proj"
    }
}

if ([string]::IsNullOrWhiteSpace($OutDir)) {
    $OutDir = Join-Path $env:TEMP 'codyte-mcpb'
}
New-Item -ItemType Directory -Path $OutDir -Force | Out-Null

$stageDir = Join-Path $OutDir "stage-$Version"
if (Test-Path -LiteralPath $stageDir) { Remove-Item -LiteralPath $stageDir -Recurse -Force }
$binDir = Join-Path $stageDir 'bin'
New-Item -ItemType Directory -Path $binDir -Force | Out-Null

Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

$destExe = Join-Path $binDir 'codyte.exe'
if (-not [string]::IsNullOrWhiteSpace($ExePath)) {
    if (-not (Test-Path -LiteralPath $ExePath -PathType Leaf)) {
        throw "ExePath not found: $ExePath"
    }
    Copy-Item -LiteralPath $ExePath -Destination $destExe -Force
} else {
    if ([string]::IsNullOrWhiteSpace($ZipPath)) {
        $ZipPath = Join-Path $OutDir "codyte-cli-$Version-win-x64.zip"
        $releaseUrl = "https://github.com/Codyte/codyte-cli/releases/download/v$Version/codyte-cli-$Version-win-x64.zip"
        Write-Output "Downloading release zip: $releaseUrl"
        & curl.exe -fsSL -o $ZipPath $releaseUrl
        if ($LASTEXITCODE -ne 0) { throw "Failed to download $releaseUrl (exit $LASTEXITCODE)" }
    }
    if (-not (Test-Path -LiteralPath $ZipPath -PathType Leaf)) {
        throw "ZipPath not found: $ZipPath"
    }

    $srcArchive = [System.IO.Compression.ZipFile]::OpenRead($ZipPath)
    try {
        $exeEntry = $srcArchive.Entries | Where-Object { $_.FullName -eq 'codyte.exe' } | Select-Object -First 1
        if (-not $exeEntry) { throw "codyte.exe not found inside $ZipPath" }
        [System.IO.Compression.ZipFileExtensions]::ExtractToFile($exeEntry, $destExe, $true)
    } finally {
        $srcArchive.Dispose()
    }
}

foreach ($doc in @('LICENSE', 'README.md', 'SKILL.md')) {
    $src = Join-Path $repoRoot $doc
    if (-not (Test-Path -LiteralPath $src -PathType Leaf)) { throw "Required file missing: $src" }
    Copy-Item -LiteralPath $src -Destination (Join-Path $stageDir $doc) -Force
}

$manifest = [ordered]@{
    manifest_version = '0.3'
    name             = 'codyte-cli'
    display_name     = 'Codyte CLI Hub'
    version          = $Version
    description      = 'MIT stdio MCP gateway & CLI hub for 9 industrial engineering CLIs and Proj-CLI.'
    author           = [ordered]@{
        name = 'START Automacao'
        url  = 'https://startautomation.com.br'
    }
    repository       = [ordered]@{
        type = 'git'
        url  = 'https://github.com/Codyte/codyte-cli'
    }
    homepage         = 'https://startautomation.com.br/codyte/'
    documentation    = 'https://github.com/Codyte/codyte-cli#readme'
    license          = 'MIT'
    compatibility    = [ordered]@{
        platforms = @('win32')
    }
    server           = [ordered]@{
        type        = 'binary'
        entry_point = 'bin/codyte.exe'
        mcp_config  = [ordered]@{
            command = '${__dirname}/bin/codyte.exe'
            args    = @('mcp')
        }
    }
    tools            = @(
        [ordered]@{
            name        = 'cli_detect'
            description = 'Detect installed engineering suites, START CLIs, license status, and AI agent hosts.'
        },
        [ordered]@{
            name        = 'cli_run'
            description = 'Execute a verb on any installed START engineering CLI with automatic warm daemon routing and host-aware output budgeting.'
        },
        [ordered]@{
            name        = 'cli_batch'
            description = 'Run multiple CLI commands in parallel across one or more engineering CLIs in a single MCP round-trip with proportional token budgeting.'
        },
        [ordered]@{
            name        = 'cli_daemon'
            description = 'Manage warm named-pipe daemons (start, stop, status) for sub-50ms engineering CLI execution.'
        }
    )
    _meta            = [ordered]@{
        'io.modelcontextprotocol.registry' = [ordered]@{
            mcpName = 'io.github.Codyte/codyte-cli'
        }
    }
}

$manifestJson = $manifest | ConvertTo-Json -Depth 6
$manifestPath = Join-Path $stageDir 'manifest.json'
Set-Content -Path $manifestPath -Value $manifestJson -Encoding utf8NoBOM

$mcpbPath = Join-Path $OutDir "codyte-mcp-$Version-win-x64.mcpb"
if (Test-Path -LiteralPath $mcpbPath) { Remove-Item -LiteralPath $mcpbPath -Force }

$outArchive = [System.IO.Compression.ZipFile]::Open($mcpbPath, [System.IO.Compression.ZipArchiveMode]::Create)
try {
    $entries = @(
        @{ src = (Join-Path $binDir 'codyte.exe'); name = 'bin/codyte.exe' },
        @{ src = $manifestPath; name = 'manifest.json' },
        @{ src = (Join-Path $stageDir 'LICENSE'); name = 'LICENSE' },
        @{ src = (Join-Path $stageDir 'README.md'); name = 'README.md' },
        @{ src = (Join-Path $stageDir 'SKILL.md'); name = 'SKILL.md' }
    )
    foreach ($item in $entries) {
        [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($outArchive, $item.src, $item.name, [System.IO.Compression.CompressionLevel]::Optimal) | Out-Null
    }
} finally {
    $outArchive.Dispose()
}

$sha256 = (Get-FileHash -Path $mcpbPath -Algorithm SHA256).Hash.ToLowerInvariant()
$sizeBytes = (Get-Item -LiteralPath $mcpbPath).Length
Set-Content -Path "$mcpbPath.sha256" -Value "$sha256  $(Split-Path -Leaf $mcpbPath)" -Encoding utf8NoBOM

Write-Output "MCPB_PATH=$mcpbPath"
Write-Output "MCPB_SIZE=$sizeBytes"
Write-Output "MCPB_SHA256=$sha256"
