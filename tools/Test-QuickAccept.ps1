. "$PSScriptRoot\AcceptanceEnvironment.ps1"
# 入口自身也显式声明保护，覆盖旧父进程环境（不依赖调用方、用户级环境变量或配置）。
$env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
if ($env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH -ne 'false') { throw '无法禁用 DOTNET_ADD_GLOBAL_TOOLS_TO_PATH，已中止以避免修改 PATH。' }
$rows = [Collections.Generic.List[object]]::new()
function Invoke-AcceptanceStep($Name,[scriptblock]$Action) {
    Write-Host "正在检查  $Name"
    $global:LASTEXITCODE = 0
    try {
        & $Action
        if ($LASTEXITCODE) { throw "退出码 $LASTEXITCODE" }
        $rows.Add([pscustomobject]@{项目=$Name;结果='通过';详情=''})
    } catch {
        $rows.Add([pscustomobject]@{项目=$Name;结果='失败';详情=$_.Exception.Message})
    }
}
Invoke-AcceptanceStep '发布构建' { Build-VeyoraRelease }
Invoke-AcceptanceStep '产线操作端 products' { & "$PSScriptRoot\Launch-Station6418.ps1" -CheckOnly }
Invoke-AcceptanceStep '产线操作端 multi' { & "$PSScriptRoot\Launch-Station6418.ps1" -Scenario multi -CheckOnly }
Invoke-AcceptanceStep '产线操作端 carrier54' { & "$PSScriptRoot\Launch-Station6418.ps1" -Scenario carrier54 -CheckOnly }
Invoke-AcceptanceStep '工程师端预览' { & "$PSScriptRoot\Launch-StudioPreview.ps1" -CheckOnly }
Invoke-AcceptanceStep '产线、双件、心跳及界面' {
    if ($rows[0].结果 -ne '通过') { throw '构建失败，拒绝运行旧程序集。' }
    $results = Join-Path $env:TEMP ([guid]::NewGuid().ToString('N'))
    dotnet test "$repo\tests\Veyora.Tests" -c Release -p:Platform=x64 --no-build --filter 'FullyQualifiedName~Tests.Station6418' --results-directory $results --logger 'console;verbosity=normal' --logger 'trx;LogFileName=quick.trx'
    $code = $LASTEXITCODE
    $trx = Join-Path $results 'quick.trx'
    if (!(Test-Path $trx)) { throw "没有生成测试报告，退出码 $code" }
    # 每轮保留独立 quick.trx，禁止覆盖首轮或历史轮次证据。
    $quickRunId = (Get-Date -Format 'yyyyMMdd-HHmmss') + '-' + [guid]::NewGuid().ToString('N').Substring(0, 8)
    $quickEvidenceDir = Join-Path $evidence ("quick\" + $quickRunId)
    New-Item -ItemType Directory -Force $quickEvidenceDir | Out-Null
    Copy-Item -LiteralPath $trx -Destination (Join-Path $quickEvidenceDir 'quick.trx') -Force
    $counts = ([xml](Get-Content -LiteralPath $trx -Raw)).TestRun.ResultSummary.Counters
    if ($code -or [int]$counts.passed -lt 66 -or [int]$counts.total -ne [int]$counts.passed) {
        throw "产线门禁通过 $($counts.passed) / $($counts.total)，至少应通过 66 项，退出码 $code；TRX：$quickEvidenceDir\quick.trx"
    }
    Write-Host "产线门禁通过 $($counts.passed) 项（TRX：$quickEvidenceDir\quick.trx）"
}
foreach ($dir in $repo,$evidence) {
    Invoke-AcceptanceStep "明文核验 $dir" { & 'E:\HermesWorkMemory\tools\TsafeWriter.exe' scan $dir }
}
$rows | Format-Table -AutoSize -Wrap | Out-Host
if ($rows.结果 -contains '失败') { throw '自检未通过，请查看上方失败项。' }
Write-Host "自检通过。证据目录 $evidence"
