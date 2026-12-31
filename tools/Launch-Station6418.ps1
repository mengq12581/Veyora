param([ValidateSet('products','carrier54','multi')][string]$Scenario='products',[switch]$CheckOnly)
. "$PSScriptRoot\AcceptanceEnvironment.ps1"
$exe = Get-VeyoraExecutable Station6418
$dual = $Scenario -eq 'carrier54'
$name = if ($dual) { 'carrier-54' } else { "6418-$Scenario" }
$project = "$work\golden-baseline\migrated-rvproj\$name.rvproj.json"
$samples = if ($dual) { 'E:\jst\6418\artifacts\本地验收\模拟图片' } else { 'E:\jst\6418\artifacts\screw-samples' }
$manifest = if ($Scenario -eq 'products') { "$samples\shift.tsv" } else { "$samples\good.tsv" }
$trace = "$work\acceptance-trace"
New-Item -ItemType Directory -Force $trace | Out-Null
$files = @($project,$manifest)
$options = @('--auto-load','--project',$project,'--trace-root',$trace,'--sample-root',$samples,'--manifest',$manifest)
if ($dual) {
    $files += "$samples\mixed.tsv"
    $options += @('--right-manifest',"$samples\mixed.tsv")
}
foreach ($file in $files) {
    if (!(Test-Path -LiteralPath $file -PathType Leaf)) { throw "缺少验收文件 $file" }
    if ($file.EndsWith('.tsv')) {
        foreach ($row in (Import-Csv -LiteralPath $file -Delimiter ([char]9))) {
            foreach ($image in $row.before,$row.after) {
                $path = [IO.Path]::GetFullPath($image,$samples)
                if (!(Test-Path -LiteralPath $path -PathType Leaf)) { throw "缺少样图 $path" }
            }
        }
    }
}
Start-VeyoraPreview $exe $options '已就绪' $CheckOnly.IsPresent
