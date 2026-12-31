param([switch]$CheckOnly)
. "$PSScriptRoot\AcceptanceEnvironment.ps1"
Start-VeyoraPreview (Get-VeyoraExecutable Studio) @() '.+' $CheckOnly.IsPresent
