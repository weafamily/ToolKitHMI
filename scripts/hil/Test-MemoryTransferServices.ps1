<#
.SYNOPSIS
    台架验证 0x34 / 0x35 / 0x36 / 0x37 / 0x87 服务的请求编码、正响应解析与回显校验。

.DESCRIPTION
    安全闸门（AGENTS AGT-09）：必须显式传入 -ConfirmIsolatedBench，脚本才会打开真实
    CAN 通道并设置 ALLINONE_HIL_MEMXFER=1 / HIL_AUTORUN_ENABLED=true。

    覆盖用例（Allinone.Tests/Services/HilMemoryTransferServicesTests.cs）：
      1. 非法参数矩阵（ALFID、长度、块序号、linkControlType）→ 客户端拒绝且零发送；
      2. 0x34 / 0x35 单帧请求的线上字节与 maxNumberOfBlockLength 解析；
      3. 0x34 多帧请求（4 字节地址 + 2 字节大小）的 FC/FF/CF 流控；
      4. 0x36 块序号回显一致/不一致；多帧块传输的 FC/CF；
      5. 0x37 无参数与可选参数记录；
      6. 0x87 linkControlType 回显一致/不一致。

    ECU 侧为脚本化应答（适配器边界注入 FC/响应），无需 ECU 配合；
    但测试端请求会真实发到台架总线，故必须使用隔离台架。

    仅验证第 1 组（完全不发送）时使用 -ValidationOnly。

.PARAMETER ConfirmIsolatedBench
    必须显式确认：隔离台架（不接车辆总线）、独立电源、急停可用、
    120Ω 终端电阻、仅台架 ECU 或无 ECU。未提供时脚本拒绝执行（退出码 3）。

.PARAMETER ValidationOnly
    只运行非法参数矩阵（零发送），不执行任何会发帧的用例。

.PARAMETER Driver
    KVASER / TOSUN / VIRTUAL，默认 KVASER。

.PARAMETER Channel
    CAN 通道号，默认 0。

.PARAMETER Baudrate
    仲裁域波特率（bps），默认 500000。

.PARAMETER TxId
    诊断请求 CAN ID（HEX），默认 7E0。

.PARAMETER RxId
    诊断响应 CAN ID（HEX），默认 7E8。

.PARAMETER CanFd
    启用 CAN FD。

.PARAMETER FdBaudrate
    CAN FD 数据域波特率（bps），默认 2000000。

.PARAMETER Brs
    启用 CAN FD BRS（需同时指定 -CanFd）。

.PARAMETER Configuration
    构建配置，默认 Release。

.PARAMETER ResultsDirectory
    TRX 输出目录，默认 %TEMP%\allinone-hil。

.PARAMETER DryRun
    只打印将设置的环境变量与命令，不执行测试。

.EXAMPLE
    ./scripts/hil/Test-MemoryTransferServices.ps1 -ConfirmIsolatedBench -ValidationOnly -Driver VIRTUAL

.EXAMPLE
    ./scripts/hil/Test-MemoryTransferServices.ps1 -ConfirmIsolatedBench -Driver VIRTUAL

