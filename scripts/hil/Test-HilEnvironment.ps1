<#
.SYNOPSIS
    HIL（硬件在环）测试台环境探测。

.DESCRIPTION
    检查 HIL runner 上是否具备 Kvaser CANlib 与 TSMaster 运行时，
    并提示需要在测试台人工确认的内容（控制器接入、终端电阻、供电）。
    退出码：0=探测完成（可能缺少运行时但未强制）；2=缺少运行时且指定了 -RequireRuntimes。

.PARAMETER RequireRuntimes
    缺少任一运行时时以退出码 2 失败，用于 CI 快速失败。

.EXAMPLE
    ./scripts/hil/Test-HilEnvironment.ps1 -RequireRuntimes
#>
[CmdletBinding()]
param(
    [switch]$RequireRuntimes
)

$ErrorActionPreference = 'Stop'

$kvaser = $false
$tsmaster64 = $false
$tsmaster32 = $false

# Kvaser CANlib：注册表或系统 DLL
foreach ($key in @('HKLM:\SOFTWARE\KVASER AB\CANlib', 'HKLM:\SOFTWARE\WOW6432Node\KVASER AB\CANlib')) {
    if (Test-Path $key) { $kvaser = $true }
}
if (-not $kvaser) {
    foreach ($dll in @("$env:WINDIR\System32\canlib32.dll", "$env:WINDIR\SysWOW64\canlib32.dll")) {
        if (Test-Path $dll) { $kvaser = $true }
    }
}

# TSMaster：读取 TOSUN 注册表项中的 bin64/bin 路径
foreach ($key in @(
        'HKCU:\Software\TOSUN\TSMaster',
        'HKLM:\Software\TOSUN\TSMaster',
        'HKLM:\Software\WOW6432Node\TOSUN\TSMaster')) {
    if (Test-Path $key) {
        $props = Get-ItemProperty -Path $key -ErrorAction SilentlyContinue
        if ($props -and $props.PSObject.Properties.Name -contains 'bin64' -and $props.bin64) { $tsmaster64 = $true }
        if ($props -and $props.PSObject.Properties.Name -contains 'bin' -and $props.bin) { $tsmaster32 = $true }
    }
}

Write-Host ("[hil-env] Kvaser CANlib: {0}" -f $kvaser)
Write-Host ("[hil-env] TSMaster x64: {0}; x86: {1}" -f $tsmaster64, $tsmaster32)
Write-Host ("[hil-env] 进程位数: {0}" -f $(if ([IntPtr]::Size -eq 8) { 'x64' } else { 'x86' }))
Write-Host '[hil-env] 请在测试台人工确认：控制器已接入、120Ω 终端电阻配置正确、被测网络供电正常。'

$runtimesOk = $kvaser -and ($tsmaster64 -or $tsmaster32)
if (-not $runtimesOk) {
    Write-Host '[hil-env] 运行时探测不完整：请安装 Kvaser CANlib 与 TSMaster 后重试。'
    if ($RequireRuntimes) { exit 2 }
} else {
    Write-Host '[hil-env] 运行时探测通过。'
}

exit 0
