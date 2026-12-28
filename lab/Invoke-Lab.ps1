# Use only the private disk issued by New-Lab, after a clean READY shutdown.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^LS[A-F0-9]{12}$')][string]$Machine,
    [Parameter(Mandatory)][ValidatePattern('^[a-zA-Z0-9_-]+$')][string]$BuildId,
    [Parameter(Mandatory)][ValidatePattern('^[A-Za-z]:\\LocalSweepLab-[a-zA-Z0-9_-]+$')][string]$LabRoot,
    [ValidatePattern('^[A-F0-9]{64}$')][string]$ObservationHash,
    [ValidatePattern('^[A-F0-9]{64}$')][string]$DescriptorHash,
    [ValidatePattern('^[a-f0-9]{32}$')][string]$ContinueThird,
    [ValidatePattern('^[0-9A-F]{64}$')][string]$StoppedReceiptHash,
    [ValidatePattern('^[a-f0-9]{32}$')][string]$ContinueProject,
    [ValidatePattern('^[0-9A-F]{64}$')][string]$ProjectStopHash,
    [switch]$Retest,
    [ValidatePattern('\A[A-F0-9]{64}\z')][string]$RetestApprovalHash,
    [switch]$Start
)
$ErrorActionPreference='Stop'
. "$PSScriptRoot\LabHardware.ps1"
. "$PSScriptRoot\LabResult.ps1"
. "$workspace\packaging\Release.ps1"
Confirm-ClientLab (Get-RegisteredLab) $LabRoot $Machine
$work=Join-Path $LabRoot $Machine
if ($Retest -and ($ContinueThird -or $ContinueProject -or $StoppedReceiptHash -or $ProjectStopHash)) {
    throw 'A full retest cannot use a supplement'
}
if (!$Retest -and $RetestApprovalHash) { throw 'Explicit retest mode required' }
if (!$Start) {
    Get-LabResources $LabRoot | Where-Object Machine -eq $Machine
    return
}
$build=Join-Path $workspace "artifacts\build-$BuildId"
$assets="$build\release"
. "$PSScriptRoot\Retest.ps1"
. "$workspace\packaging\BuildInputs.ps1"
if ($Retest) {
    if (!$RetestApprovalHash) { throw 'Independent retest approval digest required' }
    $approval=Assert-RetestStart $work $build $RetestApprovalHash $ObservationHash $DescriptorHash
} elseif (Test-Path -LiteralPath "$work\retest-attempt.lock") {
    throw 'Retest already reserved. Inspect the evidence.'
}
$package='LocalSweep-1.0.1-win-x64.msi'
$old="$workspace\artifacts\build-v1805\release\LocalSweep-1.0.0-win-x64.msi"
$third="$LabRoot\7z2606-x64.msi"
foreach ($item in $old,$third,"$assets\SHA256SUMS.txt") { Assert-LocalFile $item }
if ((Get-FileHash -LiteralPath $old).Hash -cne $baselineDigest -or
    (Get-FileHash -LiteralPath $third).Hash -cne $thirdDigest) { throw 'Unverified upgrade or third-party input' }