.EXAMPLE
    ./scripts/hil/Test-MemoryTransferServices.ps1 -ConfirmIsolatedBench -Driver KVASER `
        -Channel 0 -Baudrate 500000 -TxId 7E0 -RxId 7E8
#>
[CmdletBinding()]
param(
    [switch]$ConfirmIsolatedBench,
    [switch]$ValidationOnly,
    [ValidateSet('KVASER', 'TOSUN', 'VIRTUAL')]
    [string]$Driver = 'KVASER',
    [int]$Channel = 0,
    [int]$Baudrate = 500000,
    [string]$TxId = '7E0',
    [string]$RxId = '7E8',
    [switch]$CanFd,
    [int]$FdBaudrate = 2000000,
    [switch]$Brs,
    [string]$Configuration = 'Release',
    [string]$ResultsDirectory = (Join-Path $env:TEMP 'allinone-hil'),
    [switch]$DryRun
)

$ErrorActionPreference = 'Stop'

if (-not $ConfirmIsolatedBench) {
    Write-Host '[hil-memxfer] 拒绝执行：该脚本会打开真实 CAN 通道并发送请求。' -ForegroundColor Yellow
    Write-Host '[hil-memxfer] 请先人工确认台架满足以下条件：'
    Write-Host '  1. 隔离台架，不连接车辆/在用车总线；'
    Write-Host '  2. 独立电源，急停可用；'
    Write-Host '  3. 120Ω 终端电阻配置正确；'
    Write-Host '  4. 总线上仅有台架 ECU 或为空。'
    Write-Host '[hil-memxfer] 确认后附加 -ConfirmIsolatedBench 重新执行。'
    exit 3
}

# 脚本位于 <repo>/scripts/hil，向上两级为仓库根
$repoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
Set-Location $repoRoot

$envVars = @{
    HIL_AUTORUN_ENABLED      = 'true'
    ALLINONE_HIL_MEMXFER     = '1'
    ALLINONE_TEST_NATIVE_CAN = '1'
    ALLINONE_HIL_DRIVER      = $Driver
    ALLINONE_HIL_CHANNEL     = $Channel.ToString()
    ALLINONE_HIL_BAUDRATE    = $Baudrate.ToString()
    ALLINONE_HIL_TX_ID       = $TxId
    ALLINONE_HIL_RX_ID       = $RxId
    ALLINONE_HIL_CANFD       = $(if ($CanFd) { '1' } else { '0' })
    ALLINONE_HIL_FD_BAUDRATE = $FdBaudrate.ToString()
    ALLINONE_HIL_BRS         = $(if ($CanFd -and $Brs) { '1' } else { '0' })
}

if (-not (Test-Path $ResultsDirectory)) {
    New-Item -ItemType Directory -Path $ResultsDirectory -Force | Out-Null
}

if ($ValidationOnly) {
    $filter = 'FullyQualifiedName~MemoryTransfer_InvalidRequests_AreRejectedWithoutSending'
}
else {
    $filter = 'FullyQualifiedName~HilMemoryTransferServicesTests'
}

$trxName = 'hil-memxfer-{0}.trx' -f (Get-Date -Format 'yyyyMMdd-HHmmss')
$testArgs = @(
    'test', 'Allinone.Tests\Allinone.Tests.csproj',
    '-c', $Configuration,
    '--nologo', '-v', 'minimal',
    '--filter', $filter,
    '--logger', ("trx;LogFileName={0}" -f $trxName),
    '--results-directory', $ResultsDirectory
)

Write-Host '[hil-memxfer] 台架参数：'
Write-Host ("  Driver={0} Channel={1} Baudrate={2} TxId={3} RxId={4} CanFd={5} BRS={6}" -f `
        $Driver, $Channel, $Baudrate, $TxId, $RxId, $CanFd.IsPresent, $Brs.IsPresent)
Write-Host ("[hil-memxfer] 模式: {0}" -f $(if ($ValidationOnly) { '仅校验（零发送）' } else { '完整验证（会发送 0x34/0x35/0x36/0x37/0x87 帧）' }))
Write-Host ("[hil-memxfer] dotnet {0}" -f ($testArgs -join ' '))

if ($DryRun) {
    Write-Host '[hil-memxfer] DryRun：仅打印环境变量，不执行测试。'
    foreach ($key in $envVars.Keys) {
        Write-Host ("  {0}={1}" -f $key, $envVars[$key])
    }
    exit 0
}

$exitCode = 1
try {
    foreach ($key in $envVars.Keys) {
        Set-Item -Path ("Env:\{0}" -f $key) -Value $envVars[$key]
    }

    & dotnet @testArgs
    $exitCode = $LASTEXITCODE
    Write-Host ("[hil-memxfer] dotnet test 退出码: {0}" -f $exitCode)
    Write-Host ("[hil-memxfer] TRX: {0}" -f (Join-Path $ResultsDirectory $trxName))
}
finally {
    # 无论成功失败都撤销启用标记，避免后续常规测试误入台架流程
    foreach ($key in $envVars.Keys) {
        Remove-Item -Path ("Env:\{0}" -f $key) -ErrorAction SilentlyContinue
    }
}

exit $exitCode
