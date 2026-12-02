<#
.SYNOPSIS
    CAN 驱动核心行覆盖率门禁。

.DESCRIPTION
    读取 dotnet test --collect:"XPlat Code Coverage" 生成的 Cobertura 报告，
    只统计命名空间 Allinone.Services.Can.* 的类，计算行覆盖率并与阈值比较。
    阈值用于“只升不降”的棘轮式治理：当前基线确定后，后续只允许上调。

.PARAMETER ResultsDirectory
    覆盖率报告根目录（递归查找 coverage.cobertura.xml）。

.PARAMETER MinimumLineRate
    最低行覆盖率百分比，默认 60。

.EXAMPLE
    ./scripts/ci/check-can-coverage.ps1 -ResultsDirectory "$env:TEMP\coverage" -MinimumLineRate 60
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$ResultsDirectory,
    [double]$MinimumLineRate = 60
)

$ErrorActionPreference = 'Stop'

if (-not (Test-Path $ResultsDirectory)) {
    Write-Host ("[coverage] 结果目录不存在: {0}" -f $ResultsDirectory)
    exit 2
}

$reports = @(Get-ChildItem -Path $ResultsDirectory -Recurse -Filter 'coverage.cobertura.xml' -File -ErrorAction SilentlyContinue)
if ($reports.Count -eq 0) {
    Write-Host ("[coverage] 未找到 coverage.cobertura.xml: {0}" -f $ResultsDirectory)
    exit 2
}

# 多份报告时取最新一份（单测试工程通常只有一份）
$report = $reports | Sort-Object LastWriteTime -Descending | Select-Object -First 1
Write-Host ("[coverage] 使用报告: {0}" -f $report.FullName)

$xml = [xml](Get-Content -Path $report.FullName)
$classes = @()
foreach ($package in @($xml.coverage.packages.package)) {
    foreach ($class in @($package.classes.class)) {
        $classes += $class
    }
}

$covered = 0
$total = 0
foreach ($class in $classes) {
    if ($class.name -like 'Allinone.Services.Can.*') {
        foreach ($line in @($class.lines.line)) {
            $total++
            if ([int]$line.hits -gt 0) { $covered++ }
        }
    }
}

if ($total -eq 0) {
    Write-Host '[coverage] 报告中未找到 Allinone.Services.Can.* 的行数据。'
    exit 2
}

$rate = [math]::Round(100.0 * $covered / $total, 2)
Write-Host ("[coverage] CAN 驱动层行覆盖率: {0}% ({1}/{2})，阈值 {3}%" -f $rate, $covered, $total, $MinimumLineRate)

if ($rate -lt $MinimumLineRate) {
    Write-Host ("[coverage] 未达标: {0}% < {1}%" -f $rate, $MinimumLineRate)
    exit 1
}

Write-Host '[coverage] CAN 驱动层覆盖率门禁通过。'
exit 0
