[CmdletBinding()]
param(
    [switch]$Supplement,
    [switch]$Retest,
    [ValidatePattern('\A[A-F0-9]{64}\z')][string]$RetestApprovalHash,
    [Parameter(Mandatory)][ValidatePattern('^LS[A-F0-9]{12}$')][string]$Machine,
    [Parameter(Mandatory)][ValidatePattern('^[a-zA-Z0-9_-]+$')][string]$BuildId,
    [ValidatePattern('^[A-Za-z]:\\LocalSweepLab-[a-zA-Z0-9_-]+$')][string]$LabRoot
)
$ErrorActionPreference='Stop'
. "$PSScriptRoot\LabHardware.ps1"
. "$PSScriptRoot\LabResult.ps1"
$work=Join-Path $workspace "artifacts\$Machine"
$release=Join-Path $workspace "artifacts\build-$BuildId\release"
if ($LabRoot) {
    Confirm-ClientLab (Get-RegisteredLab) $LabRoot $Machine
    $work=Join-Path $LabRoot $Machine
}
if ($Retest) {
    if (!$LabRoot -or !$RetestApprovalHash -or $Supplement) { throw 'A retest requires the registered lab and independent approval only' }
    . "$workspace\packaging\Release.ps1"
    . "$PSScriptRoot\Retest.ps1"
    $build=Split-Path -Parent $release
    $approval=Read-RetestApproval $build $RetestApprovalHash $Machine $BuildId
    Assert-RetestHistory $work $approval
    Assert-RetestSignatures $build $approval
    $id=Read-RetestReservation $work $approval $RetestApprovalHash
    Assert-LocalFile "$work\before-retest.vmx.backup"
    if ((Get-FileHash -LiteralPath "$work\before-retest.vmx.backup").Hash -cne
        (Get-FileHash -LiteralPath "$work\before-run.vmx.backup").Hash) { throw 'Unexpected pre-retest VMX' }
    Assert-LocalFile "$work\$id.log"
    $bytes=[IO.File]::ReadAllBytes("$work\$id.log")
    $actual=(Get-FileHash -LiteralPath "$release\LocalSweep-1.0.2-win-x64.msi").Hash
    $product=(Get-Content -LiteralPath "$release\manifest.json" -Raw | ConvertFrom-Json).productCode
    Assert-RetestTranscript $bytes $Machine $id $actual $approval.batch $product
    Write-Output "PASS $Machine $id Windows 11 / retest batch $($approval.batch) / receipt $work\$id.log"
    return
}
if ($RetestApprovalHash) { throw 'Explicit retest mode required' }
Assert-LocalFile "$work\attempt.lock"
$attempt=[IO.File]::ReadAllText("$work\attempt.lock")
if ($LabRoot) {
    . "$workspace\packaging\Release.ps1"
    if ($attempt -cnotmatch "^([a-f0-9]{32}) ([A-F0-9]{64}) ([A-F0-9]{64}) $baselineDigest $thirdDigest$") {
        throw 'Invalid Windows 11 run reservation'
    }
    $id=$Matches[1]; $hash=$Matches[2]; $batch=$Matches[3]
    # The original interrupted v2201 run is evidence for history checks only.
    $historical=$Supplement -and $BuildId -ceq 'v2201'
    $version=if ($historical) { '1.0.1' } else { '1.0.2' }
    Assert-ReleaseFiles $release $batch -HistoricalSupplement:$historical
    $actual=(Get-FileHash -LiteralPath "$release\LocalSweep-$version-win-x64.msi").Hash
    $product=(Get-Content -LiteralPath "$release\manifest.json" -Raw | ConvertFrom-Json).productCode
    Assert-LocalFile "$work\$id.log"
    $lines=@(Get-Content -LiteralPath "$work\$id.log")
    if ($Supplement) {
        Assert-LocalFile "$work\third-attempt.lock"
        $second=[IO.File]::ReadAllText("$work\third-attempt.lock")
        $digest=(Get-FileHash "$work\$id.log").Hash
        if ($actual -cne $hash -or $second -cnotmatch "^([a-f0-9]{32}) $hash $batch $baselineDigest $thirdDigest $id $digest$") {
            throw 'Unmatched supplement'
        }
        $next=$Matches[1]
        Assert-LocalFile "$work\$next.log"
        $rest=@(Get-Content -LiteralPath "$work\$next.log")
        if (Test-Path -LiteralPath "$work\project-attempt.lock") {
            Assert-LocalFile "$work\project-attempt.lock"
            $last=[IO.File]::ReadAllText("$work\project-attempt.lock")
            $middleDigest=(Get-FileHash "$work\$next.log").Hash
            if ($last -cnotmatch "^([a-f0-9]{32}) $hash $batch $baselineDigest $thirdDigest $id $digest $next $middleDigest$") {
                throw 'Project evidence changed'
            }
            $final=$Matches[1]
            Assert-LocalFile "$work\$final.log"
            $tail=@(Get-Content -LiteralPath "$work\$final.log")
            if (!(Test-ProjectSupplement $lines $rest $tail $Machine $id $next $final $hash $batch $product)) {
                throw 'Incomplete project checks'
            }
            Write-Output "PASS supplemental coverage only: $Machine $id + $next + $final. Ineligible for release."
            return
        }
        if (!(Test-ThirdSupplement $lines $rest $Machine $id $next $hash $batch $product)) {
            throw 'Incomplete supplemental checks'
        }
        Write-Output "PASS supplemental coverage only: $Machine $id + $next. Ineligible for release."
        return
    }
    if ($actual -cne $hash -or !(Test-ClientReceipt $lines $Machine $id $hash $batch $product)) {
        throw 'Unmatched or incomplete Windows 11 run. Inspect serial output. Never retry this guest.'
    }
    Write-Output "PASS $Machine $id Windows 11 / batch $batch / receipt $work\$id.log"
    return
}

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
