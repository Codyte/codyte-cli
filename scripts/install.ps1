# Codyte CLI Hub (by START Automacao) -- Zero-UAC User-Space Installer (Windows PowerShell 5.1+ ASCII clean)
# Usage: irm https://startautomation.com.br/install.ps1 | iex
param(
    [string]$SiteBaseUrl = 'https://startautomation.com.br',
    [string]$InstallRoot = '',
    [string]$BinDir = '',
    [switch]$SkipPathUpdate
)

$ErrorActionPreference = 'Stop'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

$base = $SiteBaseUrl.TrimEnd('/')
if ([string]::IsNullOrWhiteSpace($InstallRoot)) {
    $InstallRoot = Join-Path $env:LOCALAPPDATA 'START-CLI'
}
if ([string]::IsNullOrWhiteSpace($BinDir)) {
    $BinDir = Join-Path $env:USERPROFILE '.local\bin'
}

$hubDir = Join-Path $InstallRoot 'codyte-cli'
$latestUrl = "$base/codyte/latest.json"
$pkgUrl = "$base/codyte/pacote.zip"

Write-Host '[Codyte] Fetching latest.json...'
$latest = Invoke-RestMethod -Uri $latestUrl -UseBasicParsing
if (-not $latest.sha256) {
    throw "latest.json at $latestUrl is missing required sha256 field."
}
if ($latest.zipUrl) {
    $pkgUrl = [string]$latest.zipUrl
} elseif ($latest.url) {
    $pkgUrl = [string]$latest.url
}

$tmpZip = Join-Path $env:TEMP ("codyte-cli-" + [Guid]::NewGuid().ToString('N').Substring(0, 8) + '.zip')
try {
    Write-Host "[Codyte] Downloading $pkgUrl..."
    Invoke-WebRequest -Uri $pkgUrl -OutFile $tmpZip -UseBasicParsing

    $actualHash = (Get-FileHash -Path $tmpZip -Algorithm SHA256).Hash.ToLowerInvariant()
    $expectedHash = ([string]$latest.sha256).Trim().ToLowerInvariant()
    if ($actualHash -ne $expectedHash) {
        throw "SHA-256 mismatch! Expected $expectedHash, got $actualHash."
    }

    if (-not (Test-Path -LiteralPath $hubDir)) {
        New-Item -ItemType Directory -Path $hubDir -Force | Out-Null
    }
    Expand-Archive -Path $tmpZip -DestinationPath $hubDir -Force

    if (-not (Test-Path -LiteralPath $BinDir)) {
        New-Item -ItemType Directory -Path $BinDir -Force | Out-Null
    }

    $exePath = Join-Path $hubDir 'codyte.exe'
    $shimPath = Join-Path $BinDir 'codyte.cmd'
    if (Test-Path -LiteralPath $exePath) {
        Set-Content -Path $shimPath -Value ("@echo off`r`n`"$exePath`" %*`r`n") -Encoding Ascii
    } else {
        $dllPath = Join-Path $hubDir 'codyte.dll'
        if (-not (Test-Path -LiteralPath $dllPath)) {
            throw "Installed archive missing codyte.exe and codyte.dll in $hubDir."
        }
        Set-Content -Path $shimPath -Value ("@echo off`r`ndotnet `"$dllPath`" %*`r`n") -Encoding Ascii
    }

    if (-not $SkipPathUpdate) {
        $userPath = [Environment]::GetEnvironmentVariable('Path', 'User')
        if ([string]::IsNullOrWhiteSpace($userPath)) {
            [Environment]::SetEnvironmentVariable('Path', $BinDir, 'User')
        } else {
            $parts = $userPath -split ';' | ForEach-Object { $_.Trim().TrimEnd('\') }
            if ($parts -notcontains $BinDir.TrimEnd('\')) {
                [Environment]::SetEnvironmentVariable('Path', ($userPath.TrimEnd(';') + ';' + $BinDir), 'User')
            }
        }
        if (($env:Path -split ';' | ForEach-Object { $_.Trim().TrimEnd('\') }) -notcontains $BinDir.TrimEnd('\')) {
            $env:Path = $BinDir + ';' + $env:Path
        }
    }

    Write-Host "[Codyte] Installed Codyte CLI v$($latest.version) to $hubDir (zero UAC)."
    Write-Host '[Codyte] Next steps:'
    Write-Host '  codyte detect'
    Write-Host '  codyte skills install --apply'
    Write-Host '  codyte install proj --apply'
} finally {
    if (Test-Path -LiteralPath $tmpZip) {
        Remove-Item -LiteralPath $tmpZip -Force -ErrorAction SilentlyContinue
    }
}
