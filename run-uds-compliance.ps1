#requires -Version 5.1
<#
.SYNOPSIS
    运行 ISO 14229 合规测试并生成 Excel 合规报告。

.DESCRIPTION
    1. 使用 dotnet test 执行 ISO 14229 合规相关测试（UdsIso14229* 合规用例 +
       条款映射引用的 UdsProtocolStackTests / ResponsePendingBudgetTests），输出 TRX；
    2. 调用 tools/UdsComplianceReport 按 docs/can-uds/iso14229-clause-map.json 归并条款；
    3. 生成 artifacts/uds-compliance/UDS-Compliance-Report.xlsx。

    即使存在失败用例也会生成报告，脚本最终以失败用例的非零退出码结束。

.PARAMETER Configuration
    构建配置，默认 Debug。

.PARAMETER Filter
    dotnet test 过滤表达式，默认执行 UdsIso14229 合规用例及条款映射引用的既有用例类。

.PARAMETER ResultsDirectory
    输出目录，默认 <仓库根>/artifacts/uds-compliance。

.PARAMETER BuildOutputPath
    可选的自定义构建输出目录；默认留空使用项目默认 bin。
#>
[CmdletBinding()]
param(
    [string]$Configuration = "Debug",
    [string]$Filter = "FullyQualifiedName~UdsIso14229|FullyQualifiedName~UdsProtocolStackTests|FullyQualifiedName~ResponsePendingBudgetTests",
    [string]$ResultsDirectory = "",
    [string]$BuildOutputPath = ""
)

$ErrorActionPreference = "Stop"

$root = $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($ResultsDirectory)) {
    $ResultsDirectory = Join-Path $root "artifacts\uds-compliance"
}
New-Item -ItemType Directory -Force -Path $ResultsDirectory | Out-Null

$trxPath = Join-Path $ResultsDirectory "uds-compliance.trx"
$reportPath = Join-Path $ResultsDirectory "UDS-Compliance-Report.xlsx"
$testProject = Join-Path $root "Allinone.Tests\Allinone.Tests.csproj"
$toolProject = Join-Path $root "tools\UdsComplianceReport\UdsComplianceReport.csproj"
$clauseMap = Join-Path $root "docs\can-uds\iso14229-clause-map.json"

$testArgs = @(
    "test", $testProject,
    "-c", $Configuration,
    "--filter", $Filter,
    "--logger", "trx;LogFileName=uds-compliance.trx",
    "--results-directory", $ResultsDirectory,
    "-v", "q",
    "--nologo"
)
if (-not [string]::IsNullOrWhiteSpace($BuildOutputPath)) {
    $testArgs += "-p:OutputPath=$BuildOutputPath"
}

Write-Host "运行合规测试: $Filter" -ForegroundColor Cyan
& dotnet @testArgs
$testExitCode = $LASTEXITCODE

if (-not (Test-Path $trxPath)) {
    Write-Error "未找到 TRX 结果文件: $trxPath"
    exit 2
}

Write-Host "生成合规报告..." -ForegroundColor Cyan
& dotnet run --project $toolProject -c Release -- $trxPath $clauseMap $reportPath
$reportExitCode = $LASTEXITCODE

if (Test-Path $reportPath) {
    Write-Host "合规报告: $reportPath" -ForegroundColor Green
}

if ($testExitCode -ne 0) {
    exit $testExitCode
}
exit $reportExitCode
