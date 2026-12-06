<#
.SYNOPSIS
    台架验证 0x28 CommunicationControl 对 communicationType=0x00 的拒绝逻辑。

.DESCRIPTION
    安全闸门（AGENTS AGT-09）：必须显式传入 -ConfirmIsolatedBench，脚本才会设置
    ALLINONE_HIL_COMMCTRL=1 与 HIL_AUTORUN_ENABLED=true 并运行 HIL 用例。

    默认场景只验证“communicationType=0x00 在客户端被拒绝，且零 CAN 发送”——
    不会向总线发出任何 0x28 请求，台架总线应保持静默。
    使用 -IncludeSendContrast 才额外发送 28 00 01（使能收发）做正向对照，
    证明台架链路正常；该请求不会禁用 ECU 通信，但仍会真实占用一次总线事务。

    用例：Allinone.Tests/Services/HilCommControlCommType00Tests.cs

.PARAMETER ConfirmIsolatedBench
    必须显式确认：隔离台架（不接车辆总线）、独立电源、急停可用、
    120Ω 终端电阻、仅台架 ECU。未提供时脚本拒绝执行（退出码 3）。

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

.PARAMETER IncludeSendContrast
    额外执行正向对照（真实发送 28 00 01）。默认关闭。

.PARAMETER Configuration
    构建配置，默认 Release。

.PARAMETER ResultsDirectory
    TRX 输出目录，默认 %TEMP%\allinone-hil。

.PARAMETER DryRun
    只打印将设置的环境变量与命令，不执行测试。

.EXAMPLE
    ./scripts/hil/Test-CommControlCommType00.ps1 -ConfirmIsolatedBench -Driver VIRTUAL

.EXAMPLE
    ./scripts/hil/Test-CommControlCommType00.ps1 -ConfirmIsolatedBench -Driver KVASER `
        -Channel 0 -Baudrate 500000 -TxId 7E0 -RxId 7E8

.EXAMPLE
    ./scripts/hil/Test-CommControlCommType00.ps1 -ConfirmIsolatedBench -Driver KVASER `
        -IncludeSendContrast
#>
[CmdletBinding()]
param(
    [switch]$ConfirmIsolatedBench,
    [ValidateSet('KVASER', 'TOSUN', 'VIRTUAL')]
    [string]$Driver = 'KVASER',
    [int]$Channel = 0,
    [int]$Baudrate = 500000,
    [string]$TxId = '7E0',
    [string]$RxId = '7E8',
    [switch]$CanFd,
    [int]$FdBaudrate = 2000000,
    [switch]$Brs,
    [switch]$IncludeSendContrast,
    [string]$Configuration = 'Release',
    [string]$ResultsDirectory = (Join-Path $env:TEMP 'allinone-hil'),
    [switch]$DryRun
)

$ErrorActionPreference = 'Stop'

if (-not $ConfirmIsolatedBench) {
    Write-Host '[hil-0x28] 拒绝执行：该脚本会打开真实 CAN 通道。' -ForegroundColor Yellow
    Write-Host '[hil-0x28] 请先人工确认台架满足以下条件：'
    Write-Host '  1. 隔离台架，不连接车辆/在用车总线；'
    Write-Host '  2. 独立电源，急停可用；'
    Write-Host '  3. 120Ω 终端电阻配置正确；'
    Write-Host '  4. 总线上仅有台架 ECU。'
    Write-Host '[hil-0x28] 确认后附加 -ConfirmIsolatedBench 重新执行。'
    exit 3
}

# 脚本位于 <repo>/scripts/hil，向上两级为仓库根
$repoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
Set-Location $repoRoot

$envVars = @{
    HIL_AUTORUN_ENABLED       = 'true'
    ALLINONE_HIL_COMMCTRL     = '1'
    ALLINONE_TEST_NATIVE_CAN  = '1'
    ALLINONE_HIL_DRIVER       = $Driver
    ALLINONE_HIL_CHANNEL      = $Channel.ToString()
    ALLINONE_HIL_BAUDRATE     = $Baudrate.ToString()
    ALLINONE_HIL_TX_ID        = $TxId
    ALLINONE_HIL_RX_ID        = $RxId
    ALLINONE_HIL_CANFD        = $(if ($CanFd) { '1' } else { '0' })
    ALLINONE_HIL_FD_BAUDRATE  = $FdBaudrate.ToString()
    ALLINONE_HIL_BRS          = $(if ($CanFd -and $Brs) { '1' } else { '0' })
    ALLINONE_HIL_SEND_CONTRAST = $(if ($IncludeSendContrast) { '1' } else { '0' })
}

if (-not (Test-Path $ResultsDirectory)) {
    New-Item -ItemType Directory -Path $ResultsDirectory -Force | Out-Null
}

$trxName = 'hil-0x28-commtype00-{0}.trx' -f (Get-Date -Format 'yyyyMMdd-HHmmss')
$testArgs = @(
    'test', 'Allinone.Tests\Allinone.Tests.csproj',
    '-c', $Configuration,
    '--nologo', '-v', 'minimal',
    '--filter', 'FullyQualifiedName~HilCommControlCommType00Tests',
    '--logger', ("trx;LogFileName={0}" -f $trxName),
    '--results-directory', $ResultsDirectory
)

Write-Host '[hil-0x28] 台架参数：'
Write-Host ("  Driver={0} Channel={1} Baudrate={2} TxId={3} RxId={4} CanFd={5} BRS={6}" -f `
        $Driver, $Channel, $Baudrate, $TxId, $RxId, $CanFd.IsPresent, $Brs.IsPresent)
Write-Host ("[hil-0x28] 正向对照发送: {0}" -f $(if ($IncludeSendContrast) { '开启（28 00 01）' } else { '关闭（仅验证拒绝与零发送）' }))
Write-Host ("[hil-0x28] dotnet {0}" -f ($testArgs -join ' '))

if ($DryRun) {
    Write-Host '[hil-0x28] DryRun：仅打印环境变量，不执行测试。'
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
    Write-Host ("[hil-0x28] dotnet test 退出码: {0}" -f $exitCode)
    Write-Host ("[hil-0x28] TRX: {0}" -f (Join-Path $ResultsDirectory $trxName))
}
finally {
    # 无论成功失败都撤销启用标记，避免后续常规测试误入台架流程
    foreach ($key in $envVars.Keys) {
        Remove-Item -Path ("Env:\{0}" -f $key) -ErrorAction SilentlyContinue
    }
}

exit $exitCode
