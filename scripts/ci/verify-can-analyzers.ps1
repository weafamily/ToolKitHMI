<#
.SYNOPSIS
    CAN 驱动核心分析器质量门禁。

.DESCRIPTION
    以 AnalysisMode=Recommended 构建测试工程（含主工程引用），只统计
    Allinone/Services/Can 目录下的分析器告警；存在任一告警即失败。
    该目录的规则分级由仓库根 .editorconfig 的
    [Allinone/Services/Can/**/*.cs] 段控制：命名/风格类降为 suggestion，
    资源释放/异步契约类提升为 error。

.PARAMETER Configuration
    构建配置，默认 Release。

.PARAMETER OutputDirectory
    可选输出目录。CI 留空使用默认 bin（便于后续 --no-build 测试）；
    本地若 bin 被运行中的程序锁定，可指向临时目录。

.PARAMETER Project
    被测工程路径，默认 Allinone.Tests\Allinone.Tests.csproj。

.EXAMPLE
    ./scripts/ci/verify-can-analyzers.ps1 -Configuration Release

.EXAMPLE
    ./scripts/ci/verify-can-analyzers.ps1 -Configuration Debug -OutputDirectory "$env:TEMP\can-analyzer"
#>
[CmdletBinding()]
param(
    [string]$Configuration = 'Release',
    [string]$OutputDirectory = '',
    [string]$Project = 'Allinone.Tests\Allinone.Tests.csproj'
)

$ErrorActionPreference = 'Stop'

# 脚本位于 <repo>/scripts/ci，向上两级为仓库根
$repoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
Set-Location $repoRoot

$log = Join-Path $env:TEMP ("can-analyzer-{0}.log" -f [guid]::NewGuid().ToString('N'))
$buildArgs = @(
    'build', $Project,
    '-c', $Configuration,
    '--nologo', '-v', 'minimal',
    '-p:AnalysisMode=Recommended',
    '-p:UseAppHost=false'
)
if ($OutputDirectory) {
    $outDir = $OutputDirectory.TrimEnd('\') + '\'
    $buildArgs += ('-p:OutDir=' + $outDir)
}

Write-Host ("[analyzers] dotnet {0}" -f ($buildArgs -join ' '))
& dotnet @buildArgs 2>&1 | Tee-Object -FilePath $log | Out-Null
$buildExit = $LASTEXITCODE

if ($buildExit -ne 0) {
    Write-Host '[analyzers] 构建失败：'
    Select-String -Path $log -Pattern ':\s*error\s+' | Select-Object -First 40 | ForEach-Object { Write-Host $_.Line }
    Remove-Item $log -Force -ErrorAction SilentlyContinue
    exit $buildExit
}

# 仅匹配 Services\Can\ 下的编译告警（测试工程同名命名空间不含二级 Can 目录）
$warningLines = @()
Select-String -Path $log -Pattern 'Services[\\/]Can[\\/].*?:\s*warning\s+' | ForEach-Object { $warningLines += $_.Line }

if ($warningLines.Count -gt 0) {
    $codes = @()
    foreach ($line in $warningLines) {
        if ($line -match ':\s*warning\s+(?<code>[A-Z]+\d+)') {
            $codes += $Matches['code']
        }
    }
    $uniqueCodes = @($codes | Sort-Object -Unique)
    Write-Host ("[analyzers] CAN 核心目录存在 {0} 条告警（去重 {1} 条）：" -f $warningLines.Count, $uniqueCodes.Count)
    $uniqueCodes | ForEach-Object { Write-Host ("  - {0}" -f $_) }
    $warningLines | Select-Object -First 50 | ForEach-Object { Write-Host $_ }
    Remove-Item $log -Force -ErrorAction SilentlyContinue
    exit 1
}

Write-Host '[analyzers] CAN 核心目录分析器门禁通过（0 warning）。'
Remove-Item $log -Force -ErrorAction SilentlyContinue
exit 0