$batch=(Get-FileHash -LiteralPath "$assets\SHA256SUMS.txt").Hash
Assert-ReleaseFiles $assets $batch
$reservation="$work\attempt.lock"
$backup="$work\before-run.vmx.backup"
if ($Retest) {
    $reservation="$work\retest-attempt.lock"
    $backup="$work\before-retest.vmx.backup"
}
if ($ContinueThird) {
    Assert-LocalFile $reservation
    Assert-LocalFile "$work\$ContinueThird.log"
    Assert-LocalFile $backup
    $firstHash=(Get-FileHash "$assets\$package").Hash
    $firstContents="$ContinueThird $firstHash $batch $baselineDigest $thirdDigest"
    $firstLines=@(Get-Content -LiteralPath "$work\$ContinueThird.log")
    $product=(Get-Content "$assets\manifest.json" -Raw | ConvertFrom-Json).productCode
    if ([IO.File]::ReadAllText($reservation) -cne $firstContents -or
        !(Test-ThirdStop $firstLines $Machine $ContinueThird $firstHash $batch $product)) {
        throw 'No matching first installation stop'
    }
    $firstReceipt=(Get-FileHash "$work\$ContinueThird.log").Hash
    if ($firstReceipt -cne $StoppedReceiptHash) { throw 'Confirm the original stopped receipt before continuing' }
    $backup="$work\before-third.vmx.backup"
    $reservation="$work\third-attempt.lock"
}
$previous=$ContinueThird
if ($ContinueProject) {
    if (!$ContinueThird) { throw 'Both prior records required' }
    Assert-LocalFile $reservation
    Assert-LocalFile $backup
    Assert-LocalFile "$work\$ContinueProject.log"
    $middleContents="$ContinueProject $firstHash $batch $baselineDigest $thirdDigest $ContinueThird $firstReceipt"
    $middleLines=@(Get-Content "$work\$ContinueProject.log")
    if ([IO.File]::ReadAllText($reservation) -cne $middleContents -or
        (Get-FileHash "$work\$ContinueProject.log").Hash -cne $ProjectStopHash -or
        !(Test-ProjectStop $firstLines $middleLines $Machine $ContinueThird $ContinueProject $firstHash $batch $product)) {
        throw 'No matching rejected project fixture'
    }
    $previous=$ContinueProject
    $reservation="$work\project-attempt.lock"
    $backup="$work\before-project.vmx.backup"
}
if (Test-Path -LiteralPath $reservation) { throw 'A run has been reserved. Inspect the matching receipt. Never replay on this guest.' }
Assert-LocalFile "$work\setup.log"
Assert-LocalFile "$work\seed\machine.txt"
$setup=@(Get-Content -LiteralPath "$work\setup.log")
if ([IO.File]::ReadAllText("$work\seed\machine.txt") -cne $Machine -or $setup.Count -ne 2 -or
    $setup[0] -cnotmatch "^$Machine setup ISOLATED 10\.0\.26100\.0 Microsoft Windows 11 Enterprise (LTSC (2024 )?)?Evaluation$" -or
    $setup[1] -cne "$Machine setup READY") { throw 'No setup receipt' }
$vmx="$work\lab.vmx"
Assert-LocalFile $vmx
$original=[IO.File]::ReadAllText($vmx)
$id=[guid]::NewGuid().ToString('N')
$cfg=Get-ClientRunConfig $original $Machine $id $previous
foreach ($path in $backup,"$work\$id","$work\$id.log","$work\$id.iso","$work\compiled-$id") {
    if (Test-Path -LiteralPath $path) { throw 'Lab output already exists. Inspect before proceeding.' }
}
$null=Assert-ClientDisk $work $ObservationHash $DescriptorHash
$running=& "$vmware\vmrun.exe" -T ws list
if ($LASTEXITCODE -ne 0 -or $running -match [regex]::Escape($work) -or
    (Get-ChildItem -LiteralPath $work -Filter '*.vmdk.lck' -Force)) { throw 'Guest must be shut down' }
& "$([Environment]::SystemDirectory)\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -File "$workspace\packaging\Test-Package.ps1" -Source "$build\app" -Destination $assets -Version 1.0.1
if ($LASTEXITCODE -ne 0) { throw 'Unverified payload' }

