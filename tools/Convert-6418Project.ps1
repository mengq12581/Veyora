<#
.SYNOPSIS
    6418 独立离线工程转换入口：把已有的 6418 工程（*.rvproj.json）另存为 Veyora 单文件工程包（.VY）。

.DESCRIPTION
    本脚本供 6418 用户双击 tools\Convert-6418Project.cmd 后按中文提示选择源工程与另存位置，
    也支持同一逻辑的非交互参数调用，便于自动化测试。

    转换逻辑全部复用仓库内已编译的受信任程序集，不在脚本里自写 ZIP 或 JSON 迁移：
      1. 通过 Veyora.Platform.Projects.ProjectSession<StationData> 打开 *.rvproj.json（只读来源）；
      2. 打开与另存时均装配 Station6418ProjectPackageExtension 做 6418 工站字段校验；
      3. 在内存中经 ProjectSession.UpgradeToNodeIdentity + Station6418ProjectReferenceExtension
         完成节点永久 ID 升级与工站引用迁移；
      4. 通过 ProjectSession.SaveAs 写出 .VY（由平台打包器收集被引用模型/标定资源并原子落盘）；
      5. 在临时暂存文件上先完成重新打开自检（校验清单、摘要、资源与工站扩展），全部通过后才落到目标路径。

    安全边界：
      - 默认不覆盖任何已有文件；交互模式覆盖前必须二次确认（默认「否」）；非交互模式必须显式传 -Overwrite。
      - 取消不写；失败不改变源文件，也不改变任何已存在的目标文件。
      - 旧 .RV 工程只能先经既有隔离迁移工具 tools\Veyora.LegacyRvMigrator 转为 *.rvproj.json；
        本入口绝不读取或反序列化 .RV。
      - 必须使用 PowerShell 7（pwsh），不使用 Windows PowerShell 5.1。

.PARAMETER InputPath
    源 6418 工程文件完整路径或相对路径（扩展名必须为 *.rvproj.json）。交互模式下省略则弹出文件选择框。

.PARAMETER OutputPath
    输出 Veyora 单文件工程包路径（扩展名 .VY，大小写不敏感；省略扩展名时自动补 .VY）。
    交互模式下省略则弹出「另存为」对话框。

.PARAMETER Overwrite
    非交互模式下显式允许覆盖已存在的目标文件。不传时若目标已存在则直接失败且不写任何文件。

.PARAMETER NonInteractive
    强制非交互：不得弹出任何对话框或等待按键；必须同时提供 -InputPath 与 -OutputPath。

.PARAMETER AssemblyDirectory
    可选。指定受信任平台与 6418 程序集所在目录；省略时自动在仓库已编译输出中查找（优先 Release）。

.EXAMPLE
    .\tools\Convert-6418Project.cmd
    双击运行：弹出中文文件对话框，选择 6418 的 *.rvproj.json，再选择另存 .VY 的位置。

.EXAMPLE
    .\tools\Convert-6418Project.cmd -InputPath 'D:\工程\6418-demo.rvproj.json' -OutputPath 'D:\交付\6418-demo.VY'
    非交互转换；目标已存在时失败且不覆盖，源文件保持只读不变。

.NOTES
    退出码：0 成功；1 失败（源/目标/校验/IO 错误）；2 用户取消（未写入任何文件）。
#>
#Requires -Version 7.0

