<#
.SYNOPSIS
    Allinone Green Release Script
.DESCRIPTION
    Publish as .NET Single File (SelfContained + PublishSingleFile), generating standalone EXE with .NET runtime embedded.
    NLog.config, Files/*.json (incl. UDS built-in CanId presets & standard services) and 3 hardware driver DLLs
    (TOSUN/Kvaser) are compiled as embedded resources, no external files needed - truly standalone single EXE.
    Note: App.config was removed (its custom sections migrated to embedded JSON); no *.dll.config is emitted.
.PARAMETER Version
    Version number, injected into csproj Version/FileVersion/AssemblyVersion.
    If omitted, the minor part of the current csproj version is incremented and the patch part is reset to 0
    (e.g. 1.3.2 -> 1.4.0). Pass it explicitly to publish a specific version without auto-increment.
.PARAMETER Configuration
    Build configuration (default Release)
.PARAMETER RuntimeIdentifier
    Target runtime (default win-x64)
.PARAMETER OutputDir
    Output directory (default publish/v{Version}, relative to script directory)
.PARAMETER Zip
    Package as ZIP file (default true)
.EXAMPLE
    .\publish.ps1
    # auto-increment minor from csproj: 1.3.2 -> 1.4.0
.EXAMPLE
    .\publish.ps1 -Version "1.4.2"
    # publish the given version as-is
.EXAMPLE
    .\publish.ps1 -Version "1.4.2" -Zip $false
#>
param(
    [string]$Version = "",
    [string]$Configuration = "Release",
    [string]$RuntimeIdentifier = "win-x64",
    [string]$OutputDir = "",
    [bool]$Zip = $true
)

$ErrorActionPreference = "Stop"
$OutputEncoding = [System.Text.Encoding]::UTF8
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8

$repoRoot = $PSScriptRoot
$projectPath = Join-Path $repoRoot "Allinone\Allinone.csproj"
$csprojPath = $projectPath

if (-not (Test-Path $projectPath)) {
    Write-Host "Error: Project file not found - $projectPath" -ForegroundColor Red
    exit 1
}

[xml]$csprojXml = Get-Content $csprojPath -Raw -Encoding UTF8
$pg = $csprojXml.SelectSingleNode("//PropertyGroup[1]")

# No -Version given: derive it from the current csproj <Version> by incrementing the minor part
# and resetting the patch part (AGENTS.md 17.1: minor = new features).
if ([string]::IsNullOrWhiteSpace($Version)) {
    [string]$currentVersion = if ($null -ne $pg.Version) { $pg.Version } else { "" }
    if ($currentVersion -match '^(\d+)\.(\d+)\.(\d+)') {
        $Version = "$([int]$Matches[1]).$([int]$Matches[2] + 1).0"
        Write-Host "  Auto-incremented version (minor): $currentVersion -> $Version" -ForegroundColor Cyan
    } else {
        Write-Host "Error: cannot auto-increment version '$currentVersion' (expected Major.Minor.Patch)" -ForegroundColor Red
        Write-Host "       Pass -Version explicitly, e.g. .\publish.ps1 -Version '1.4.0'" -ForegroundColor Red
        exit 1
    }
}

if ([string]::IsNullOrEmpty($OutputDir)) {
    $OutputDir = Join-Path $repoRoot "publish\v$Version"
}

Write-Host "Injecting version $Version into csproj..." -ForegroundColor Cyan
$pg.Version = $Version
$pg.FileVersion = $Version
$pg.AssemblyVersion = $Version
$csprojXml.Save($csprojPath)
Write-Host "  Updated Version/FileVersion/AssemblyVersion = $Version" -ForegroundColor Gray

if (Test-Path $OutputDir) {
    Write-Host "Cleaning old publish directory: $OutputDir" -ForegroundColor Cyan
    Remove-Item -Path $OutputDir -Recurse -Force
}

# ==================================================================
#  Pre-publish validation: log compliance check (AGENTS.md Sec.6.4)
#  Release build must not print to console/debugger - file logs only
# ==================================================================
Write-Host "Pre-publish validation: log compliance check (AGENTS.md 6.4)..." -ForegroundColor Cyan

# 1. NLog.config must not have Console / Debugger / OutputDebugString target
$nlogConfigPath = Join-Path $repoRoot "Allinone\NLog.config"
if (Test-Path $nlogConfigPath) {
    $nlogContent = Get-Content $nlogConfigPath -Raw -Encoding UTF8
    $forbiddenTargets = @('Console', 'Debugger', 'OutputDebugString')
    $foundForbidden = @()
    foreach ($t in $forbiddenTargets) {
        if ($nlogContent -match "(?i)xsi:type=""$t""") {
            $foundForbidden += $t
        }
    }
    if ($foundForbidden.Count -gt 0) {
        Write-Host "  [FAIL] NLog.config contains forbidden targets: $($foundForbidden -join ', ')" -ForegroundColor Red
        Write-Host "         AGENTS.md 6.4: Console/Debugger/OutputDebugString targets are forbidden in release" -ForegroundColor Red
        exit 1
    }
    Write-Host "  [OK] NLog.config: no Console/Debugger/OutputDebugString targets" -ForegroundColor Green
} else {
    Write-Host "  [FAIL] NLog.config not found at $nlogConfigPath" -ForegroundColor Red
    exit 1
}

# 2. Source code must not use Console/Debug/Trace/Debugger direct prints (AGENTS.md 6.4)
$sourceDir = Join-Path $repoRoot "Allinone"
$sourceFiles = Get-ChildItem -Path $sourceDir -Recurse -Filter "*.cs" | Where-Object { $_.FullName -notmatch '\\(obj|bin)\\' }
$violationPattern = 'Console\.(WriteLine|Write|Error)|Debug\.(WriteLine|Write)\b|Trace\.(WriteLine|Write)\b|Debugger\.(Log|Break)'
$violations = $sourceFiles | Select-String -Pattern $violationPattern -AllMatches
if ($violations.Count -gt 0) {
    Write-Host "  [FAIL] Found $($violations.Count) direct print(s) in source code:" -ForegroundColor Red
    $violations | Select-Object -First 10 | ForEach-Object {
        Write-Host "         $($_.Filename):$($_.LineNumber): $($_.Line.Trim())" -ForegroundColor Red
    }
    Write-Host "         AGENTS.md 6.4: use ILogService, direct prints are forbidden" -ForegroundColor Red
    exit 1
}
Write-Host "  [OK] Source code: no Console/Debug/Trace/Debugger direct prints" -ForegroundColor Green

Write-Host "`nPublishing Allinone v$Version" -ForegroundColor Green
Write-Host "Config: $Configuration | Runtime: $RuntimeIdentifier" -ForegroundColor Gray
Write-Host "Output: $OutputDir`n" -ForegroundColor Gray

dotnet publish $projectPath -c $Configuration -r $RuntimeIdentifier -o $OutputDir --nologo

if ($LASTEXITCODE -ne 0) {
    Write-Host "`nPublish failed! Exit code: $LASTEXITCODE" -ForegroundColor Red
    exit $LASTEXITCODE
}

Write-Host "`nPublish succeeded! All resources embedded in EXE." -ForegroundColor Green
Write-Host "  NLog.config, Files/*.json, 3 hardware DLLs are embedded" -ForegroundColor Gray

# Verify no loose application config was emitted (App.config removed; config is now embedded JSON)
$looseConfigs = Get-ChildItem $OutputDir -Filter "*.dll.config" -File
if ($looseConfigs.Count -gt 0) {
    Write-Host "  [WARN] Loose config file(s) found (should be none after App.config removal):" -ForegroundColor Yellow
    $looseConfigs | ForEach-Object { Write-Host "         $($_.Name)" -ForegroundColor Yellow }
} else {
    Write-Host "  [OK] No loose *.dll.config emitted (all config embedded)" -ForegroundColor Green
}

Write-Host "`nVerifying publish result..." -ForegroundColor Cyan

$exePath = Join-Path $OutputDir "Allinone.exe"
if (Test-Path $exePath) {
    $exeInfo = Get-Item $exePath
    $versionInfo = $exeInfo.VersionInfo
    Write-Host "  [OK] Main executable: $exePath" -ForegroundColor Green
    Write-Host "  [OK] Product version: $($versionInfo.ProductVersion)" -ForegroundColor Green
    Write-Host "  [OK] File size: $([math]::Round($exeInfo.Length / 1MB, 2)) MB" -ForegroundColor Green
} else {
    Write-Host "  [FAIL] Main executable not found!" -ForegroundColor Red
    exit 1
}

$totalFiles = (Get-ChildItem $OutputDir -File).Count
Write-Host "`nPublish completed!" -ForegroundColor Green
Write-Host "Output directory: $OutputDir" -ForegroundColor Cyan
Write-Host "Total files: $totalFiles" -ForegroundColor Cyan

if ($Zip) {
    $zipPath = Join-Path (Split-Path $OutputDir -Parent) "Allinone_v$Version.zip"
    Write-Host "`nPackaging ZIP: $zipPath" -ForegroundColor Cyan

    if (Test-Path $zipPath) {
        Remove-Item $zipPath -Force
    }

    Compress-Archive -Path "$OutputDir\*" -DestinationPath $zipPath -CompressionLevel Optimal

    if (Test-Path $zipPath) {
        $zipInfo = Get-Item $zipPath
        Write-Host "  [OK] ZIP created: $([math]::Round($zipInfo.Length / 1MB, 2)) MB" -ForegroundColor Green
    } else {
        Write-Host "  [FAIL] ZIP creation failed" -ForegroundColor Red
    }
}

Write-Host "`n========== Deployment Guide ==========" -ForegroundColor Green
Write-Host "Single File Mode (Standalone EXE):" -ForegroundColor Green
Write-Host "  - Allinone.exe contains .NET runtime and ALL resources" -ForegroundColor Gray
Write-Host "  - NLog.config, Files/*.json, 3 hardware DLLs are embedded" -ForegroundColor Gray
Write-Host "  - No external files needed" -ForegroundColor Gray
Write-Host ""
Write-Host "Green Deployment:" -ForegroundColor Green
Write-Host "  1. Copy Allinone.exe to target machine" -ForegroundColor Gray
Write-Host "  2. No .NET runtime installation required (SelfContained)" -ForegroundColor Gray
Write-Host "  3. Install TSMaster driver for TOSUN hardware" -ForegroundColor Gray
Write-Host "  4. Install Kvaser driver for Kvaser hardware" -ForegroundColor Gray
Write-Host "  5. Windows 10/11 x64 required" -ForegroundColor Gray
Write-Host ""
