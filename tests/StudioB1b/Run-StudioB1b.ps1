#requires -Version 7
<#
  StudioB1b 统一测试入口（Veyora Studio 首批工作台）。
  - 独立测试工程 tests\StudioB1b\StudioB1b.Tests.csproj 未加入 Veyora.sln（任务限定只改 Studio 自有目录）；
    全量回归（dotnet test Veyora.sln）不会自动包含本工程，因此本脚本是唯一统一入口，务必单独运行以免漏跑。
  - 构建/测试产物、临时文件（TEMP/TMP）、TRX 与截图全部落在 E:\jst\6418-bot-work\B-1b\studio，不与并行任务争用。
  - 每次运行结束复扫 src\Veyora.Studio.Wpf 与 tests\StudioB1b 明文（0 密文）。
  用法：
    pwsh -NoProfile -File tests\StudioB1b\Run-StudioB1b.ps1
    pwsh -NoProfile -File tests\StudioB1b\Run-StudioB1b.ps1 -Filter 'FullyQualifiedName~StudioWorkbenchVisualTests'
    pwsh -NoProfile -File tests\StudioB1b\Run-StudioB1b.ps1 -Release
#>
param(
    [switch]$Release,
    [string]$Filter
)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)

$repo = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$work = 'E:\jst\6418-bot-work\B-1b\studio-fix'
$env:TEMP = $env:TMP = "$work\tmp"
$env:DOTNET_CLI_HOME = 'E:\jst\6418-bot-work\dotnet-home'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'
$env:NUGET_HTTP_CACHE_PATH = 'E:\jst\6418-bot-work\nuget-http'
$env:NUGET_PACKAGES = 'E:\jst\6418-bot-work\nuget-packages'
$env:NUGET_SCRATCH = $env:TEMP
$env:DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE = '1'

$artifacts = Join-Path $work 'build\artifacts'
$trx = Join-Path $work 'build\trx'
$logs = Join-Path $work 'logs'
New-Item -ItemType Directory -Force $env:TEMP, $artifacts, $trx, $logs, (Join-Path $work 'shots') | Out-Null

$project = Join-Path $PSScriptRoot 'StudioB1b.Tests.csproj'
$config = if ($Release) { 'Release' } else { 'Debug' }
$logFile = Join-Path $logs ('studio-b1b-' + $config.ToLowerInvariant() + '-' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '.log')

$testArgs = @(
    'test', $project,
    '-c', $config,
    '-p:Platform=x64',
    '--artifacts-path', $artifacts,
    '--results-directory', $trx,
    '--logger', 'console;verbosity=normal'
)
if (-not [string]::IsNullOrWhiteSpace($Filter)) {
    $testArgs += @('--filter', $Filter)
}

$studioDir = Join-Path $repo 'src\Veyora.Studio.Wpf'
$writer = 'E:\HermesWorkMemory\tools\TsafeWriter.exe'

# 手写源码可能被透明加密工具写成密文，编译前先恢复明文，避免 CS2015。
if (Test-Path $writer) {
    & $writer restore-all $studioDir | Out-Host
    & $writer restore-all $PSScriptRoot | Out-Host
}

& dotnet @testArgs 2>&1 | Tee-Object -FilePath $logFile
$code = $LASTEXITCODE

# 构建生成物与手写源码一律明文复核（自有目录，不触碰公共工程及他人文件）。
if (Test-Path $writer) {
    & $writer restore-all $studioDir | Out-Host
    & $writer restore-all $PSScriptRoot | Out-Host
    & $writer scan $studioDir | Out-Host
    $scanStudio = $LASTEXITCODE
    & $writer scan $PSScriptRoot | Out-Host
    $scanTests = $LASTEXITCODE
    if ($code -eq 0 -and ($scanStudio -ne 0 -or $scanTests -ne 0)) {
        throw "StudioB1b 明文复核失败：Studio=$scanStudio Tests=$scanTests"
    }
}

if ($code -ne 0) {
    throw "StudioB1b 测试失败（退出码 $code），日志：$logFile"
}

Write-Host "StudioB1b 测试通过。日志：$logFile"
Write-Host "说明：StudioB1b.Tests.csproj 为独立测试工程，未纳入 Veyora.sln；全仓库 12 个工程（10 生产 + Veyora.Tests + LegacyRvMigrator）数量不变，但全量回归须额外执行本入口，避免漏跑 Studio 首批测试。"
