#Requires -Version 7
$ErrorActionPreference = 'Stop'
# 覆盖旧父进程可能继承的环境（不依赖用户级配置）：显式禁止 dotnet CLI 自动把全局工具目录追加进用户 PATH。
$env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
if ($env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH -ne 'false') { throw '无法禁用 DOTNET_ADD_GLOBAL_TOOLS_TO_PATH，已中止以避免修改 PATH。' }
$previous = $env:VEYORA_SHOWCASE
$previousTemp = $env:TEMP
$previousTmp = $env:TMP
try {
    $env:VEYORA_SHOWCASE = '1'
    $env:TEMP = $env:TMP = 'E:\jst\6418-bot-work\phase2-evidence'
    New-Item -ItemType Directory -Force -Path $env:TEMP | Out-Null
    $project = Join-Path $PSScriptRoot '..\..\Veyora.Tests.csproj'
    dotnet test $project -p:Platform=x64 --filter 'FullyQualifiedName~Phase2VerificationTests.ShowcaseAndDataLinkDialog' --results-directory $env:TEMP
    if ($LASTEXITCODE) { throw "Showcase exited with code $LASTEXITCODE" }
}
finally {
    $env:VEYORA_SHOWCASE = $previous
    $env:TEMP = $previousTemp
    $env:TMP = $previousTmp
}
