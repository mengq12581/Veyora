$ErrorActionPreference = 'Stop'
# 覆盖旧父进程可能继承的环境（不依赖用户级配置）：显式禁止 dotnet CLI 自动把全局工具目录追加进用户 PATH。
$env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
if ($env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH -ne 'false') { throw '无法禁用 DOTNET_ADD_GLOBAL_TOOLS_TO_PATH，已中止以避免修改 PATH。' }
# 重定向到文件时按 UTF-8 输出，保证验收日志中文可读（默认会随系统代码页输出 GBK）。
[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)
$repo = Split-Path $PSScriptRoot
$work = 'E:\jst\6418-bot-work'
$evidence = "$work\phase3-evidence"
$env:TEMP = $env:TMP = "$work\tmp\quick-accept"
$env:DOTNET_CLI_HOME = "$work\dotnet-home"
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'
$env:NUGET_HTTP_CACHE_PATH = "$work\nuget-http"
$env:NUGET_SCRATCH = $env:TEMP
$env:NUGET_PACKAGES = "$work\nuget-packages"
$env:DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE = '1'
New-Item -ItemType Directory -Force $env:TEMP,$evidence | Out-Null
function Build-VeyoraRelease {
    $projects = @(Get-ChildItem "$repo\src","$repo\tests","$repo\tools" -Filter *.csproj -Recurse)
    $missing = @($projects | Where-Object { !(Test-Path "$($_.DirectoryName)\obj\project.assets.json") })
    if ($missing.Count -gt 0) {
        dotnet restore "$repo\Veyora.sln" -p:Platform=x64 | Out-Host
        if ($LASTEXITCODE) { throw '依赖还原失败。' }
    }
    dotnet build "$repo\Veyora.sln" --no-restore -c Release -p:Platform=x64 -warnaserror | Out-Host
    if ($LASTEXITCODE) { throw '编译失败，请查看上方错误。' }
    # VS Rebuild 可能把自动生成的 AssemblyInfo / WPF .g.cs 写为密文。
    $writer = 'E:\HermesWorkMemory\tools\TsafeWriter.exe'
    foreach ($project in $projects) {
        $obj = Join-Path $project.DirectoryName 'obj'
        if (!(Test-Path $obj)) { continue }
        $encrypted = @(& $writer scan $obj)
        if ($LASTEXITCODE -notin 0,3) { throw "生成文件扫描失败 $obj 退出码 $LASTEXITCODE" }
        if ($LASTEXITCODE -eq 3 -or $encrypted.Count) {
            & $writer restore-all $obj --ext .cs | Out-Host
            if ($LASTEXITCODE) { throw "生成文件明文恢复失败 $obj" }
        }
    }
}
function Get-VeyoraExecutable([string]$Name) {
    $project = "$repo\src\Veyora.$Name.Wpf"
    $exe = "$project\bin\x64\Release\net48\Veyora.$Name.Wpf.exe"
    # 每个独立入口都先增量构建，旧的发布文件不能掩盖源码更新或编译失败。
    Build-VeyoraRelease
    if (!(Test-Path $exe -PathType Leaf)) { throw "未生成目标程序 $exe" }
    return $exe
}
if (-not ('VeyoraPreviewWindowHelper' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

public static class VeyoraPreviewWindowHelper
{
    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    private const uint WmClose = 0x0010;

    public sealed class WindowInfo
    {
        public IntPtr Handle { get; set; }
        public string ClassName { get; set; }
        public string Title { get; set; }
    }

    public static List<WindowInfo> GetVisibleWpfWindows(int pid)
    {
        var results = new List<WindowInfo>();
        uint targetPid = (uint)pid;
        EnumWindows((hWnd, lParam) =>
        {
            uint windowPid;
            GetWindowThreadProcessId(hWnd, out windowPid);
            if (windowPid != targetPid || !IsWindowVisible(hWnd))
            {
                return true;
            }

            var classBuilder = new StringBuilder(256);
            GetClassName(hWnd, classBuilder, classBuilder.Capacity);
            string className = classBuilder.ToString();
            if (!className.StartsWith("HwndWrapper[", StringComparison.Ordinal))
            {
                return true;
            }

            var titleBuilder = new StringBuilder(512);
            GetWindowText(hWnd, titleBuilder, titleBuilder.Capacity);
            results.Add(new WindowInfo
            {
                Handle = hWnd,
                ClassName = className,
                Title = titleBuilder.ToString()
            });
            return true;
        }, IntPtr.Zero);
        return results;
    }

    public static void RequestClose(IntPtr hWnd)
    {
        if (hWnd != IntPtr.Zero)
        {
            PostMessage(hWnd, WmClose, IntPtr.Zero, IntPtr.Zero);
        }
    }
}
'@
}

function Start-VeyoraPreview($Exe,$Options,$Ready,[bool]$Verify) {
    $start = @{FilePath=$Exe; WorkingDirectory=(Split-Path $Exe); PassThru=$true}
    if ($Options) { $start.ArgumentList = $Options }
    if ($Verify) { $start.WindowStyle = 'Minimized' }
    $app = Start-Process @start
    if (!$Verify) { return }
    $readyHwnd = [IntPtr]::Zero
    $lastTitle = ''
    try {
        $timer = [Diagnostics.Stopwatch]::StartNew()
        do {
            Start-Sleep -Milliseconds 150
            $app.Refresh()
            if ($app.HasExited) { throw "程序提前退出，退出码 $($app.ExitCode)" }
            # 绕开 Windows 输入法叠加窗（如 UAC_InputIndicatorOverlayWnd）抢占 Process.MainWindowHandle 导致的空标题与假关窗超时。
            $wpfWindows = [VeyoraPreviewWindowHelper]::GetVisibleWpfWindows($app.Id)
            foreach ($win in $wpfWindows) {
                if (![string]::IsNullOrEmpty($win.Title)) { $lastTitle = $win.Title }
                if ($win.Title -match $Ready -and $app.Responding) {
                    $readyHwnd = $win.Handle
                    Write-Host "通过  $($win.Title)"
                    return
                }
            }
            if ($app.MainWindowHandle -and $app.MainWindowTitle -match $Ready -and $app.Responding) {
                $readyHwnd = $app.MainWindowHandle
                Write-Host "通过  $($app.MainWindowTitle)"
                return
            }
        } while ($timer.Elapsed.TotalSeconds -lt 25)
        throw "等待就绪超时 $lastTitle"
    } finally {
        if (!$app.HasExited) {
            if ($readyHwnd -ne [IntPtr]::Zero) {
                [VeyoraPreviewWindowHelper]::RequestClose($readyHwnd)
            } else {
                $remaining = [VeyoraPreviewWindowHelper]::GetVisibleWpfWindows($app.Id)
                if ($remaining.Count -gt 0) {
                    foreach ($win in $remaining) { [VeyoraPreviewWindowHelper]::RequestClose($win.Handle) }
                } else {
                    [void]$app.CloseMainWindow()
                }
            }
            if (!$app.WaitForExit(8000)) {
                try { $app.Kill() } catch { Write-Warning "强杀超时预览进程失败：$($_.Exception.Message)" }
                throw "预览进程未正常退出 $($app.Id)"
            }
            if ($app.ExitCode) { throw "预览进程退出异常 $($app.ExitCode)" }
        }
        $app.Dispose()
    }
}
