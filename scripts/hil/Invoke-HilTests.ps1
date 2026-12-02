<#
.SYNOPSIS
    在 HIL 测试台上运行原生 CAN 驱动测试。

.DESCRIPTION
    设置 ALLINONE_TEST_NATIVE_CAN=1，使 NativeCanTestGate 放行 TOSUN/Kvaser
    驱动的实例化与契约测试；输出 TRX 结果并返回 dotnet test 的退出码。

.PARAMETER Configuration
    构建配置，默认 Release。

.PARAMETER Filter
    xUnit 过滤器。默认覆盖驱动/恢复/能力契约相关用例；
    传空字符串或 '*' 可运行全部用例。

.PARAMETER ResultsDirectory
    TRX 输出目录，默认 %TEMP%\allinone-hil。

.PARAMETER RxWatchdogMs
    可选：启用 TOSUN RX 存活看门狗（毫秒），透传 ALLINONE_TOSUN_RX_WATCHDOG_MS。
    默认 0（关闭），避免空闲总线误报。

.EXAMPLE
    ./scripts/hil/Invoke-HilTests.ps1 -Configuration Release

.EXAMPLE
    ./scripts/hil/Invoke-HilTests.ps1 -RxWatchdogMs 2000

.EXAMPLE
    ./scripts/hil/Invoke-HilTests.ps1 -Filter 'FullyQualifiedName~CanBusRecoveryTests'
#>
[CmdletBinding()]
param(
    [string]$Configuration = 'Release',
    [string]$Filter = 'FullyQualifiedName~CanBusRecoveryTests|FullyQualifiedName~CanCapabilityContractTests|FullyQualifiedName~CanBaudrateContractTests|FullyQualifiedName~TosunDiagnosticsBridgeTests|FullyQualifiedName~KvaserCanServiceTests|FullyQualifiedName~CanServiceManagerTests|FullyQualifiedName~VirtualCanService',
    [string]$ResultsDirectory = (Join-Path $env:TEMP 'allinone-hil'),
    [int]$RxWatchdogMs = 0
)

$ErrorActionPreference = 'Stop'

# 脚本位于 <repo>/scripts/hil，向上两级为仓库根
$repoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
Set-Location $repoRoot

$env:ALLINONE_TEST_NATIVE_CAN = '1'
if ($RxWatchdogMs -gt 0) {
    $env:ALLINONE_TOSUN_RX_WATCHDOG_MS = $RxWatchdogMs.ToString()
    Write-Host ("[hil] TOSUN RX 存活看门狗: {0}ms" -f $RxWatchdogMs)
} else {
    Remove-Item Env:\ALLINONE_TOSUN_RX_WATCHDOG_MS -ErrorAction SilentlyContinue
    Write-Host '[hil] TOSUN RX 存活看门狗: 关闭（默认，避免空闲总线误报）'
}
if (-not (Test-Path $ResultsDirectory)) {
    New-Item -ItemType Directory -Path $ResultsDirectory -Force | Out-Null
}

$trxName = 'hil-{0}.trx' -f (Get-Date -Format 'yyyyMMdd-HHmmss')
$testArgs = @(
    'test', 'Allinone.Tests\Allinone.Tests.csproj',
    '-c', $Configuration,
    '--nologo', '-v', 'minimal',
    '--logger', ("trx;LogFileName={0}" -f $trxName),
    '--results-directory', $ResultsDirectory
)
if ($Filter -and $Filter -ne '*') {
    $testArgs += @('--filter', $Filter)
}

Write-Host '[hil] ALLINONE_TEST_NATIVE_CAN=1'
Write-Host ("[hil] 过滤条件: {0}" -f $(if ($Filter) { $Filter } else { '(全部)' }))
Write-Host ("[hil] 结果目录: {0}" -f $ResultsDirectory)
Write-Host ("[hil] dotnet {0}" -f ($testArgs -join ' '))

& dotnet @testArgs
$exitCode = $LASTEXITCODE

Write-Host ("[hil] dotnet test 退出码: {0}" -f $exitCode)
exit $exitCode
