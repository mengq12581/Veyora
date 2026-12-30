#Requires -Version 7
$ErrorActionPreference = 'Stop'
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
