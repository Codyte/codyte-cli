# Clean Sandbox E2E Verification for Codyte CLI v0.1.0
$ErrorActionPreference = 'Stop'
$hubRepo = Split-Path -Parent $PSScriptRoot
$projRepo = Join-Path (Split-Path -Parent $hubRepo) 'proj'

$hubZip  = Join-Path $hubRepo  'dist\codyte-cli-0.1.0-win-x64.zip'
$projZip = Join-Path $projRepo 'dist\proj-cli-0.1.0-win-x64.zip'
if (-not (Test-Path -LiteralPath $hubZip))  { throw "Missing $hubZip (run pack.ps1 first)" }
if (-not (Test-Path -LiteralPath $projZip)) { throw "Missing $projZip (run proj/scripts/pack-standalone.ps1 first)" }

$hubSha  = (Get-FileHash -Path $hubZip  -Algorithm SHA256).Hash.ToLowerInvariant()
$projSha = (Get-FileHash -Path $projZip -Algorithm SHA256).Hash.ToLowerInvariant()

$sandbox = Join-Path $env:TEMP ("codyte-e2e-" + [Guid]::NewGuid().ToString('N').Substring(0, 8))
$webRoot = Join-Path $sandbox 'www'
$installRoot = Join-Path $sandbox 'START-CLI'
$binDir = Join-Path $sandbox 'bin'
$skillsSrc = Join-Path $sandbox 'skills-src'

New-Item -ItemType Directory -Force -Path `
    (Join-Path $webRoot 'codyte'), `
    (Join-Path $webRoot 'proj-cli'), `
    $installRoot, $binDir, `
    (Join-Path $skillsSrc 'onecall'), `
    (Join-Path $skillsSrc 'navindex'), `
    (Join-Path $skillsSrc 'handoff') | Out-Null

Copy-Item -LiteralPath $hubZip  -Destination (Join-Path $webRoot 'codyte\pacote.zip') -Force
Copy-Item -LiteralPath $projZip -Destination (Join-Path $webRoot 'proj-cli\pacote.zip') -Force
Set-Content -Path (Join-Path $skillsSrc 'onecall\SKILL.md') -Value '# onecall' -Encoding utf8NoBOM
Set-Content -Path (Join-Path $skillsSrc 'navindex\SKILL.md') -Value '# navindex' -Encoding utf8NoBOM
Set-Content -Path (Join-Path $skillsSrc 'handoff\SKILL.md') -Value '# handoff' -Encoding utf8NoBOM

$tcp = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Loopback, 0)
$tcp.Start()
$port = $tcp.LocalEndpoint.Port
$tcp.Stop()
$baseUrl = "http://127.0.0.1:$port"

Set-Content -Path (Join-Path $webRoot 'codyte\latest.json') -Value (@{
    product = 'codyte-cli'; version = '0.1.0'; sha256 = $hubSha; zipUrl = "$baseUrl/codyte/pacote.zip"
} | ConvertTo-Json) -Encoding utf8NoBOM

Set-Content -Path (Join-Path $webRoot 'proj-cli\latest.json') -Value (@{
    product = 'proj-cli'; version = '0.1.0'; sha256 = $projSha; zipUrl = "$baseUrl/proj-cli/pacote.zip"
} | ConvertTo-Json) -Encoding utf8NoBOM

$server = Start-Process -FilePath 'python' -ArgumentList @('-m', 'http.server', "$port", '--bind', '127.0.0.1', '--directory', $webRoot) -PassThru -WindowStyle Hidden
try {
    Start-Sleep -Milliseconds 600

    function Assert-Step([string]$Name, [scriptblock]$Action) {
        $out = (& $Action 2>&1) -join "`n"
        if ($LASTEXITCODE -ne 0) { throw "Step '$Name' failed (exit $LASTEXITCODE): $out" }
        $bytes = [System.Text.Encoding]::UTF8.GetByteCount($out)
        if ($bytes -gt 9500) { throw "Step '$Name' exceeded 9500 B cap ($bytes B)" }
        Write-Output "PASS $Name ($bytes B)"
    }

    & pwsh -NoProfile -File (Join-Path $hubRepo 'scripts\install.ps1') `
        -SiteBaseUrl $baseUrl -InstallRoot $installRoot -BinDir $binDir -SkipPathUpdate | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "install.ps1 failed" }
    $codyteCmd = Join-Path $binDir 'codyte.cmd'
    if (-not (Test-Path -LiteralPath $codyteCmd)) { throw "codyte.cmd shim missing" }
    Write-Output "PASS install.ps1 (SHA-256 verified, zero UAC)"

    $env:START_HUB_SITE_URL = $baseUrl
    $env:START_HUB_INSTALL_ROOT = $installRoot
    $env:START_HUB_BIN_DIR = $binDir
    $env:START_HUB_SKILLS_SOURCE = $skillsSrc
    $env:START_CLI_OUTPUT_LIMIT = '9500'

    Assert-Step 'codyte detect'               { & $codyteCmd detect }
    Assert-Step 'codyte skills info (ROI)'    { & $codyteCmd skills info }
    Assert-Step 'codyte skills install'       { & $codyteCmd skills install --apply }
    Assert-Step 'codyte install proj --apply' { & $codyteCmd install proj --apply }
    Assert-Step 'codyte proj help --json'     { & $codyteCmd proj help --json }
    Assert-Step 'codyte doctor'               { & $codyteCmd doctor }

    Write-Output "E2E SANDBOX: ALL 7 STEPS PASSED (<= 9.5 KB, 0 UAC)"
} finally {
    if ($server -and -not $server.HasExited) { Stop-Process -Id $server.Id -Force -ErrorAction SilentlyContinue }
    Remove-Item -LiteralPath $sandbox -Recurse -Force -ErrorAction SilentlyContinue
    Remove-Item Env:START_HUB_SITE_URL, Env:START_HUB_INSTALL_ROOT, Env:START_HUB_BIN_DIR, Env:START_HUB_SKILLS_SOURCE, Env:START_CLI_OUTPUT_LIMIT -ErrorAction SilentlyContinue
}
