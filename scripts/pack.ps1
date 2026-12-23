param(
    [string]$OutDir = '',
    [string]$Version = '',
    [switch]$SelfContained,
    [string]$SigningHelperPath = '',
    [switch]$SkipSigning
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
    $OutDir = Join-Path $repoRoot 'dist'
}
$stageDir = Join-Path $OutDir 'stage'
if (Test-Path -LiteralPath $stageDir) { Remove-Item -LiteralPath $stageDir -Recurse -Force }
New-Item -ItemType Directory -Path $stageDir -Force | Out-Null

$pubArgs = @(
    'publish', $proj,
    '-c', 'Release',
    '-r', 'win-x64',
    '-o', $stageDir,
    '/p:PublishSingleFile=true',
    '/p:DebugType=None',
    '/p:DebugSymbols=false',
    "--self-contained=$($SelfContained.IsPresent.ToString().ToLowerInvariant())"
)
& dotnet @pubArgs
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit $LASTEXITCODE" }

Copy-Item -LiteralPath (Join-Path $repoRoot 'README.md') -Destination $stageDir -Force
Copy-Item -LiteralPath (Join-Path $repoRoot 'SKILL.md') -Destination $stageDir -Force

# W4.2 pluggable Authenticode signing hook (reuses cli/scripts/release/signing.ps1 when available)
$signingStatus = 'skipped'
if ($SkipSigning) {
    Write-Output 'signing: skipped (SkipSigning flag)'
} else {
    $helperCandidates = @()
    if (-not [string]::IsNullOrWhiteSpace($SigningHelperPath)) {
        $helperCandidates += $SigningHelperPath
    } else {
        $parentSkills = Split-Path -Parent $repoRoot
        $helperCandidates += (Join-Path $parentSkills 'cli\scripts\release\signing.ps1')
    }
    $resolvedHelper = $helperCandidates | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1

    if ($resolvedHelper) {
        . $resolvedHelper
        $signRes = Sign-CommercialArtifacts -TargetDir $stageDir
        $signingStatus = [string]$signRes.status
        if ($signRes.status -eq 'skipped') {
            Write-Output "signing: skipped ($($signRes.reason))"
        } else {
            Write-Output "signing: $($signRes.status) ($($signRes.count) file(s) via $($signRes.provider))"
        }
    } else {
        $signEnabled = $env:START_SIGN_ENABLED -match '^(1|true|yes)$'
        $signProvider = ($env:START_SIGN_PROVIDER ?? '').Trim()
        if ($signEnabled -or -not [string]::IsNullOrWhiteSpace($signProvider)) {
            throw 'signing failed: signing is configured but cli/scripts/release/signing.ps1 was not found (pass -SigningHelperPath).'
        }
        Write-Output 'signing: skipped (not configured)'
    }
}

$zipPath = Join-Path $OutDir "codyte-cli-$Version-win-x64.zip"
if (Test-Path -LiteralPath $zipPath) { Remove-Item -LiteralPath $zipPath -Force }
Compress-Archive -Path (Join-Path $stageDir '*') -DestinationPath $zipPath -CompressionLevel Optimal

$sha = (Get-FileHash -Path $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
$sizeBytes = (Get-Item -LiteralPath $zipPath).Length

$shaFilePath = "$zipPath.sha256"
$zipLeaf = Split-Path -Leaf $zipPath
Set-Content -Path $shaFilePath -Value "$sha  $zipLeaf" -Encoding utf8NoBOM

$latest = [ordered]@{
    product = 'codyte-cli'
    version = $Version
    sha256  = $sha
    size    = $sizeBytes
    signing = $signingStatus
    url     = 'https://startautomation.com.br/codyte/pacote.zip'
} | ConvertTo-Json -Depth 4
Set-Content -Path (Join-Path $OutDir 'latest.json') -Value $latest -Encoding utf8NoBOM

Write-Output "Packed $zipPath ($sizeBytes bytes, sha256=$sha, shaFile=$shaFilePath, signing=$signingStatus)"
