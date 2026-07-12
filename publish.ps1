param(
    [string]$Version = "1.0.0",
    [string]$Configuration = "Release",
    [string]$RuntimeIdentifier = "win-x64",
    [string]$OutputDir = "../publish/v$Version"
)

$ErrorActionPreference = "Stop"

$projectPath = ".\ToolKitHMI\ToolKitHMI.csproj"
$publishDir = Resolve-Path $OutputDir -ErrorAction SilentlyContinue

if ($publishDir) {
    Write-Host "清理旧的发布目录: $OutputDir" -ForegroundColor Cyan
    Remove-Item -Path $OutputDir -Recurse -Force
}

Write-Host "`n开始发布 ToolKitHMI v$Version" -ForegroundColor Green
Write-Host "配置: $Configuration | 运行时: $RuntimeIdentifier" -ForegroundColor Gray

dotnet publish $projectPath -c $Configuration -r $RuntimeIdentifier -o $OutputDir

if ($LASTEXITCODE -ne 0) {
    Write-Host "`n发布失败! 退出码: $LASTEXITCODE" -ForegroundColor Red
    exit $LASTEXITCODE
}

Write-Host "`n发布成功! 开始复制支持文件..." -ForegroundColor Green

$supportFiles = @(
    "LICENSE.txt",
    "README.md",
    ".\ToolKitHMI\Librarys\Interop.TSMasterAPI.dll",
    ".\ToolKitHMI\Librarys\Kvaser.CanLib.dll",
    ".\ToolKitHMI\Librarys\Kvaser.KvrLib.dll"
)

$copiedCount = 0
foreach ($file in $supportFiles) {
    if (Test-Path $file) {
        $destPath = Join-Path $OutputDir (Split-Path $file -Leaf)
        Copy-Item $file $destPath -Force
        Write-Host "  已复制: $(Split-Path $file -Leaf)" -ForegroundColor Gray
        $copiedCount++
    } else {
        Write-Host "  警告: 文件不存在 - $file" -ForegroundColor Yellow
    }
}

Write-Host "`nNote: NLog.config and Files/*.json are embedded in EXE, no external files needed" -ForegroundColor Yellow

Write-Host "`n验证发布结果..." -ForegroundColor Cyan

$exePath = Join-Path $OutputDir "ToolKitHMI.exe"
if (Test-Path $exePath) {
    $exeInfo = Get-Item $exePath
    Write-Host "  ✓ 主程序存在: $exeInfo" -ForegroundColor Green
    
    $versionInfo = (Get-Item $exePath).VersionInfo
    Write-Host "  ✓ 文件版本: $($versionInfo.ProductVersion)" -ForegroundColor Green
    Write-Host "  ✓ 文件大小: $([math]::Round($exeInfo.Length / 1MB, 2)) MB" -ForegroundColor Green
} else {
    Write-Host "  ✗ 主程序不存在!" -ForegroundColor Red
    exit 1
}

$totalFiles = (Get-ChildItem $OutputDir -File).Count
Write-Host "`n发布完成!" -ForegroundColor Green
Write-Host "输出目录: $OutputDir" -ForegroundColor Cyan
Write-Host "文件总数: $totalFiles" -ForegroundColor Cyan
Write-Host "复制的支持文件: $copiedCount" -ForegroundColor Cyan
Write-Host ""
Write-Host "Single EXE Publish Mode:" -ForegroundColor Green
Write-Host "  - ToolKitHMI.exe contains all embedded resources" -ForegroundColor Gray
Write-Host "  - NLog.config, Files/*.json are embedded, no external files needed" -ForegroundColor Gray
Write-Host "  - Native DLLs (TSMasterAPI/Kvaser) must be in same directory as EXE" -ForegroundColor Gray