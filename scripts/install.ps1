# Codyte CLI Hub (by START Automacao) -- Zero-UAC User-Space Installer (Windows PowerShell 5.1+ ASCII clean)
# Usage: irm https://startautomation.com.br/install.ps1 | iex
param(
    [string]$SiteBaseUrl = 'https://startautomation.com.br',
    [string]$InstallRoot = '',
    [string]$BinDir = '',
    [switch]$SkipPathUpdate,
    [switch]$SkipSkillSync,
    [switch]$SkipProj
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
    Get-ChildItem -LiteralPath $hubDir -Filter 'codyte.exe.*.old' -ErrorAction SilentlyContinue | ForEach-Object {
        Remove-Item -LiteralPath $_.FullName -Force -ErrorAction SilentlyContinue
    }
    $existingExe = Join-Path $hubDir 'codyte.exe'
    if (Test-Path -LiteralPath $existingExe) {
        $isLocked = $false
        try {
            $fs = [System.IO.File]::Open($existingExe, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Write, [System.IO.FileShare]::None)
            $fs.Close()
        } catch {
            $isLocked = $true
        }
        if ($isLocked) {
            $stamp = [DateTime]::UtcNow.ToString('yyyyMMddHHmmss')
            $backupExe = Join-Path $hubDir ("codyte.exe.$stamp.old")
            Move-Item -LiteralPath $existingExe -Destination $backupExe -Force
            Write-Host "[Codyte] Running codyte.exe locked; moved aside to $backupExe"
        }
    }
    Expand-Archive -Path $tmpZip -DestinationPath $hubDir -Force

    if (-not (Test-Path -LiteralPath $BinDir)) {
        New-Item -ItemType Directory -Path $BinDir -Force | Out-Null
    }

    $exePath = Join-Path $hubDir 'codyte.exe'
    $shimPath = Join-Path $BinDir 'codyte.cmd'
    if (Test-Path -LiteralPath $exePath) {
        Set-Content -Path $shimPath -Value ("@echo off`r`n`"$exePath`" %*`r`nexit /b %ERRORLEVEL%`r`n") -Encoding Ascii
    } else {
        $dllPath = Join-Path $hubDir 'codyte.dll'
        if (-not (Test-Path -LiteralPath $dllPath)) {
            throw "Installed archive missing codyte.exe and codyte.dll in $hubDir."
        }
        Set-Content -Path $shimPath -Value ("@echo off`r`ndotnet `"$dllPath`" %*`r`nexit /b %ERRORLEVEL%`r`n") -Encoding Ascii
    }

    if (-not $SkipPathUpdate) {
        $normBin = $BinDir.Trim().TrimEnd('\')
        $userPath = [Environment]::GetEnvironmentVariable('Path', 'User')
        if ([string]::IsNullOrWhiteSpace($userPath)) {
            [Environment]::SetEnvironmentVariable('Path', $BinDir, 'User')
        } else {
            $parts = $userPath -split ';' | Where-Object { -not [string]::IsNullOrWhiteSpace($_) } | ForEach-Object { $_.Trim().TrimEnd('\') }
            if ($parts -notcontains $normBin) {
                [Environment]::SetEnvironmentVariable('Path', ($userPath.TrimEnd(';') + ';' + $BinDir), 'User')
            }
        }
        $procParts = $env:Path -split ';' | Where-Object { -not [string]::IsNullOrWhiteSpace($_) } | ForEach-Object { $_.Trim().TrimEnd('\') }
        if ($procParts -notcontains $normBin) {
            $env:Path = $env:Path.TrimEnd(';') + ';' + $BinDir
        }
    }

    $prevSite = $env:START_HUB_SITE_URL
    $prevRoot = $env:START_HUB_INSTALL_ROOT
    $prevBin  = $env:START_HUB_BIN_DIR
    try {
        $env:START_HUB_SITE_URL = $base
        $env:START_HUB_INSTALL_ROOT = $InstallRoot
        $env:START_HUB_BIN_DIR = $BinDir

        if (-not $SkipSkillSync) {
            Write-Host '[Codyte] Syncing codyte skill and agent rules...'
            & $shimPath skills sync --apply | Out-Null
            if ($LASTEXITCODE -ne 0) {
                Write-Warning "[Codyte] skills sync returned exit code $LASTEXITCODE (non-fatal)."
            }
        }

        if (-not $SkipProj) {
            Write-Host '[Codyte] Installing Proj-CLI (free engineering document indexer)...'
            & $shimPath install proj --apply | Out-Null
            if ($LASTEXITCODE -ne 0) {
                Write-Warning "[Codyte] install proj returned exit code $LASTEXITCODE (run 'codyte install proj --apply' to retry)."
            }
        }
    } finally {
        $env:START_HUB_SITE_URL = $prevSite
        $env:START_HUB_INSTALL_ROOT = $prevRoot
        $env:START_HUB_BIN_DIR = $prevBin
    }

    Write-Host "[Codyte] Installed Codyte CLI v$($latest.version) to $hubDir (zero UAC)."
    Write-Host '[Codyte] Note: CMD, PowerShell 5.1, and PowerShell 7 all share User PATH (reopen already-open terminals if needed).'
    Write-Host '[Codyte] Next steps:'
    Write-Host '  codyte menu'
    Write-Host '  codyte detect'
    Write-Host '  codyte skills install --apply'
    if ($SkipProj) {
        Write-Host '  codyte install proj --apply'
    }
    Write-Host '  codyte doctor'

    $isInteractive = $false
    try {
        $isInteractive = [Environment]::UserInteractive -and (-not [Console]::IsInputRedirected) -and (-not [Console]::IsOutputRedirected)
    } catch {
        $isInteractive = $false
    }
    if ($isInteractive) {
        Write-Host ''
        Write-Host '[Enter] Abrir menu interativo (codyte menu) | [Q] Sair' -NoNewline
        try {
            $key = [Console]::ReadKey($true)
            Write-Host ''
            if ($key.Key -eq [ConsoleKey]::Enter) {
                & $shimPath menu
            }
        } catch {
            Write-Host ''
        }
    }
} finally {
    if (Test-Path -LiteralPath $tmpZip) {
        Remove-Item -LiteralPath $tmpZip -Force -ErrorAction SilentlyContinue
    }
}
