[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^LS[A-F0-9]{12}$')][string]$Machine,
    [Parameter(Mandatory)][ValidatePattern('^[a-zA-Z0-9_-]+$')][string]$BuildId
)
$ErrorActionPreference='Stop'
. "$PSScriptRoot\LabHardware.ps1"
. "$PSScriptRoot\LabResult.ps1"
$work=Join-Path $workspace "artifacts\$Machine"
$release=Join-Path $workspace "artifacts\build-$BuildId\release"
Assert-LocalFile "$work\attempt.lock"
$attempt=[IO.File]::ReadAllText("$work\attempt.lock")
if ($attempt -cnotmatch '^([a-f0-9]{32}) ([A-F0-9]{64})$') { throw 'Invalid run reservation' }
$id=$Matches[1]
$expected=$Matches[2]
$actual=(Get-FileHash -LiteralPath "$release\LocalSweep-1.0.0-win-x64.msi").Hash
$manifest=Get-Content -LiteralPath "$release\manifest.json" -Raw | ConvertFrom-Json
Assert-LocalFile "$work\$id.log"
$lines=@(Get-Content -LiteralPath "$work\$id.log")
if ($expected -cne $actual -or $manifest.version -cne '1.0.0' -or
    !(Test-LabReceipt $lines $Machine $id $actual $manifest.productCode)) {
    throw 'Incomplete or mismatched result. Inspect the serial log, do not retry.'
}
Write-Output "PASS $Machine $id Server 2025 evaluation / MSI $actual / verified recycle and restore"
