#requires -Version 7
<#
  StudioB1b 统一测试入口（Veyora Studio 首批工作台）。
  - 独立测试工程 tests\StudioB1b\StudioB1b.Tests.csproj 未加入 Veyora.sln（任务限定只改 Studio 自有目录）；
    全量回归（dotnet test Veyora.sln）不会自动包含本工程，因此本脚本是唯一统一入口，务必单独运行以免漏跑。
  - 运行隔离（防止并行工作树/并行运行互相覆盖同名输出）：
    每次运行都在独立 E 盘工作根下按“工作根 / 分支+工作树标识 / 运行 ID”三级生成运行根目录：
      <WorkRoot>\<分支slug>-<仓库路径哈希8>\<RunId>\
        tmp\              TEMP/TMP
        dotnet-home\      DOTNET_CLI_HOME
        nuget-scratch\    NUGET_SCRATCH
        nuget-http\       NUGET_HTTP_CACHE_PATH
        build\artifacts\  --artifacts-path（本次独立构建输出，不共用固定产物目录）
        build\trx\        --results-directory 与 TRX
        logs\             本次运行日志
        shots\            测试截图（由测试进程按运行根派生，见 TestSupport.cs）
        run.json          本次运行元数据（路径、分支、提交、配置、结果）
    默认工作根为 E:\jst\6418-bot-work\studio-test-runs，可用 -WorkRoot 或环境变量 VEYORA_STUDIO_TEST_WORK_ROOT 覆盖；
    只接受 E 盘绝对路径，拒绝 C 盘/相对路径/盘符相对路径/非法字符/只读老仓 E:\jst\6418/当前工作树内部，
    防止越界写到其他树或污染工作树。
    省略 -RunId 时自动生成“时间-PID-随机”唯一 ID；显式 -RunId 若对应运行目录已存在则拒绝覆盖既有证据。
  - 仍然共享且未隔离的点（故意保留并在交付说明中列明）：
      * NUGET_PACKAGES 全局包缓存默认仍在 E:\jst\6418-bot-work\nuget-packages（内容寻址、NuGet 并发安全，可用 VEYORA_NUGET_PACKAGES 覆盖）；
      * 只读输入：黄金基线旧工程 E:\jst\6418-bot-work\golden-baseline\...（测试只复制到本次临时目录）；
      * 外部只读工具 TsafeWriter.exe 与 git/dotnet 工具链；
      * 当前工作树代码本身（只读加载；明文还原/复扫只针对本工作树自有目录 src\Veyora.Studio.Wpf 与 tests\StudioB1b）。
  - 真实执行前后只读比对用户/机器注册表原始 PATH（DoNotExpandEnvironmentNames，不展开、不打印原值、不写注册表），
    无论成功、失败或异常退出都会复核，发生变化则明确失败并保留原始异常；TsafeWriter.exe 缺失时明确失败，不跳过明文门禁。
  - -PlanOnly：只做参数校验、生成运行目录与 run.json 并打印路径；不恢复明文、不调用 dotnet、不构建、不测试、不启动 WPF，
    供集成前静态核对路径安全与并行隔离。
  用法（兼容旧调用，原有 -Release、-Filter 语义不变）：
    pwsh -NoProfile -File tests\StudioB1b\Run-StudioB1b.ps1
    pwsh -NoProfile -File tests\StudioB1b\Run-StudioB1b.ps1 -Filter 'FullyQualifiedName~StudioWorkbenchVisualTests'
    pwsh -NoProfile -File tests\StudioB1b\Run-StudioB1b.ps1 -Release
  可选新参数：-WorkRoot <E盘工作根> -RunId <唯一运行ID> -Branch <分支名覆盖> -PlanOnly
#>
param(
    [switch]$Release,
    [string]$Filter,
    [string]$WorkRoot,
    [string]$RunId,
    [string]$Branch,
    [switch]$PlanOnly
)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)

