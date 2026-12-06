<#
.SYNOPSIS
    真实 ECU 完整刷写流程台架验证：0x10 → 0x27 → 0x31 → 0x34 → 0x36 → 0x37 → 0x11。

.DESCRIPTION
    !! 破坏性操作 !! 0x31 擦除与 0x34/0x36 写入会修改 ECU 内存。
    仅允许在隔离台架、使用 OEM 规范给定的数据文件与地址执行，
    严禁对车辆或在用车运行。

    双重安全闸门：
      1. -ConfirmIsolatedBench：确认隔离台架（不接车辆总线、独立电源、急停可用、120Ω 终端）；
      2. -ConfirmDestructiveFlash：确认本次执行会真实擦写 ECU 内存。

    流程与断言（Allinone.Tests/Services/HilRealEcuMemoryTransferFlowTests.cs）：
      1. 0x10 进入编程会话（默认 0x02）；
      2. 0x27 请求种子 → 使用 -SecurityKey 发送密钥（ECU 返回全零种子时视为已解锁）；
      3. 0x31 擦除例程（提供 -EraseRoutine 时执行 0x31 0x01）；
      4. 0x34 请求下载，按正响应 LFI/maxNumberOfBlockLength 计算分块；
      5. 0x36 逐块传输（BSC 从 0x01 起，模 256 回绕）；
      6. 0x37 请求传输退出；
      7. 0x11 ECU 复位（默认 0x01 硬复位，-SkipReset 跳过；协议栈等待 P3 恢复时间）。
      任一步失败都会给出 NRC / 校验错误 / 传输错误与响应字节。

    OEM 安全算法无法通用实现，密钥必须由用户按 OEM 算法计算后通过 -SecurityKey 传入。
    若 ECU 无需安全访问，使用 -SkipSecurity。

.PARAMETER DataFile
    待写入的数据文件路径（必需，除非 -DryRun）。

.PARAMETER Address
    目标内存起始地址（HEX，必需），如 0x80000000。

.PARAMETER Alfid
    地址/大小长度标识（HEX，默认 44 = 4 字节地址 + 4 字节大小）。

.PARAMETER SecurityKey
    安全访问密钥（HEX，可带空格），如 "11 22 33 44"。

.PARAMETER SkipSecurity
    跳过 0x27（ECU 无安全访问或已解锁）。

.PARAMETER EraseRoutine
    擦除例程 RID（HEX 2 字节，如 FF00）。提供时在 0x34 前执行 0x31 0x01。

.PARAMETER EraseOption
    擦除例程参数（HEX，可选），如地址/长度选项记录。

.PARAMETER ErasePollIntervalMs
    0x31 0x03 轮询间隔（毫秒，默认 200）。

.PARAMETER ErasePollTimeoutMs
    0x31 0x03 轮询总超时（毫秒，默认 30000）。

.PARAMETER SkipErasePoll
    不轮询擦除结果（仅执行 0x31 0x01）。

.PARAMETER ResetType
    传输退出后的复位类型（HEX，默认 01 硬复位；02 KeyOffOn；03 软复位）。

.PARAMETER SkipReset
    跳过 0x11 复位。

.PARAMETER SessionType
    编程会话子功能（HEX，默认 02）。

.PARAMETER SecurityLevel
    安全等级（HEX 奇数，默认 01）；发送密钥使用 等级+1。

.PARAMETER BlockBytes
    0x36 每块数据字节数上限（默认 128，实际取 min(本值, maxBlockLength-2)）。

.PARAMETER AddressingMode
    Normal / Extended（默认 Normal）。

.PARAMETER AddressExtension
    扩展寻址 N_TA（HEX，默认 0）。

.EXAMPLE
    ./scripts/hil/Test-RealEcuMemoryTransferFlow.ps1 -ConfirmIsolatedBench -DryRun `
        -Driver KVASER -DataFile .\fw.bin -Address 0x80000000

.EXAMPLE
    ./scripts/hil/Test-RealEcuMemoryTransferFlow.ps1 -ConfirmIsolatedBench -ConfirmDestructiveFlash `
        -Driver KVASER -Channel 0 -Baudrate 500000 -TxId 7E0 -RxId 7E8 `
        -DataFile .\fw.bin -Address 0x80000000 -Alfid 44 `
        -SecurityLevel 01 -SecurityKey "11 22 33 44" -BlockBytes 128
#>
[CmdletBinding()]
param(
    [switch]$ConfirmIsolatedBench,
    [switch]$ConfirmDestructiveFlash,
    [ValidateSet('KVASER', 'TOSUN', 'VIRTUAL')]
    [string]$Driver = 'KVASER',
    [int]$Channel = 0,
    [int]$Baudrate = 500000,
    [string]$TxId = '7E0',
    [string]$RxId = '7E8',
    [string]$FunctionId = '7DF',
    [string]$AddressingMode = 'Normal',
    [string]$AddressExtension = '0',
    [switch]$CanFd,
    [int]$FdBaudrate = 2000000,
    [switch]$Brs,
    [string]$DataFile,
    [string]$Address,
    [string]$Alfid = '44',
    [string]$SessionType = '02',
    [string]$SecurityLevel = '01',
    [string]$SecurityKey,
    [switch]$SkipSecurity,
    [string]$EraseRoutine,
    [string]$EraseOption,
    [int]$ErasePollIntervalMs = 200,
    [int]$ErasePollTimeoutMs = 30000,
    [switch]$SkipErasePoll,
    [string]$ResetType = '01',
    [switch]$SkipReset,
    [int]$BlockBytes = 128,
    [string]$Configuration = 'Release',
    [string]$ResultsDirectory = (Join-Path $env:TEMP 'allinone-hil'),
    [switch]$DryRun
)