$seed=Join-Path $work $id
$probe="$seed\probe"
[void](New-Item -ItemType Directory -Path $seed)
$env:DOTNET_ROOT="$workspace\.tools\dotnet"
$env:DOTNET_CLI_HOME="$workspace\.tools\home"
$env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE='false'
$inputs="$build\inputs-$id"
New-BuildInputs $workspace $inputs "$build\app"
Publish-CheckedProbe "$env:DOTNET_ROOT\dotnet.exe" $inputs "$work\compiled-$id" $probe "$build\app"
Copy-Item -LiteralPath "$PSScriptRoot\LabStart.ps1","$PSScriptRoot\GuestLicense.ps1",$old,$third,"$assets\$package","$assets\LocalSweep-1.0.1-win-x64.zip","$assets\manifest.json","$assets\SHA256SUMS.txt","$work\seed\machine.txt" -Destination $seed
$hash=(Get-FileHash -LiteralPath "$assets\$package").Hash
[IO.File]::WriteAllText("$seed\batch.sha256",$batch)
[IO.File]::WriteAllText("$seed\run.txt",$id)
if ($ContinueThird) { [IO.File]::WriteAllText("$seed\prior.txt",$ContinueThird) }
if ($ContinueProject) { [IO.File]::WriteAllText("$seed\project-prior.txt",$ContinueProject) }
[IO.File]::WriteAllText("$seed\probe.sha256",(Get-FileHash -LiteralPath "$probe\LocalSweep.GuestProbe.exe").Hash)
[IO.File]::WriteAllText("$seed\msi.sha256",$hash)
if ($Retest) {
    # Bind the staged media to the approved release before creating the disc.
    foreach ($file in Get-ChildItem -LiteralPath $assets -File) {
        if ((Get-FileHash -LiteralPath "$seed\$($file.Name)").Hash -cne (Get-FileHash -LiteralPath $file.FullName).Hash) {
            throw 'Changed staged retest package'
        }
    }
    if ((Test-Path -LiteralPath "$seed\prior.txt") -or (Test-Path -LiteralPath "$seed\project-prior.txt")) {
        throw 'A retest must start at the first case'
    }
}
Push-Location -LiteralPath $work
try {
    if (Test-Path -LiteralPath "$work\$id.iso") { throw 'Disc already exists' }
    & "$vmware\mkisofs.exe" -quiet -J -R -iso-level 3 -V LOCALSWEEP -o "$id.iso" $id
    if ($LASTEXITCODE -ne 0) { throw 'Test ISO failed' }
    Assert-LocalFile "$work\$id.iso"
    if ($Retest) {
        $approval=Assert-RetestStart $work $build $RetestApprovalHash $ObservationHash $DescriptorHash
        if ($approval.batch -cne $batch) { throw 'Retest batch changed' }
    }
    $null=Assert-ClientDisk $work $ObservationHash $DescriptorHash
    $running=& "$vmware\vmrun.exe" -T ws list
    if ($LASTEXITCODE -ne 0 -or $running -match [regex]::Escape($work) -or (Get-ChildItem -Force -Filter '*.lck') -or
        [IO.File]::ReadAllText($vmx) -cne $original -or (Test-Path "$id.log")) { throw 'Check lab state' }
    Write-Output "$Machine $id MSI $hash"
    if ($Start) {
        Assert-ReleaseFiles $assets $batch
        $entry="$id $hash $batch $baselineDigest $thirdDigest"
        if ($ContinueThird) {
            if ($firstReceipt -cne (Get-FileHash "$work\$ContinueThird.log").Hash -or
                $firstContents -cne [IO.File]::ReadAllText("$work\attempt.lock")) { throw 'First receipt changed' }
            $entry+=" $ContinueThird $firstReceipt"
        }
        if ($ContinueProject) {
            if ($ProjectStopHash -cne (Get-FileHash "$work\$ContinueProject.log").Hash -or
                $middleContents -cne [IO.File]::ReadAllText("$work\third-attempt.lock")) { throw 'Project receipt changed' }
            $entry+=" $ContinueProject $ProjectStopHash"
        }
        if ($Retest) {
            $entry=New-RetestReservation $work $id $approval $RetestApprovalHash
        } else {
            $stream=[IO.File]::Open($reservation,[IO.FileMode]::CreateNew)
            try { $stream.Write([Text.Encoding]::ASCII.GetBytes($entry)); $stream.Flush($true) }
            finally { $stream.Dispose() }
        }
        if ([IO.File]::ReadAllText($reservation) -cne $entry -or (Test-Path -LiteralPath "$work\$id.log") -or
            [IO.File]::ReadAllText($vmx) -cne $original -or (Get-ChildItem -LiteralPath $work -Force -Filter '*.lck')) {
            throw 'State changed after reservation. Never replay.'
        }
        [IO.File]::Copy($vmx,$backup,$false)
        [IO.File]::WriteAllText($vmx,$cfg)
        if ([IO.File]::ReadAllText($vmx) -cne $cfg) { throw 'Check guest configuration. Do not replay.' }
        if ($Retest) {
            if ((Read-RetestReservation $work $approval $RetestApprovalHash) -cne $id -or
                (Test-Path -LiteralPath "$work\$id.log")) { throw 'Reserved output changed. Never replay.' }
            Assert-RetestWindow $approval ([DateTimeOffset]::UtcNow.ToUnixTimeSeconds())
        }
        Start-Process -FilePath "$vmware\vmware.exe" -ArgumentList @('-x',$vmx) -WindowStyle Hidden
    }
} finally { Pop-Location }