function Test-SameOrUnderPath {
    param(
        [Parameter(Mandatory = $true)][string]$Candidate,
        [Parameter(Mandatory = $true)][string]$Root
    )
    $candidateFull = [System.IO.Path]::GetFullPath($Candidate).TrimEnd('\')
    $rootFull = [System.IO.Path]::GetFullPath($Root).TrimEnd('\')
    if ([string]::Equals($candidateFull, $rootFull, [System.StringComparison]::OrdinalIgnoreCase)) {
        return $true
    }

    return $candidateFull.StartsWith($rootFull + '\', [System.StringComparison]::OrdinalIgnoreCase)
}

function Resolve-SafeEDrivePath {
    param(
        [AllowEmptyString()][AllowNull()][string]$Path,
        [Parameter(Mandatory = $true)][string]$Label,
        [switch]$AllowOldRepo
    )
    if ([string]::IsNullOrWhiteSpace($Path)) {
        throw "$Label 不能为空。"
    }

    $trimmed = $Path.Trim()
    # 只接受以 E:\ 或 E:/ 开头的绝对路径：拒绝相对路径、盘符相对路径（如 E:foo）与 UNC 路径。
    if ($trimmed.Length -lt 3 -or $trimmed.Substring(0, 3) -notmatch '^[Ee]:[\\/]$') {
        throw "$Label 必须是以 E:\ 开头的 E 盘绝对路径（禁止 C 盘/其他盘、相对路径、盘符相对路径与 UNC）：$Path"
    }

    $full = [System.IO.Path]::GetFullPath($trimmed)
    if ($full -notmatch '^[Ee]:\\') {
        throw "$Label 规范化后不在 E 盘（已拒绝）：$full"
    }

    $body = $full.Substring(2)
    if ($body -match '[:<>"|?*\x00-\x1F]') {
        throw "$Label 含非法路径字符（已拒绝）：$full"
    }

    if (-not $AllowOldRepo) {
        $oldRepo = 'E:\jst\6418'
        if (Test-SameOrUnderPath -Candidate $full -Root $oldRepo) {
            throw "$Label 不得指向只读老仓 E:\jst\6418（已拒绝）：$full"
        }
    }

    if ($full.Length -gt 3) {
        $full = $full.TrimEnd('\')
    }

    return $full
}

function Get-RepoBranchName {
    param(
        [Parameter(Mandatory = $true)][string]$Repo,
        [AllowEmptyString()][AllowNull()][string]$Override
    )
    if (-not [string]::IsNullOrWhiteSpace($Override)) {
        return $Override.Trim()
    }

    try {
        $branchOutput = & git -C $Repo rev-parse --abbrev-ref HEAD 2>$null
        if ($LASTEXITCODE -eq 0) {
            $branchName = (($branchOutput | Select-Object -First 1) -as [string])
            if (-not [string]::IsNullOrWhiteSpace($branchName)) {
                $branchName = $branchName.Trim()
                if ($branchName -ne 'HEAD') {
                    return $branchName
                }
            }
        }

        $shaOutput = & git -C $Repo rev-parse --short=8 HEAD 2>$null
        if ($LASTEXITCODE -eq 0) {
            $sha = (($shaOutput | Select-Object -First 1) -as [string])
            if (-not [string]::IsNullOrWhiteSpace($sha)) {
                return 'detached-' + $sha.Trim()
            }
        }
    } catch {
        Write-Verbose "读取 git 分支失败，回退为 unknown：$($_.Exception.Message)"
    }

    return 'unknown'
}

function ConvertTo-SafeSlug {
    param(
        [AllowEmptyString()][AllowNull()][string]$Text,
        [int]$MaxLength = 32
    )
    $slug = ''
    if (-not [string]::IsNullOrWhiteSpace($Text)) {
        $slug = ($Text.Trim().ToLowerInvariant() -replace '[^a-z0-9._-]+', '-')
        $slug = $slug.Trim([char[]]'-._')
    }

    if ([string]::IsNullOrEmpty($slug)) {
        $slug = 'unknown'
    }

    if ($slug.Length -gt $MaxLength) {
        $slug = $slug.Substring(0, $MaxLength).TrimEnd([char[]]'-._')
        if ([string]::IsNullOrEmpty($slug)) {
            $slug = 'unknown'
        }
    }

    return $slug
}

function Get-StablePathHash {
    param(
        [Parameter(Mandatory = $true)][string]$Text,
        [int]$Length = 8
    )
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try {
        $bytes = [System.Text.Encoding]::UTF8.GetBytes($Text.Trim().ToLowerInvariant())
        $hashBytes = $sha.ComputeHash($bytes)
        $hex = ([System.BitConverter]::ToString($hashBytes) -replace '-', '').ToLowerInvariant()
        return $hex.Substring(0, $Length)
    } finally {
        $sha.Dispose()
    }
}

function Get-RegistryPathSnapshot {
    # 只读读取用户/机器注册表原始 PATH（不展开 %VAR%，不输出原值，不写注册表），返回不可逆 SHA-256 指纹用于前后比对。
    $targets = @(
        [pscustomobject]@{
            Scope = 'User'
            Hive = [Microsoft.Win32.Registry]::CurrentUser
            SubKey = 'Environment'
        },
        [pscustomobject]@{
            Scope = 'Machine'
            Hive = [Microsoft.Win32.Registry]::LocalMachine
            SubKey = 'SYSTEM\CurrentControlSet\Control\Session Manager\Environment'
        }
    )
    $fingerprints = @{}
    foreach ($target in $targets) {
        $key = $target.Hive.OpenSubKey($target.SubKey, $false)
        if ($null -eq $key) {
            $fingerprints[$target.Scope] = 'MISSING'
            continue
        }

        try {
            $raw = $key.GetValue('Path', $null, [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
            if ($null -eq $raw) {
                $fingerprints[$target.Scope] = 'MISSING'
                continue
            }

            $sha = [System.Security.Cryptography.SHA256]::Create()
            try {
                $bytes = [System.Text.Encoding]::UTF8.GetBytes([string]$raw)
                $hash = $sha.ComputeHash($bytes)
                $fingerprints[$target.Scope] = ([System.BitConverter]::ToString($hash) -replace '-', '').ToLowerInvariant()
            } finally {
                $sha.Dispose()
            }
        } finally {
            $key.Close()
        }
    }

    return [pscustomobject]@{
        User = [string]$fingerprints['User']
        Machine = [string]$fingerprints['Machine']
    }
}

function Get-ChangedRegistryPathScopes {
    param(
        [Parameter(Mandatory = $true)]$Before,
        [Parameter(Mandatory = $true)]$After
    )
    $changed = New-Object System.Collections.Generic.List[string]
    if ($Before.User -cne $After.User) {
        $changed.Add('User')
    }
    if ($Before.Machine -cne $After.Machine) {
        $changed.Add('Machine')
    }
    return @($changed.ToArray())
}

# 仓库根与前提校验：脚本只允许从 E 盘工作树运行，所有输出只落 E 盘。
$repo = [System.IO.Path]::GetFullPath((Split-Path (Split-Path $PSScriptRoot -Parent) -Parent))
if ($repo -notmatch '^[Ee]:\\') {
    throw "StudioB1b 统一入口只允许在 E 盘工作树运行（禁止向 C 盘或其他盘输出构建/测试产物）：$repo"
}

$repoPrefix = $repo.TrimEnd('\') + '\'
$project = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot 'StudioB1b.Tests.csproj'))
$studioDir = [System.IO.Path]::GetFullPath((Join-Path $repo 'src\Veyora.Studio.Wpf'))
$testsDir = [System.IO.Path]::GetFullPath($PSScriptRoot)
foreach ($required in @($project, (Join-Path $repo 'src\Veyora.Studio.Wpf'), (Join-Path $repo 'tests\StudioB1b'))) {
    if (-not (Test-Path -LiteralPath $required)) {
        throw "StudioB1b 运行前提缺失：$required"
    }
}

foreach ($guardDir in @($studioDir, $testsDir)) {
    if (-not $guardDir.StartsWith($repoPrefix, [System.StringComparison]::OrdinalIgnoreCase)) {
        throw "明文核验目录越出当前工作树（已拒绝执行）：$guardDir"
    }
}

# 工作根：-WorkRoot 优先，其次 VEYORA_STUDIO_TEST_WORK_ROOT，最后默认 E 盘独立根；禁止落在当前工作树内。
$workRootInput = 'E:\jst\6418-bot-work\studio-test-runs'
if (-not [string]::IsNullOrWhiteSpace($WorkRoot)) {
    $workRootInput = $WorkRoot
} elseif (-not [string]::IsNullOrWhiteSpace($env:VEYORA_STUDIO_TEST_WORK_ROOT)) {
    $workRootInput = $env:VEYORA_STUDIO_TEST_WORK_ROOT
}

$workRootFull = Resolve-SafeEDrivePath -Path $workRootInput -Label 'Studio 测试工作根（-WorkRoot / VEYORA_STUDIO_TEST_WORK_ROOT）'
if (Test-SameOrUnderPath -Candidate $workRootFull -Root $repo) {
    throw "Studio 测试工作根不得位于当前工作树内（避免污染工作树与 .git）：$workRootFull"
}

# 运行 ID：省略则自动生成唯一 ID；显式指定则严格校验字符集，防路径穿越。
if ([string]::IsNullOrWhiteSpace($RunId)) {
    $randomSuffix = [System.Guid]::NewGuid().ToString('N').Substring(0, 6).ToLowerInvariant()
    $RunId = (Get-Date).ToString('yyyyMMdd-HHmmss') + '-' + $PID + '-' + $randomSuffix
} else {
    $RunId = $RunId.Trim()
    if ($RunId -notmatch '^[A-Za-z0-9][A-Za-z0-9._-]{0,47}$') {
        throw "RunId 仅允许字母、数字、点、下划线与连字符（首字符须为字母或数字，总长 1-48）：$RunId"
    }
}

$branchName = Get-RepoBranchName -Repo $repo -Override $Branch
$branchSlug = ConvertTo-SafeSlug -Text $branchName -MaxLength 32
$repoHash = Get-StablePathHash -Text $repo -Length 8
$branchKey = "$branchSlug-$repoHash"
$branchRoot = Join-Path $workRootFull $branchKey
$runRoot = [System.IO.Path]::GetFullPath((Join-Path $branchRoot $RunId))
if (-not $runRoot.StartsWith(($workRootFull.TrimEnd('\') + '\'), [System.StringComparison]::OrdinalIgnoreCase)) {
    throw "运行根越出工作根（路径安全校验失败）：$runRoot"
}

$runPaths = [ordered]@{
    workRoot = $workRootFull
    branchKey = $branchKey
    runId = $RunId
    runRoot = $runRoot
    temp = Join-Path $runRoot 'tmp'
    dotnetHome = Join-Path $runRoot 'dotnet-home'
    nugetScratch = Join-Path $runRoot 'nuget-scratch'
    nugetHttp = Join-Path $runRoot 'nuget-http'
    artifacts = Join-Path $runRoot 'build\artifacts'
    trx = Join-Path $runRoot 'build\trx'
    logs = Join-Path $runRoot 'logs'
    shots = Join-Path $runRoot 'shots'
    runInfo = Join-Path $runRoot 'run.json'
}

# NuGet 全局包缓存是跨运行共享的内容寻址缓存（NuGet 自身并发安全），可经 VEYORA_NUGET_PACKAGES 指向独立目录。
$nugetPackagesInput = 'E:\jst\6418-bot-work\nuget-packages'
if (-not [string]::IsNullOrWhiteSpace($env:VEYORA_NUGET_PACKAGES)) {
    $nugetPackagesInput = $env:VEYORA_NUGET_PACKAGES
}

$nugetPackagesFull = Resolve-SafeEDrivePath -Path $nugetPackagesInput -Label 'NuGet 全局包缓存（VEYORA_NUGET_PACKAGES）'

# 运行目录必须新建：已存在则拒绝覆盖，避免覆盖同分支其他轮次或并行运行的证据。
if (Test-Path -LiteralPath $runRoot) {
    throw "运行目录已存在，拒绝覆盖既有证据（请更换 -RunId 或省略 -RunId 自动生成）：$runRoot"
}

New-Item -ItemType Directory -Force -Path $branchRoot | Out-Null
try {
    New-Item -ItemType Directory -Path $runRoot -ErrorAction Stop | Out-Null
} catch {
    throw "创建运行目录失败（可能被并发运行占用，请更换 -RunId）：$runRoot；$($_.Exception.Message)"
}

foreach ($dir in @($runPaths.temp, $runPaths.dotnetHome, $runPaths.nugetScratch, $runPaths.nugetHttp, $runPaths.artifacts, $runPaths.trx, $runPaths.logs, $runPaths.shots)) {
    New-Item -ItemType Directory -Force -Path $dir | Out-Null
}

$config = 'Debug'
if ($Release) {
    $config = 'Release'
}

$commit = 'unknown'
try {
    $headOutput = & git -C $repo rev-parse HEAD 2>$null
    if ($LASTEXITCODE -eq 0) {
        $headText = (($headOutput | Select-Object -First 1) -as [string])
        if (-not [string]::IsNullOrWhiteSpace($headText)) {
            $commit = $headText.Trim()
        }
    }
} catch {
    Write-Verbose "读取 git 提交号失败：$($_.Exception.Message)"
}

$configLower = $config.ToLowerInvariant()
$logFile = Join-Path $runPaths.logs ('studio-b1b-' + $configLower + '-' + $RunId + '.log')
$trxFile = Join-Path $runPaths.trx ('studio-b1b-' + $configLower + '.trx')

$runInfoData = [ordered]@{
    schemaVersion = 1
    entry = 'tests/StudioB1b/Run-StudioB1b.ps1'
    planOnly = [bool]$PlanOnly
    runId = $RunId
    branch = $branchName
    branchSlug = $branchSlug
    branchKey = $branchKey
    repoRoot = $repo
    repoPathHash = $repoHash
    commit = $commit
    configuration = $config
    filter = $Filter
    startedAt = (Get-Date).ToString('o')
    processId = $PID
    paths = [ordered]@{
        workRoot = $workRootFull
        runRoot = $runRoot
        temp = $runPaths.temp
        dotnetHome = $runPaths.dotnetHome
        nugetScratch = $runPaths.nugetScratch
        nugetHttp = $runPaths.nugetHttp
        nugetPackages = $nugetPackagesFull
        artifacts = $runPaths.artifacts
        trx = $runPaths.trx
        logs = $runPaths.logs
        shots = $runPaths.shots
        logFile = $logFile
        trxFile = $trxFile
        runInfo = $runPaths.runInfo
    }
}
$runInfoData | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $runPaths.runInfo -Encoding utf8

if ($PlanOnly) {
    Write-Host "StudioB1b PlanOnly（仅校验路径并生成运行目录与 run.json；不恢复明文、不调用 dotnet、不构建、不测试、不启动 WPF）："
    Write-Host "  分支：$branchName（分支键 $branchKey）"
    Write-Host "  运行根：$runRoot"
    Write-Host "  临时目录：$($runPaths.temp)"
    Write-Host "  截图目录：$($runPaths.shots)"
    Write-Host "  TRX 目录：$($runPaths.trx)"
    Write-Host "  日志文件：$logFile"
    Write-Host "  运行元数据：$($runPaths.runInfo)"
    return
}

# 以下环境变量仅作用于本脚本进程及其子进程（dotnet/VSTest/testhost），运行结束自动失效。
$env:TEMP = $runPaths.temp
$env:TMP = $runPaths.temp
$env:DOTNET_CLI_HOME = $runPaths.dotnetHome
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'
$env:DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE = '1'
$env:NUGET_SCRATCH = $runPaths.nugetScratch
$env:NUGET_HTTP_CACHE_PATH = $runPaths.nugetHttp
$env:NUGET_PACKAGES = $nugetPackagesFull
# 测试进程据此把临时文件、截图落到本次运行根，而不是任何固定共享目录。
$env:VEYORA_STUDIO_TEST_RUN_ROOT = $runRoot
$env:VEYORA_STUDIO_TEST_RUN_ID = $RunId
$env:VEYORA_STUDIO_TEST_BRANCH = $branchName
# 覆盖旧父进程可能继承的环境（不依赖用户级配置）：显式禁止 dotnet CLI 自动把全局工具目录追加进用户 PATH。
$env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
if ($env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH -ne 'false') {
    throw '无法禁用 DOTNET_ADD_GLOBAL_TOOLS_TO_PATH，已中止以避免修改 PATH。'
}

$testArgs = @(
    'test', $project,
    '-c', $config,
    '-p:Platform=x64',
    '--artifacts-path', $runPaths.artifacts,
    '--results-directory', $runPaths.trx,
    '--logger', 'console;verbosity=normal',
    '--logger', ('trx;LogFileName=studio-b1b-' + $configLower + '.trx')
)
if (-not [string]::IsNullOrWhiteSpace($Filter)) {
    $testArgs += @('--filter', $Filter)
}

$writer = 'E:\HermesWorkMemory\tools\TsafeWriter.exe'

# 真实执行前读取注册表原始 PATH 指纹（只读、DoNotExpandEnvironmentNames、不展开、不打印原值、不写注册表）。
$pathGuardBefore = $null
try {
    $pathGuardBefore = Get-RegistryPathSnapshot
} catch {
    throw "PATH 自检失败：无法读取运行前用户/机器注册表原始 PATH（未执行任何 dotnet 调用）：$($_.Exception.Message)"
}

$pathGuardAfter = $null
$pathGuardChangedScopes = @()
$pathGuardCompareError = $null
$primaryFailure = $null
$outcome = 'unknown'
$errorMessage = $null
$code = $null
$scanStudio = $null
$scanTests = $null

try {
    # 明文核验工具缺失时明确 fail-fast：不伪装扫描成功，不误报密文，也不放松交付门禁。
    if (-not (Test-Path -LiteralPath $writer -PathType Leaf)) {
        $outcome = 'plaintext-tool-missing'
        $errorMessage = "缺少明文核验工具 TsafeWriter.exe：$writer；交付门禁要求构建前恢复明文并在构建后扫描，已中止本次真实执行。"
        throw $errorMessage
    }

    # 手写源码可能被透明加密工具写成密文，编译前先恢复本工作树自有目录明文，避免 CS2015。
    & $writer restore-all $studioDir | Out-Host
    & $writer restore-all $testsDir | Out-Host

    & dotnet @testArgs 2>&1 | Tee-Object -FilePath $logFile
    $code = $LASTEXITCODE

    # 构建生成物与手写源码一律明文复核（仅本工作树自有目录，不触碰公共工程、其他工作树及老仓）。
    & $writer restore-all $studioDir | Out-Host
    & $writer restore-all $testsDir | Out-Host
    & $writer scan $studioDir | Out-Host
    $scanStudio = $LASTEXITCODE
    & $writer scan $testsDir | Out-Host
    $scanTests = $LASTEXITCODE

    if ($code -eq 0) {
        if ($null -eq $scanStudio -or $null -eq $scanTests) {
            $outcome = 'plaintext-scan-error'
            $errorMessage = "明文复核未完成：扫描退出码缺失（Studio=$scanStudio Tests=$scanTests），拒绝放行。"
            throw $errorMessage
        }

        if ($scanStudio -ne 0 -or $scanTests -ne 0) {
            $outcome = 'plaintext-scan-failed'
            $errorMessage = "StudioB1b 明文复核失败：Studio=$scanStudio Tests=$scanTests"
            throw $errorMessage
        }

        $outcome = 'passed'
    } else {
        $outcome = 'failed'
        $errorMessage = "StudioB1b 测试失败（退出码 $code），日志：$logFile；运行根：$runRoot"
        throw $errorMessage
    }
} catch {
    $primaryFailure = $_
} finally {
    # 无论测试成功或任何失败退出，都复核运行前后用户/机器注册表原始 PATH 是否变化。
    try {
        $pathGuardAfter = Get-RegistryPathSnapshot
        $pathGuardChangedScopes = @(Get-ChangedRegistryPathScopes -Before $pathGuardBefore -After $pathGuardAfter)
    } catch {
        $pathGuardCompareError = $_
    }
}

$pathGuardPassed = ($null -eq $pathGuardCompareError) -and ($pathGuardChangedScopes.Count -eq 0)
$pathGuardSummary = [ordered]@{
    method = 'RegistryKey.GetValue(DoNotExpandEnvironmentNames)'
    userPathUnchanged = ($null -eq $pathGuardCompareError -and ($pathGuardChangedScopes -notcontains 'User'))
    machinePathUnchanged = ($null -eq $pathGuardCompareError -and ($pathGuardChangedScopes -notcontains 'Machine'))
}

$pathGuardFailureMessage = $null
if ($null -ne $pathGuardCompareError) {
    $pathGuardFailureMessage = "PATH 自检失败：无法读取运行后用户/机器注册表原始 PATH：$($pathGuardCompareError.Exception.Message)"
} elseif ($pathGuardChangedScopes.Count -gt 0) {
    $pathGuardFailureMessage = "PATH 自检失败：运行前后 $($pathGuardChangedScopes -join '、') 注册表原始 PATH 发生变化（未打印原值，未写入注册表）。"
}

if ($null -ne $pathGuardFailureMessage) {
    $outcome = 'path-guard-failed'
    if ($null -ne $primaryFailure) {
        $errorMessage = "$pathGuardFailureMessage 原始异常：$($primaryFailure.Exception.Message)"
    } else {
        $errorMessage = $pathGuardFailureMessage
    }
} elseif ($null -ne $primaryFailure) {
    if ([string]::IsNullOrWhiteSpace($errorMessage)) {
        $errorMessage = $primaryFailure.Exception.Message
    }
    if ($outcome -eq 'unknown') {
        $outcome = 'failed'
    }
} elseif (-not $pathGuardPassed) {
    $outcome = 'path-guard-failed'
    $errorMessage = 'PATH 自检失败：未能确认注册表原始 PATH 未变化。'
}

$runInfoData['finishedAt'] = (Get-Date).ToString('o')
if ($null -ne $code) { $runInfoData['dotnetExitCode'] = $code }
if ($null -ne $scanStudio) { $runInfoData['scanStudioExitCode'] = $scanStudio }
if ($null -ne $scanTests) { $runInfoData['scanTestsExitCode'] = $scanTests }
$runInfoData['outcome'] = $outcome
$runInfoData['pathGuard'] = $pathGuardSummary
if (-not [string]::IsNullOrWhiteSpace($errorMessage)) {
    $runInfoData['error'] = $errorMessage
}
$runInfoData | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $runPaths.runInfo -Encoding utf8

if ($null -ne $pathGuardFailureMessage) {
    if ($null -ne $primaryFailure) {
        $wrapped = [System.InvalidOperationException]::new($errorMessage, $primaryFailure.Exception)
        $wrapped.Data['PathGuardFailure'] = $pathGuardFailureMessage
        $wrapped.Data['OriginalError'] = $primaryFailure.Exception.Message
        throw $wrapped
    }
    throw $errorMessage
}

if ($null -ne $primaryFailure) {
    throw $primaryFailure
}

if (-not $pathGuardPassed) {
    throw $errorMessage
}

Write-Host "StudioB1b 测试通过。日志：$logFile"
Write-Host "PATH 自检通过：运行前后用户/机器注册表原始 PATH 未发生变化（未打印原值、未写注册表）。"
Write-Host "运行根：$runRoot"
Write-Host "截图目录：$($runPaths.shots)"
Write-Host "TRX 目录：$($runPaths.trx)"
Write-Host "运行元数据：$($runPaths.runInfo)"
Write-Host "说明：StudioB1b.Tests.csproj 为独立测试工程，未纳入 Veyora.sln；全仓库 12 个工程（10 生产 + Veyora.Tests + LegacyRvMigrator）数量不变，但全量回归须额外执行本入口，避免漏跑 Studio 首批测试。"
