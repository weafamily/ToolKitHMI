<#
.SYNOPSIS
    运行测试并执行 CAN 驱动层覆盖率门禁。

.DESCRIPTION
    使用仓库固定的本地工具 dotnet-coverage（见 .config/dotnet-tools.json）
    采集 Cobertura 报告，再调用 check-can-coverage.ps1 按命名空间
    Allinone.Services.Can.* 计算行覆盖率并比较阈值。

    选用 dotnet-coverage 而非 coverlet：本项目主程序集为 WPF WinExe，
    coverlet 在当前工具链下未能稳定插桩该程序集。

.PARAMETER Configuration
    构建配置，默认 Release。

.PARAMETER MinimumLineRate
    最低行覆盖率百分比。当前实测基线 59.69%，Stage 1 棘轮至 58% 作为防回退底线，
    后续按阶段目标逐步上调至 80%。

.PARAMETER ResultsDirectory
    覆盖率报告输出目录，默认 %TEMP%\allinone-coverage。

.PARAMETER NoBuild
    跳过构建（CI 已在上一步构建时使用），透传为 dotnet test --no-build。

.PARAMETER OutputDirectory
    可选输出目录；本地 bin 被运行中程序锁定时使用。

.EXAMPLE
    ./scripts/ci/run-can-coverage.ps1 -Configuration Release -MinimumLineRate 58 -NoBuild
#>
[CmdletBinding()]
param(
    [string]$Configuration = 'Release',
    [double]$MinimumLineRate = 58,
    [string]$ResultsDirectory = (Join-Path $env:TEMP 'allinone-coverage'),
    [switch]$NoBuild,
    [string]$OutputDirectory = ''
)

$ErrorActionPreference = 'Stop'

# 脚本位于 <repo>/scripts/ci，向上两级为仓库根
$repoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
Set-Location $repoRoot

if (-not (Test-Path $ResultsDirectory)) {
    New-Item -ItemType Directory -Path $ResultsDirectory -Force | Out-Null
}
$coverageFile = Join-Path $ResultsDirectory 'coverage.cobertura.xml'
if (Test-Path $coverageFile) { Remove-Item $coverageFile -Force }

Write-Host '[coverage] dotnet tool restore'
& dotnet tool restore
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

function Quote-Arg([string]$value) {
    if ($value -match '[\s;]') { return '"' + $value + '"' }
    return $value
}

# TRX 固定输出到仓库根 TestResults，便于 CI 统一上传
$trxDir = (Join-Path $repoRoot 'TestResults').Replace('\', '/')
$testArgs = @(
    'dotnet', 'test', 'Allinone.Tests\Allinone.Tests.csproj',
    '-c', $Configuration,
    '--nologo', '-v', 'quiet',
    '--logger', 'trx;LogFileName=ci.trx',
    '--results-directory', $trxDir
)
if ($NoBuild) { $testArgs += '--no-build' }
if ($OutputDirectory) {
    # 必须用正斜杠：命令字符串会被整体加引号，结尾反斜杠会转义闭引号并吞掉后续参数
    $normalizedOut = $OutputDirectory.Replace('\', '/').TrimEnd('/') + '/'
    $testArgs += ('-p:OutDir=' + $normalizedOut)
}

$testCommand = ($testArgs | ForEach-Object { Quote-Arg $_ }) -join ' '
Write-Host ("[coverage] dotnet dotnet-coverage collect `"{0}`"" -f $testCommand)

& dotnet dotnet-coverage collect $testCommand -f cobertura -o $coverageFile
$collectExit = $LASTEXITCODE
if ($collectExit -ne 0) {
    Write-Host ("[coverage] 测试或覆盖率采集失败，退出码 {0}" -f $collectExit)
    exit $collectExit
}

& (Join-Path $PSScriptRoot 'check-can-coverage.ps1') -ResultsDirectory $ResultsDirectory -MinimumLineRate $MinimumLineRate
exit $LASTEXITCODE