[CmdletBinding()]
param(
    [Alias('Input', 'Source')]
    [string]$InputPath,

    [Alias('Output', 'Destination')]
    [string]$OutputPath,

    [switch]$Overwrite,

    [switch]$NonInteractive,

    [string]$AssemblyDirectory
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$utf8NoBom = [System.Text.UTF8Encoding]::new($false)
[Console]::OutputEncoding = $utf8NoBom
$OutputEncoding = $utf8NoBom

$script:LoadedAssemblyDirectory = $null

function Write-Title {
    param([string]$Text)
    Write-Host ''
    Write-Host "== $Text ==" -ForegroundColor Cyan
}

function Write-Step {
    param([string]$Text)
    Write-Host "  $Text"
}

function Write-SuccessBox {
    param([string]$Text)
    Write-Host "[成功] $Text" -ForegroundColor Green
}

function Write-FailureBox {
    param([string]$Text)
    Write-Host "[失败] $Text" -ForegroundColor Red
}

function Write-CancelBox {
    param([string]$Text)
    Write-Host "[已取消] $Text" -ForegroundColor Yellow
}

function Add-WinFormsTypes {
    try {
        Add-Type -AssemblyName System.Windows.Forms
    } catch {
        throw '无法加载 Windows 文件对话框组件（System.Windows.Forms）。请改用非交互参数 -InputPath / -OutputPath 运行。原因：' + $_.Exception.Message
    }
}

function Select-6418SourceFile {
    Add-WinFormsTypes
    $dialog = [System.Windows.Forms.OpenFileDialog]::new()
    try {
        $dialog.Title = '选择要转换的 6418 工程文件（*.rvproj.json）'
        $dialog.Filter = '6418 工程文件 (*.rvproj.json)|*.rvproj.json|所有文件 (*.*)|*.*'
        $dialog.CheckFileExists = $true
        $dialog.CheckPathExists = $true
        $dialog.Multiselect = $false
        $dialog.RestoreDirectory = $true
        if ($dialog.ShowDialog() -eq [System.Windows.Forms.DialogResult]::OK) {
            return $dialog.FileName
        }
        return $null
    } finally {
        $dialog.Dispose()
    }
}

function Select-6418TargetFile {
    param([string]$SourceFullPath)
    Add-WinFormsTypes
    $sourceDir = [System.IO.Path]::GetDirectoryName($SourceFullPath)
    $sourceName = [System.IO.Path]::GetFileName($SourceFullPath)
    $baseName = $sourceName
    if ($baseName.EndsWith('.rvproj.json', [System.StringComparison]::OrdinalIgnoreCase)) {
        $baseName = $baseName.Substring(0, $baseName.Length - '.rvproj.json'.Length)
    }
    $dialog = [System.Windows.Forms.SaveFileDialog]::new()
    try {
        $dialog.Title = '选择另存为 Veyora 单文件工程包（.VY）的位置'
        $dialog.Filter = 'Veyora 单文件工程包 (*.VY)|*.VY'
        $dialog.DefaultExt = 'VY'
        $dialog.AddExtension = $true
        # 关闭系统默认覆盖提示，改由本工具用中文二次确认（默认不覆盖）。
        $dialog.OverwritePrompt = $false
        $dialog.RestoreDirectory = $true
        $dialog.InitialDirectory = $sourceDir
        $dialog.FileName = $baseName + '.VY'
        if ($dialog.ShowDialog() -eq [System.Windows.Forms.DialogResult]::OK) {
            return $dialog.FileName
        }
        return $null
    } finally {
        $dialog.Dispose()
    }
}

function Confirm-6418Overwrite {
    param([string]$TargetFullPath)
    Add-WinFormsTypes
    $message = "目标文件已存在：`r`n$TargetFullPath`r`n`r`n是否覆盖该文件？`r`n`r`n选择「否」（默认）不会写入任何文件，原目标文件保持不变。"
    $result = [System.Windows.Forms.MessageBox]::Show(
        $message,
        '确认覆盖已有 .VY 文件',
        [System.Windows.Forms.MessageBoxButtons]::YesNo,
        [System.Windows.Forms.MessageBoxIcon]::Warning,
        [System.Windows.Forms.MessageBoxDefaultButton]::Button2)
    return $result -eq [System.Windows.Forms.DialogResult]::Yes
}

function Resolve-6418SourcePath {
    param([string]$Path)
    if ([string]::IsNullOrWhiteSpace($Path)) {
        throw '未指定源工程文件路径。'
    }
    $trimmed = $Path.Trim().Trim('"')
    try {
        $full = [System.IO.Path]::GetFullPath($trimmed)
    } catch {
        throw "源工程路径无效：$Path"
    }
    if ([System.IO.Directory]::Exists($full)) {
        throw "源路径是文件夹，请选择 6418 工程文件（*.rvproj.json）：$full"
    }
    if (-not [System.IO.File]::Exists($full)) {
        throw "找不到源工程文件：$full"
    }
    if ($full.EndsWith('.rv', [System.StringComparison]::OrdinalIgnoreCase)) {
        throw "旧 .RV 工程不能由本入口直接读取。请先使用既有隔离迁移工具 tools\Veyora.LegacyRvMigrator 将 .RV 转换为 .rvproj.json 后，再用本工具另存为 .VY。源文件：$full"
    }
    if (-not $full.EndsWith('.rvproj.json', [System.StringComparison]::OrdinalIgnoreCase)) {
        throw "仅支持 6418 工程文件（*.rvproj.json）：$full"
    }
    return $full
}

function Resolve-6418OutputPath {
    param([string]$Path, [string]$SourceFullPath)
    if ([string]::IsNullOrWhiteSpace($Path)) {
        throw '未指定输出 .VY 文件路径。'
    }
    $trimmed = $Path.Trim().Trim('"')
    $extension = [System.IO.Path]::GetExtension($trimmed)
    if ([string]::IsNullOrEmpty($extension)) {
        $trimmed += '.VY'
    }
    try {
        $full = [System.IO.Path]::GetFullPath($trimmed)
    } catch {
        throw "输出路径无效：$Path"
    }
    if (-not $full.EndsWith('.vy', [System.StringComparison]::OrdinalIgnoreCase)) {
        throw "输出文件必须以 .VY 结尾（Veyora 单文件工程包）：$full"
    }
    if ([System.IO.Directory]::Exists($full)) {
        throw "输出路径是一个文件夹，请指定 .VY 文件路径：$full"
    }
    if ([string]::Equals($full, $SourceFullPath, [System.StringComparison]::OrdinalIgnoreCase)) {
        throw '输出路径不能与源工程文件相同，必须另存为新文件。'
    }
    $directory = [System.IO.Path]::GetDirectoryName($full)
    if ([string]::IsNullOrEmpty($directory) -or -not [System.IO.Directory]::Exists($directory)) {
        throw "输出目录不存在：$directory。请先确认输出目录存在后再另存。"
    }
    return $full
}

function Resolve-6418AssemblyDirectory {
    param([string]$RequestedDirectory)
    $requiredFiles = @(
        'Newtonsoft.Json.dll',
        'Veyora.Core.dll',
        'Veyora.Flow.dll',
        'Veyora.Platform.dll',
        'Veyora.Station6418.Domain.dll'
    )
    $candidates = @()
    if (-not [string]::IsNullOrWhiteSpace($RequestedDirectory)) {
        $candidates += $RequestedDirectory
    } else {
        $repoRoot = Split-Path -Parent $PSScriptRoot
        $candidates += @(
            (Join-Path $repoRoot 'src\Veyora.Station6418.Wpf\bin\x64\Release\net48'),
            (Join-Path $repoRoot 'src\Veyora.Station6418.Domain\bin\x64\Release\net48'),
            (Join-Path $repoRoot 'tests\Veyora.Tests\bin\x64\Release\net48'),
            (Join-Path $repoRoot 'src\Veyora.Station6418.Wpf\bin\x64\Debug\net48'),
            (Join-Path $repoRoot 'src\Veyora.Station6418.Domain\bin\x64\Debug\net48'),
            (Join-Path $repoRoot 'tests\Veyora.Tests\bin\x64\Debug\net48')
        )
    }

    $missingReport = New-Object System.Collections.Generic.List[string]
    foreach ($candidate in $candidates) {
        if ([string]::IsNullOrWhiteSpace($candidate)) {
            continue
        }
        $fullDirectory = [System.IO.Path]::GetFullPath($candidate)
        if (-not [System.IO.Directory]::Exists($fullDirectory)) {
            $missingReport.Add("目录不存在：$fullDirectory")
            continue
        }
        $missing = @()
        foreach ($file in $requiredFiles) {
            if (-not [System.IO.File]::Exists((Join-Path $fullDirectory $file))) {
                $missing += $file
            }
        }
        if ($missing.Count -eq 0) {
            return $fullDirectory
        }
        $missingReport.Add("缺少程序集（$($missing -join '、')）：$fullDirectory")
    }

    throw ("未找到可用的 Veyora 平台与 6418 已编译程序集。请先在仓库根目录完成受信任的 Release 构建（x64），或通过 -AssemblyDirectory 指定受信任程序集目录。" + `
        "`r`n已检查位置：`r`n  " + ($missingReport -join "`r`n  "))
}

function Initialize-6418AssemblyResolver {
    # 程序集解析回调必须是纯 .NET 编译代码：若用 PowerShell 脚本块，回调里的 cmdlet（Join-Path/Test-Path）
    # 会再次触发 PowerShell 本地化资源程序集解析，形成递归并栈溢出。
    if ($null -ne ('VeyoraConvertAssemblyResolver' -as [type])) {
        return
    }
    Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;

public static class VeyoraConvertAssemblyResolver
{
    private static readonly object Sync = new object();
    private static readonly HashSet<string> InProgress = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    private static string _directory;
    private static bool _subscribed;

    public static void Register(string directory)
    {
        lock (Sync)
        {
            _directory = directory;
            if (!_subscribed)
            {
                AppDomain.CurrentDomain.AssemblyResolve += OnResolve;
                _subscribed = true;
            }
        }
    }

    private static Assembly OnResolve(object sender, ResolveEventArgs args)
    {
        try
        {
            string directory;
            lock (Sync)
            {
                directory = _directory;
            }
            if (string.IsNullOrEmpty(directory) || string.IsNullOrEmpty(args.Name))
            {
                return null;
            }
            AssemblyName name;
            try
            {
                name = new AssemblyName(args.Name);
            }
            catch
            {
                return null;
            }
            string simple = name.Name;
            if (string.IsNullOrEmpty(simple)
                || simple.EndsWith(".resources", StringComparison.OrdinalIgnoreCase)
                || simple.EndsWith(".ni", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
            lock (Sync)
            {
                if (!InProgress.Add(simple))
                {
                    return null;
                }
            }
            try
            {
                string candidate = Path.Combine(directory, simple + ".dll");
                if (File.Exists(candidate))
                {
                    return Assembly.LoadFrom(candidate);
                }
                return null;
            }
            finally
            {
                lock (Sync)
                {
                    InProgress.Remove(simple);
                }
            }
        }
        catch
        {
            return null;
        }
    }
}
'@
}

function Import-6418TrustedAssemblies {
    param([string]$Directory)
    if ($null -ne $script:LoadedAssemblyDirectory -and [string]::Equals($script:LoadedAssemblyDirectory, $Directory, [System.StringComparison]::OrdinalIgnoreCase)) {
        return
    }
    $script:LoadedAssemblyDirectory = $Directory
    Initialize-6418AssemblyResolver
    [VeyoraConvertAssemblyResolver]::Register($Directory)

    $loadOrder = @(
        'Newtonsoft.Json.dll',
        'Veyora.Core.dll',
        'Veyora.Flow.dll',
        'Veyora.Platform.dll',
        'Veyora.Station6418.Domain.dll'
    )
    foreach ($file in $loadOrder) {
        [void][System.Reflection.Assembly]::LoadFrom((Join-Path $Directory $file))
    }

    $platformAssembly = [System.Reflection.Assembly]::LoadFrom((Join-Path $Directory 'Veyora.Platform.dll'))
    $domainAssembly = [System.Reflection.Assembly]::LoadFrom((Join-Path $Directory 'Veyora.Station6418.Domain.dll'))
    $requiredTypes = @(
        @{ Assembly = $platformAssembly; Name = 'Veyora.Platform.Projects.ProjectSession`1' },
        @{ Assembly = $platformAssembly; Name = 'Veyora.Platform.Projects.VyPackageOptions' },
        @{ Assembly = $platformAssembly; Name = 'Veyora.Platform.Projects.IProjectPackageExtension' },
        @{ Assembly = $domainAssembly; Name = 'Veyora.Station6418.Domain.StationData' },
        @{ Assembly = $domainAssembly; Name = 'Veyora.Station6418.Domain.FlowAdapters.Station6418ProjectPackageExtension' },
        @{ Assembly = $domainAssembly; Name = 'Veyora.Station6418.Domain.FlowAdapters.Station6418ProjectReferenceExtension' }
    )
    foreach ($item in $requiredTypes) {
        if ($null -eq $item.Assembly.GetType($item.Name, $false)) {
            throw "受信任程序集版本不匹配：在 $Directory 中找不到类型 $($item.Name)。请重新构建平台与 6418 工程后再运行。"
        }
    }
}

function Get-6418DocumentSummary {
    param([object]$Document)
    $flowCount = 0
    $nodeCount = 0
    $recipeCount = 0
    if ($null -ne $Document -and $null -ne $Document.Flows) {
        $flowCount = @($Document.Flows).Count
        foreach ($flow in $Document.Flows) {
            if ($null -eq $flow -or $null -eq $flow.Nodes) {
                continue
            }
            $nodeCount += @([Veyora.Flow.FlowNodeIdentity]::WalkNodes($flow.Nodes)).Count
            if ($null -ne $flow.Station) {
                if ($null -ne $flow.Station.Recipe) {
                    $recipeCount++
                }
                if ($null -ne $flow.Station.OtherRecipes) {
                    $recipeCount += @($flow.Station.OtherRecipes).Count
                }
            }
        }
    }
    return [pscustomobject]@{
        FlowCount = $flowCount
        NodeCount = $nodeCount
        RecipeCount = $recipeCount
    }
}

function Convert-6418ProjectFile {
    param(
        [string]$SourceFullPath,
        [string]$TargetFullPath,
        [bool]$AllowOverwrite
    )

    $options = [Veyora.Platform.Projects.VyPackageOptions]::new()
    $packageExtensions = [Veyora.Platform.Projects.IProjectPackageExtension[]]@(
        [Veyora.Station6418.Domain.FlowAdapters.Station6418ProjectPackageExtension]::new()
    )
    $referenceExtensions = [Veyora.Flow.IProjectReferenceExtension[]]@(
        [Veyora.Station6418.Domain.FlowAdapters.Station6418ProjectReferenceExtension]::new()
    )

    $targetDirectory = [System.IO.Path]::GetDirectoryName($TargetFullPath)
    $targetName = [System.IO.Path]::GetFileName($TargetFullPath)
    # 先在目标目录的临时暂存文件上完成转换与重新打开自检，全部通过后才落到目标路径，
    # 保证任何失败都不改动已存在的目标文件，也不留下半成品。
    $stagePath = Join-Path $targetDirectory ($targetName + '.stage-' + [System.Guid]::NewGuid().ToString('N') + '.VY')
    $stageCommitted = $false
    $session = $null
    $verifySession = $null

    try {
        $session = [Veyora.Platform.Projects.ProjectSession[Veyora.Station6418.Domain.StationData]]::new($options, $packageExtensions)
        $opened = $session.Open($SourceFullPath)
        if (-not $opened.IsSuccess) {
            throw "打开源工程失败（$($opened.ErrorCode)）：$($opened.Message)"
        }

        $sourceSchemaVersion = $session.Document.SourceSchemaVersion
        $loadedSchemaVersion = $session.Document.SchemaVersion
        $upgraded = $session.UpgradeToNodeIdentity($referenceExtensions)
        if (-not $upgraded.IsSuccess) {
            throw "工站引用迁移/升级节点 ID 失败（$($upgraded.ErrorCode)）：$($upgraded.Message)"
        }
        if ($session.Document.SchemaVersion -ne [Veyora.Flow.ProjectJson]::NodeIdentitySchemaVersion) {
            throw "内部错误：升级后工程版本不是节点 ID 模式（schemaVersion 3），实际为 $($session.Document.SchemaVersion)。"
        }
        $summary = Get-6418DocumentSummary $session.Document

        $saved = $session.SaveAs($stagePath)
        if (-not $saved.IsSuccess) {
            throw "另存 Veyora 工程包失败（$($saved.ErrorCode)）：$($saved.Message)"
        }

        # 重新打开刚写出的 .VY：校验清单/摘要/资源完整性、布局与 6418 工站包扩展校验。
        $verifySession = [Veyora.Platform.Projects.ProjectSession[Veyora.Station6418.Domain.StationData]]::new($options, $packageExtensions)
        $verified = $verifySession.Open($stagePath)
        if (-not $verified.IsSuccess) {
            throw "转换后自检失败（$($verified.ErrorCode)）：$($verified.Message)"
        }
        if ($verifySession.Document.SchemaVersion -ne [Veyora.Flow.ProjectJson]::NodeIdentitySchemaVersion) {
            throw "转换后自检失败：工程包内工程版本不是 schemaVersion 3，实际为 $($verifySession.Document.SchemaVersion)。"
        }
        $resourceCount = 0
        if (-not [string]::IsNullOrWhiteSpace($verifySession.ResourceRoot) -and [System.IO.Directory]::Exists($verifySession.ResourceRoot)) {
            # 解压资源根下除工程正文（project.rvproj.json）以外的文件才是随包资源。
            $projectEntryName = [Veyora.Platform.Projects.ProjectPackageFormat]::ProjectEntryName
            $extractedFiles = @(Get-ChildItem -LiteralPath $verifySession.ResourceRoot -Recurse -File -ErrorAction Stop)
            $resourceCount = @($extractedFiles | Where-Object { -not [string]::Equals($_.Name, $projectEntryName, [System.StringComparison]::Ordinal) }).Count
        }
        $verifySession.Dispose()
        $verifySession = $null

        if ([System.IO.File]::Exists($TargetFullPath)) {
            if (-not $AllowOverwrite) {
                throw "目标文件已存在，默认不覆盖：$TargetFullPath。"
            }
            [System.IO.File]::Move($stagePath, $TargetFullPath, $true)
        } else {
            [System.IO.File]::Move($stagePath, $TargetFullPath)
        }
        $stageCommitted = $true

        $fileInfo = [System.IO.FileInfo]::new($TargetFullPath)
        $sha256 = (Get-FileHash -LiteralPath $TargetFullPath -Algorithm SHA256).Hash
        return [pscustomobject]@{
            SourceSchemaVersion = $sourceSchemaVersion
            LoadedSchemaVersion = $loadedSchemaVersion
            OutputSchemaVersion = [Veyora.Flow.ProjectJson]::NodeIdentitySchemaVersion
            FlowCount = $summary.FlowCount
            NodeCount = $summary.NodeCount
            RecipeCount = $summary.RecipeCount
            ResourceCount = $resourceCount
            PackageBytes = $fileInfo.Length
            Sha256 = $sha256
        }
    } finally {
        if ($null -ne $verifySession) {
            try { $verifySession.Dispose() } catch { }
        }
        if ($null -ne $session) {
            try { $session.Dispose() } catch { }
        }
        if (-not $stageCommitted -and [System.IO.File]::Exists($stagePath)) {
            try {
                [System.IO.File]::Delete($stagePath)
            } catch {
                Write-Host "  [提示] 暂存文件清理失败，请手动删除：$stagePath（$($_.Exception.Message)）" -ForegroundColor Yellow
            }
        }
    }
}

function Invoke-6418ConvertEntry {
    param(
        [string]$SourceParameter,
        [string]$TargetParameter,
        [bool]$OverwriteAllowed,
        [bool]$ForceNonInteractive,
        [string]$AssemblyOverride
    )

    if ($PSVersionTable.PSEdition -ne 'Core' -or $PSVersionTable.PSVersion.Major -lt 7) {
        throw '本工具必须使用 PowerShell 7（pwsh）运行，不支持 Windows PowerShell 5.1。'
    }

    $hasBothPaths = (-not [string]::IsNullOrWhiteSpace($SourceParameter)) -and (-not [string]::IsNullOrWhiteSpace($TargetParameter))
    $interactiveMode = (-not $ForceNonInteractive) -and (-not $hasBothPaths)

    if ($interactiveMode) {
        Write-Title '6418 工程转换为 Veyora 单文件工程包（.VY）'
        Write-Host '  本工具只读取已有的 6418 工程（*.rvproj.json），经 Veyora 平台会话与 6418 工站扩展校验后另存为 .VY。'
        Write-Host '  · 不修改原工程文件；默认不覆盖任何已有文件，覆盖前会再次确认（默认「否」）。'
        Write-Host '  · 选择「取消」不会写入任何文件；转换失败时源文件与已有目标文件都保持不变。'
        Write-Host '  · 旧 .RV 工程请先使用既有离线隔离迁移工具 tools\Veyora.LegacyRvMigrator 转为 .rvproj.json。'
    }

    if ($ForceNonInteractive -and (-not $hasBothPaths)) {
        throw '非交互模式必须同时提供 -InputPath 与 -OutputPath 参数。'
    }

    if ([string]::IsNullOrWhiteSpace($SourceParameter)) {
        Write-Step '请在弹出窗口中选择要转换的 6418 工程文件（*.rvproj.json）……'
        $SourceParameter = Select-6418SourceFile
        if ([string]::IsNullOrWhiteSpace($SourceParameter)) {
            Write-CancelBox '已取消选择源工程，未写入任何文件。'
            return 2
        }
    }

    $sourceFullPath = Resolve-6418SourcePath -Path $SourceParameter

    if ([string]::IsNullOrWhiteSpace($TargetParameter)) {
        Write-Step '请在弹出窗口中选择另存为 .VY 的位置……'
        $TargetParameter = Select-6418TargetFile -SourceFullPath $sourceFullPath
        if ([string]::IsNullOrWhiteSpace($TargetParameter)) {
            Write-CancelBox '已取消另存操作，未写入任何文件，原工程保持不变。'
            return 2
        }
    }

    $targetFullPath = Resolve-6418OutputPath -Path $TargetParameter -SourceFullPath $sourceFullPath

    $allowOverwrite = $OverwriteAllowed
    if ([System.IO.File]::Exists($targetFullPath)) {
        if ($OverwriteAllowed) {
            $allowOverwrite = $true
        } elseif ($interactiveMode) {
            if (Confirm-6418Overwrite -TargetFullPath $targetFullPath) {
                $allowOverwrite = $true
            } else {
                Write-CancelBox "已选择不覆盖，未写入任何文件；已有目标文件保持不变：$targetFullPath"
                return 2
            }
        } else {
            throw "目标文件已存在，默认不覆盖：$targetFullPath。确认需要覆盖时请显式添加 -Overwrite 参数。"
        }
    }

    $assemblyDir = Resolve-6418AssemblyDirectory -RequestedDirectory $AssemblyOverride
    Write-Step "使用受信任程序集目录：$assemblyDir"
    Import-6418TrustedAssemblies -Directory $assemblyDir

    Write-Step "源工程：$sourceFullPath"
    Write-Step "目标文件：$targetFullPath"
    $result = Convert-6418ProjectFile -SourceFullPath $sourceFullPath -TargetFullPath $targetFullPath -AllowOverwrite $allowOverwrite

    $sourceVersionText = "schemaVersion $($result.SourceSchemaVersion)"
    if ($result.SourceSchemaVersion -lt 3) {
        $sourceVersionText += '（已在内存升级为 schemaVersion 3，原件未改动）'
    }
    Write-SuccessBox '6418 工程已转换为 Veyora 单文件工程包（.VY）。'
    Write-Host "  源工程：$sourceFullPath"
    Write-Host "  源版本：$sourceVersionText"
    Write-Host "  输出：$targetFullPath"
    Write-Host "  输出内容：schemaVersion $($result.OutputSchemaVersion)（节点永久 ID 模式），流程 $($result.FlowCount) 个、节点 $($result.NodeCount) 个、工站配方 $($result.RecipeCount) 个、随包资源 $($result.ResourceCount) 个"
    Write-Host "  文件大小：$($result.PackageBytes) 字节"
    Write-Host "  SHA-256：$($result.Sha256)"
    Write-Host '  自检：已重新打开生成的 .VY，并通过清单/资源完整性与 6418 工站包扩展校验'
    return 0
}

$exitCode = 0
$hasBothPaths = (-not [string]::IsNullOrWhiteSpace($InputPath)) -and (-not [string]::IsNullOrWhiteSpace($OutputPath))
$interactiveMode = (-not $NonInteractive) -and (-not $hasBothPaths)

try {
    $exitCode = Invoke-6418ConvertEntry -SourceParameter $InputPath -TargetParameter $OutputPath -OverwriteAllowed ([bool]$Overwrite) -ForceNonInteractive ([bool]$NonInteractive) -AssemblyOverride $AssemblyDirectory
} catch {
    Write-FailureBox $_.Exception.Message
    if ($_.Exception.InnerException -and -not [string]::IsNullOrWhiteSpace($_.Exception.InnerException.Message)) {
        Write-Host "  详细信息：$($_.Exception.InnerException.Message)"
    }
    $exitCode = 1
} finally {
    # 由 Convert-6418Project.cmd 以无参数方式（双击）启动时，窗口停留交由 .cmd 统一处理，避免二次停顿。
    $launchedByCmd = -not [string]::IsNullOrEmpty([System.Environment]::GetEnvironmentVariable('VEYORA_CONVERT_LAUNCHED_BY_CMD'))
    if ($interactiveMode -and -not $launchedByCmd) {
        Write-Host ''
        try {
            [void](Read-Host '按回车键关闭窗口')
        } catch {
        }
    }
}
exit $exitCode
