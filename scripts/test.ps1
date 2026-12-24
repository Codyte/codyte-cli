param(
    [string]$Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$testProj = Join-Path $repoRoot 'tests\Start.Cli.Tests\Start.Cli.Tests.csproj'

Write-Output "=== 1 Start.Cli.Tests ($Configuration) ==="
& dotnet run --project $testProj -c $Configuration
if ($LASTEXITCODE -ne 0) {
    Write-Error "Start.Cli.Tests failed with exit $LASTEXITCODE"
    exit $LASTEXITCODE
}

Write-Output '=== 2 docs-scrub-check (shipped docs/distribution) ==='
$parentSkills = Split-Path -Parent $repoRoot
$scrubScript = Join-Path $parentSkills 'cli\dev\scripts\docs-scrub-check.py'
if ((Test-Path -LiteralPath $scrubScript -PathType Leaf) -and (Get-Command python -ErrorAction SilentlyContinue)) {
    $shippedFiles = @(
        (Join-Path $repoRoot 'README.md'),
        (Join-Path $repoRoot 'SKILL.md'),
        (Join-Path $repoRoot 'LICENSE'),
        (Join-Path $repoRoot 'server.json')
    ) | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf }
    & python -I $scrubScript @shippedFiles
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    & python -I $scrubScript --stage (Join-Path $repoRoot 'docs\distribution')
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
} else {
    Write-Output 'docs-scrub-check.py not found in parent workspace; running standalone privacy scan only.'
}

Write-Output '=== 3 repo privacy/secret scan ==='
$files = & git -C $repoRoot ls-files
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
$patterns = @(
    'C:\\Users\\(?!<)[A-Za-z0-9._-]+',
    '/Users/(?!<)[A-Za-z0-9._-]+',
    'BEGIN (RSA |EC |OPENSSH )?PRIVATE KEY',
    'AKIA[0-9A-Z]{16}',
    'ghp_[A-Za-z0-9]{30,}',
    'sk-[A-Za-z0-9]{32,}'
)
$hits = @()
foreach ($rel in $files) {
    if ($rel -eq '.github/workflows/ci.yml' -or $rel -eq 'scripts/test.ps1') { continue }
    $full = Join-Path $repoRoot $rel
    if (-not (Test-Path -LiteralPath $full -PathType Leaf)) { continue }
    $content = Get-Content -LiteralPath $full -Raw -ErrorAction SilentlyContinue
    if ([string]::IsNullOrEmpty($content)) { continue }
    foreach ($p in $patterns) {
        if ($content -match $p) {
            $hits += "${rel}: matched $p"
        }
    }
}
if ($hits.Count -gt 0) {
    $hits | ForEach-Object { Write-Error $_ }
    exit 1
}
Write-Output "Privacy/secret scan clean ($($files.Count) tracked files)."