$ErrorActionPreference = 'Stop'

if (-not $ConfirmIsolatedBench) {
    Write-Host '[hil-flow] 拒绝执行：该脚本会擦写真实 ECU 内存。' -ForegroundColor Yellow
    Write-Host '[hil-flow] 请先人工确认台架满足以下条件：'
    Write-Host '  1. 隔离台架，不连接车辆/在用车总线；'
    Write-Host '  2. 独立电源，急停可用；'
    Write-Host '  3. 120Ω 终端电阻配置正确；'
    Write-Host '  4. 数据文件与地址来自 OEM 规范，且该 ECU 可被重刷恢复。'
    Write-Host '[hil-flow] 确认后附加 -ConfirmIsolatedBench 重新执行。'
    exit 3
}

if (-not $DryRun -and -not $ConfirmDestructiveFlash) {
    Write-Host '[hil-flow] 拒绝执行：未确认破坏性写入。' -ForegroundColor Yellow
    Write-Host '[hil-flow] 本次会执行 0x34/0x36 擦写 ECU 内存；确认后附加 -ConfirmDestructiveFlash。'
    exit 4
}

if (-not [string]::IsNullOrWhiteSpace($EraseRoutine)) {
    $eraseHex = ($EraseRoutine -replace '0x', '' -replace '\s', '')
    if ($eraseHex.Length -ne 4 -or $eraseHex -notmatch '^[0-9A-Fa-f]{4}$') {
        Write-Host ("[hil-flow] -EraseRoutine 必须为 2 字节 HEX（如 FF00），当前: {0}" -f $EraseRoutine) -ForegroundColor Red
        exit 5
    }
    if ($ErasePollIntervalMs -le 0 -or $ErasePollTimeoutMs -lt $ErasePollIntervalMs) {
        Write-Host ("[hil-flow] 轮询参数非法：Interval={0}ms Timeout={1}ms" -f `
                $ErasePollIntervalMs, $ErasePollTimeoutMs) -ForegroundColor Red
        exit 5
    }
}

$resetValue = 0
try { $resetValue = [Convert]::ToInt32(($ResetType -replace '0x', ''), 16) } catch { $resetValue = 0 }
if ($resetValue -lt 1 -or $resetValue -gt 3) {
    Write-Host ("[hil-flow] -ResetType 仅支持 01/02/03，当前: {0}" -f $ResetType) -ForegroundColor Red
    exit 5
}

if ([string]::IsNullOrWhiteSpace($DataFile)) {
    Write-Host '[hil-flow] 缺少 -DataFile：真实下载必须提供待写入数据文件。' -ForegroundColor Yellow
    exit 5
}
if ([string]::IsNullOrWhiteSpace($Address)) {
    Write-Host '[hil-flow] 缺少 -Address：必须提供目标内存起始地址。' -ForegroundColor Yellow
    exit 5
}

$resolvedDataFile = (Resolve-Path -LiteralPath $DataFile -ErrorAction Stop).Path
if (-not (Test-Path -LiteralPath $resolvedDataFile -PathType Leaf)) {
    Write-Host ("[hil-flow] 数据文件不存在: {0}" -f $resolvedDataFile) -ForegroundColor Red
    exit 5
}
$dataLength = (Get-Item -LiteralPath $resolvedDataFile).Length
if ($dataLength -le 0 -or $dataLength -gt 64MB) {
    Write-Host ("[hil-flow] 数据文件大小非法: {0} 字节（要求 1B-64MiB）" -f $dataLength) -ForegroundColor Red
    exit 5
}

$repoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
Set-Location $repoRoot

$envVars = @{
    HIL_AUTORUN_ENABLED              = 'true'
    ALLINONE_HIL_FLOW                = '1'
    ALLINONE_TEST_NATIVE_CAN         = '1'
    ALLINONE_HIL_DRIVER              = $Driver
    ALLINONE_HIL_CHANNEL             = $Channel.ToString()
    ALLINONE_HIL_BAUDRATE            = $Baudrate.ToString()
    ALLINONE_HIL_TX_ID               = $TxId
    ALLINONE_HIL_RX_ID               = $RxId
    ALLINONE_HIL_FUNCTION_ID         = $FunctionId
    ALLINONE_HIL_ADDRESSING_MODE     = $AddressingMode
    ALLINONE_HIL_ADDRESS_EXTENSION   = $AddressExtension
    ALLINONE_HIL_CANFD               = $(if ($CanFd) { '1' } else { '0' })
    ALLINONE_HIL_FD_BAUDRATE         = $FdBaudrate.ToString()
    ALLINONE_HIL_BRS                 = $(if ($CanFd -and $Brs) { '1' } else { '0' })
    ALLINONE_HIL_FLOW_DATA_FILE      = $resolvedDataFile
    ALLINONE_HIL_FLOW_ADDRESS        = $Address
    ALLINONE_HIL_FLOW_ALFID          = $Alfid
    ALLINONE_HIL_FLOW_SESSION        = $SessionType
    ALLINONE_HIL_FLOW_SECURITY_LEVEL = $SecurityLevel
    ALLINONE_HIL_FLOW_SECURITY_KEY   = $SecurityKey
    ALLINONE_HIL_FLOW_SKIP_SECURITY  = $(if ($SkipSecurity) { '1' } else { '0' })
    ALLINONE_HIL_FLOW_ERASE_ROUTINE  = $EraseRoutine
    ALLINONE_HIL_FLOW_ERASE_OPTION   = $EraseOption
    ALLINONE_HIL_FLOW_ERASE_POLL_INTERVAL_MS = $ErasePollIntervalMs.ToString()
    ALLINONE_HIL_FLOW_ERASE_POLL_TIMEOUT_MS  = $ErasePollTimeoutMs.ToString()
    ALLINONE_HIL_FLOW_SKIP_ERASE_POLL        = $(if ($SkipErasePoll) { '1' } else { '0' })
    ALLINONE_HIL_FLOW_RESET_TYPE     = $ResetType
    ALLINONE_HIL_FLOW_SKIP_RESET     = $(if ($SkipReset) { '1' } else { '0' })
    ALLINONE_HIL_FLOW_BLOCK_BYTES    = $BlockBytes.ToString()
}

if (-not (Test-Path $ResultsDirectory)) {
    New-Item -ItemType Directory -Path $ResultsDirectory -Force | Out-Null
}

$trxName = 'hil-flow-{0}.trx' -f (Get-Date -Format 'yyyyMMdd-HHmmss')
$testArgs = @(
    'test', 'Allinone.Tests\Allinone.Tests.csproj',
    '-c', $Configuration,
    '--nologo', '-v', 'minimal',
    '--filter', 'FullyQualifiedName~HilRealEcuMemoryTransferFlowTests',
    '--logger', ("trx;LogFileName={0}" -f $trxName),
    '--results-directory', $ResultsDirectory
)

Write-Host '[hil-flow] 台架参数：'
Write-Host ("  Driver={0} Channel={1} Baudrate={2} TxId={3} RxId={4} CanFd={5} BRS={6}" -f `
        $Driver, $Channel, $Baudrate, $TxId, $RxId, $CanFd.IsPresent, $Brs.IsPresent)
Write-Host ("  Addressing={0}/0x{1} Session=0x{2} SecurityLevel=0x{3} SkipSecurity={4}" -f `
        $AddressingMode, $AddressExtension, $SessionType, $SecurityLevel, $SkipSecurity.IsPresent)
Write-Host ("  DataFile={0} ({1} 字节) Address={2} ALFID=0x{3} BlockBytes={4}" -f `
        $resolvedDataFile, $dataLength, $Address, $Alfid, $BlockBytes)
Write-Host ("  EraseRoutine={0} EraseOption={1} Poll={2} ResetType=0x{3} SkipReset={4}" -f `
        $(if ($EraseRoutine) { $EraseRoutine } else { '(跳过)' }), `
        $(if ($EraseOption) { $EraseOption } else { '-' }), `
        $(if ($EraseRoutine -and -not $SkipErasePoll) { "$ErasePollIntervalMs/$ErasePollTimeoutMs ms" } else { '(不轮询)' }), `
        $ResetType, $SkipReset.IsPresent)
Write-Host '[hil-flow] 警告：本流程会真实擦写 ECU 内存，仅限隔离台架。'
Write-Host ("[hil-flow] dotnet {0}" -f ($testArgs -join ' '))

if ($DryRun) {
    Write-Host '[hil-flow] DryRun：仅打印计划与环境变量，不发送任何报文。'
    foreach ($key in $envVars.Keys) {
        $display = if ($key -eq 'ALLINONE_HIL_FLOW_SECURITY_KEY' -and $envVars[$key]) { '***' } else { $envVars[$key] }
        Write-Host ("  {0}={1}" -f $key, $display)
    }
    exit 0
}

$exitCode = 1
try {
    foreach ($key in $envVars.Keys) {
        if ([string]::IsNullOrEmpty([string]$envVars[$key])) {
            continue
        }
        Set-Item -Path ("Env:\{0}" -f $key) -Value $envVars[$key]
    }

    & dotnet @testArgs
    $exitCode = $LASTEXITCODE
    Write-Host ("[hil-flow] dotnet test 退出码: {0}" -f $exitCode)
    Write-Host ("[hil-flow] TRX: {0}" -f (Join-Path $ResultsDirectory $trxName))
}
finally {
    foreach ($key in $envVars.Keys) {
        Remove-Item -Path ("Env:\{0}" -f $key) -ErrorAction SilentlyContinue
    }
}

exit $exitCode
