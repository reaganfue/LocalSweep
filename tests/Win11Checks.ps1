# No guest launch, MSI, Shell or registry mutation. Exercise rejection as well as acceptance.
$ErrorActionPreference='Stop'
$base=Split-Path -Parent $PSScriptRoot
. "$base\lab\LabHardware.ps1"
. "$base\lab\LabResult.ps1"
. "$base\packaging\Release.ps1"
$machine='LS0123456789AB'
$run='a'*32
$msi='B'*64
$batch='D'*64
$old='702DD2D099489F6171B0571EA411AEFFDDA99F88906994F859D8B6F2FBAE8526'
$third='6DC822569E777D9A3ECD5FFCBC22B55600AF87E6C5D9810A64E8566CF5A4AF9F'
$code='{43EAC42B-8520-435B-B715-6231FE9EF06F}'
$previousCode='{1B7CABF1-02E2-4A43-97F4-5EB98FBE2A3C}'
$failures=0
function Expect([string]$case,[bool]$ok) {
    if (!$ok) { "FAIL $case"; $script:failures++ } else { "PASS $case" }
}
$vm=Get-LabConfig $machine 'setup.iso' -Client
Expect 'Win11 private hardware and verified boot' ($vm.Contains('firmware = "efi"') -and
    $vm.Contains('uefi.secureBoot.enabled = "TRUE"') -and $vm.Contains('managedVM.autoAddVTPM = "software"') -and
    $vm.Contains('ethernet0.present = "FALSE"') -and !$vm.Contains('physicalDrive') -and $vm.Contains('hgfs.disable = "TRUE"'))
$setup=Get-Content -LiteralPath "$base\lab\New-Lab.ps1" -Raw
Expect 'private unattended boot media' ($setup.Contains('efisys_noprompt.bin') -and $setup.Contains('FileMode]::CreateNew') -and $setup.Contains('OpenRead($isoFile)'))
$launch=Get-Content -LiteralPath "$base\lab\Invoke-Lab.ps1" -Raw
Expect 'keep original VMX and TPM for test boot' ($launch.Contains('$vmx="$work\lab.vmx"') -and
    $launch.Contains('Get-ClientRunConfig') -and !$launch.Contains('$vmx="$work\$id.vmx"'))
$testConfig=$vm+[Environment]::NewLine+'vtpm.present = "TRUE"'
$testRun=Get-ClientRunConfig $testConfig $machine $run
Expect 'one optical test image, no second setup disc' ($testRun.Contains('sata0:1.present = "FALSE"') -and
    $testRun.Contains('sata0:0.fileName = "'+$run+'.iso"') -and $testRun.Contains('serial0.fileName = "'+$run+'.log"'))
$resumed=$testConfig.Replace('sata0:1.fileName = "setup.iso"','sata0:1.fileName = "resume.iso"')
$ok=$false
try { $ok=(Get-ClientRunConfig $resumed $machine $run).Contains('sata0:1.present = "FALSE"') } catch { $ok=$false }
Expect 'keep the same VM after resuming setup on an existing partition' $ok
foreach($invalid in @($testConfig.Replace('serial0.present = "TRUE"','serial0.present = "FALSE"'),
    $testConfig.Replace('sata0:0.present = "TRUE"','sata0:0.present = "TRUE"'+[Environment]::NewLine+'sata0:0.startConnected = "FALSE"'),
    $testConfig.Replace('serial0.fileName =','  serial0.fileName ='),
    $testConfig.Replace('scsi0:0.present = "TRUE"','scsi0:0.present = "FALSE"'))) {
    $rejected=$false
    try { $null=Get-ClientRunConfig $invalid $machine $run } catch { $rejected=$true }
    Expect 'reject disconnected disk, test disc or serial output and ambiguous rewrite' $rejected
}
Expect 'verify both registered disk observations before start' (([regex]::Matches($launch,'Assert-ClientDisk ')).Count -eq 2)
foreach($invalid in @($testConfig.Replace('disk.vmdk','host.vmdk'),
    $testConfig.Replace('ethernet0.present = "FALSE"','ethernet0.present = "TRUE"'),
    ($testConfig+[Environment]::NewLine+'scsi0:1.present = "TRUE"'))) {
    $rejected=$false
    try { $null=Get-ClientRunConfig $invalid $machine $run } catch { $rejected=$true }
    if (!$rejected) { throw 'Untrusted guest hardware accepted' }
}
Expect 'resource check precedes hashing and guest allocation' ($setup.Contains('Get-LabResources') -and
    $setup.IndexOf('Get-LabResources') -lt $setup.IndexOf('(Get-FileHash') -and
    $setup.IndexOf('Get-LabResources') -lt $setup.IndexOf('New-Item') -and $setup.Contains('Assert-LabCreation'))
if (Get-Command Assert-LabCreation -ErrorAction SilentlyContinue) {
    $oldGuest=[pscustomobject]@{System='Server2025';Machine='LS0123456789AB';State='Ready'}
    Assert-LabCreation @($oldGuest)
    foreach ($state in 'Reserved','Ready','Incomplete','Unknown') {
        $existing=[pscustomobject]@{System='Win11';Machine='LS0123456789AC';State=$state}
        $blocked=$false
        try { Assert-LabCreation @($oldGuest,$existing) } catch { $blocked=$_.Exception.Message.Contains($existing.Machine) }
        Expect "no second VM, setup image or disk for $state" $blocked
    }
}
$hardware=Get-Content -LiteralPath "$base\lab\LabHardware.ps1" -Raw
$inputScript=Get-Content -LiteralPath "$base\lab\GuestProbe\Program.cs" -Raw
Expect 'MSI downgrade checks reason, not just 1603' ($inputScript.Contains('A newer LocalSweep version is already installed.') -and $inputScript.Contains('NEWERPRODUCT'))
Expect 'pin descriptor even if an unsealed replacement would parse' (!$hardware.Contains('return Assert-PrivateDisk $work'))
Expect 'locate authoritative receipt before guest setup' ($launch.Contains('setup ISOLATED') -and $launch.Contains('setup READY'))
Expect 'lost registration with local handoff blocks allocation' ($hardware.Contains('Windows11Lab.md') -and $hardware.Contains('Missing lab registration'))
Expect 'capture the live disk observation only from a running registered guest' ($hardware.Contains('function Get-ClientDiskObservation') -and $hardware.Contains('disk.vmdk.lck'))
Expect 'persistent local binding claimed before VM creation' ($hardware.Contains('Windows11Lab.json') -and
    $hardware.Contains('[IO.FileMode]::CreateNew') -and $setup.Contains('Register-ClientLab') -and
    $setup.IndexOf('Register-ClientLab') -lt $setup.IndexOf('New-Item'))
Expect 'no staging just to inspect the existing guest' ($launch.Contains('if (!$Start)') -and
    $launch.IndexOf('if (!$Start)') -lt $launch.IndexOf('Test-Package.ps1') -and
    $launch.IndexOf('Get-ClientRunConfig') -lt $launch.IndexOf('New-Item') -and
    $launch.IndexOf('Get-ClientRunConfig') -lt $launch.IndexOf('dotnet.exe'))
if (Get-Command Confirm-ClientLab -ErrorAction SilentlyContinue) {
    $binding=[pscustomobject]@{LabRoot='D:\LocalSweepLab-example';Machine=$machine}
    Confirm-ClientLab $binding $binding.LabRoot $machine
    foreach ($test in @(@('D:\LocalSweepLab-other',$machine),@($binding.LabRoot,'LS000000000000'))) {
        $blocked=$false
        try { Confirm-ClientLab $binding $test[0] $test[1] } catch { $blocked=$true }
        Expect 'reject unbound lab or guest' $blocked
    }
}
$xml=[xml](Get-Content -Raw -LiteralPath "$base\lab\Autounattend.template.xml")
Expect 'GPT and no wipe' ($xml.SelectSingleNode("//*[local-name()='Type' and text()='EFI']") -and
    $xml.SelectSingleNode("//*[local-name()='WillWipeDisk' and text()='false']") -and
    $xml.SelectSingleNode("//*[local-name()='InstallTo']/*[local-name()='PartitionID' and text()='3']"))
Expect 'MSI major upgrade identity' (([xml](Get-Content "$base\src\LocalSweep.csproj" -Raw)).Project.PropertyGroup.Version -ceq '1.0.2' -and
    (Get-Content "$base\src\UpgradeClient.cs" -Raw).Contains($code) -and (Get-Content "$base\packaging\PackageInput.ps1" -Raw).Contains($code))
$messages=@(
    'ISOLATED 10.0.26100.0 Microsoft Windows 11 Enterprise LTSC Evaluation'
    'EDITION EnterpriseSEval BUILD 26100'
    "BATCH $batch BASE $old THIRD $third"
    "MSI $msi"
    'baseline exit=0'
    'upgrade exit=0'
    "PASS INSTALLED-HASHES-9 $code"
    'downgrade exit=1603'
    'PASS UPGRADE'
    'PASS OFFLINE-GUI'
    'uninstall exit=0'
    'PASS MSI'
    'third-install exit=0'
    'third-uninstall exit=0'
    'PASS THIRD'
    'PASS LOCK-ACL'
    'RECYCLE STATUS 00270008'
    'RESTORE STATUS 00000000'
    'PASS SINGLE'
    'PASS CANCEL-AFTER-ONE'
    'PASS CONFLICT'
    'PASS BATCH-100'
    'PASS RECYCLE-RESTORE'
    'PASS STATUS'
    'PASS DISK-HEALTH disk-health:1:1:0:0:0'
    'PASS DNS dns:1:0'
    'PASS OPTIMIZE volume:Healthy'
    'SHELL IDENTITY CASE'
    'PASS SYSTEM'
    'PASS PROJECT'
    'PASS ANALYSIS'
    'PASS INSTALLER'
    'COMPLETE'
)
$lines=@($messages | ForEach-Object { "$machine $run $_" })
function Accepted([string[]]$inputLines) {
    if (!(Get-Command Test-ClientReceipt -ErrorAction SilentlyContinue)) { return $false }
    Test-ClientReceipt $inputLines $machine $run $msi $batch $code
}
$thirdSource=Get-Content "$base\lab\GuestProbe\ClientBatch.cs" -Raw
Expect 'quote only MSI directory property values containing spaces' ($thirdSource.Contains('INSTALLDIR="{folder}" ARPINSTALLLOCATION="{folder}"') -and
    !$thirdSource.Contains('ArgumentList.Add("INSTALLDIR="+folder)'))
$previous=$lines[0..11]+@("$machine $run FAIL THIRD TimeoutException 80131505 VGltZW91dA==","$machine $run FAILED Probe failed 1")
$nextId='c'*32
$follow=@(($messages[0..3]+@("CONTINUE THIRD $run")+$messages[12..32]) | ForEach-Object { "$machine $nextId $_" })
Expect 'split evidence never passes the single launch release gate' (!(Accepted $previous) -and !(Accepted $follow))
$checked=$false
if(Get-Command Test-ThirdSupplement -ErrorAction SilentlyContinue){
    function SplitAccepted($first,$last) { Test-ThirdSupplement $first $last $machine $run $nextId $msi $batch $code }
    $checked=SplitAccepted $previous $follow
    $interrupted=$previous[0..11]+@("$machine $run FAIL THIRD TimeoutException 80131505 VGhlIG9wZXJhdGlvbiBoYXMgdGltZWQgb3V0Lg==")
    Expect 'explicit timeout without CLI exit is only supplemental evidence' ((SplitAccepted $interrupted $follow) -and
        !(Accepted $interrupted) -and !(SplitAccepted $previous[0..11] $follow) -and !(SplitAccepted $previous[0..12] $follow))
    foreach($i in 0..($previous.Count-1)) {
        $bad=$previous.Clone(); $bad[$i]+='!'
        if(SplitAccepted $bad $follow){throw "Replaced stop record $i"}
    }
    foreach($i in 0..($follow.Count-1)) {
        $bad=$follow.Clone(); $bad[$i]+='!'
        if(SplitAccepted $previous $bad){throw "Replaced supplement record $i"}
    }
    if((SplitAccepted $lines $follow) -or (SplitAccepted $previous ($follow -replace $nextId,$run))){throw 'Replay accepted'}
}
Expect 'allow only same-batch supplemental third-party checks after a verified installer stop' $checked
Expect 'separate reservation and no reused initial command' ($launch.Contains('third-attempt.lock') -and $launch.Contains('Test-ThirdStop') -and $inputScript.Contains('LocalSweep-Probe-Third.lock'))
$lastId='e'*32
$stopped=$follow[0..21]+@("$machine $nextId FAIL PROJECT IOException 80131620 6KuL6YG45pOH5pys5qmf5Zu65a6a56OB56Kf5LiK55qE5bCI5qGI5oiW5bCI5qGI6ZuG5ZCI77yM5LiN5pSv5o+056OB56Kf5qC555uu6YyE44CB6YCj57WQ5oiW5Y+X5L+d6K235L2N572u44CC","$machine $nextId FAILED Probe failed 1")
$last=@(($messages[0..3]+@("CONTINUE PROJECT $nextId")+$messages[29..32]) | ForEach-Object { "$machine $lastId $_" })
$ok=$false
if(Get-Command Test-ProjectSupplement -ErrorAction SilentlyContinue){
    function ProjectAccepted($middle,$tail) { Test-ProjectSupplement $previous $middle $tail $machine $run $nextId $lastId $msi $batch $code }
    $ok=ProjectAccepted $stopped $last
    foreach($i in 0..($stopped.Count-1)) {
        $bad=$stopped.Clone(); $bad[$i]+='!'
        if(ProjectAccepted $bad $last){throw "Changed intermediate record $i"}
    }
    foreach($i in 0..($last.Count-1)) {
        $bad=$last.Clone(); $bad[$i]+='!'
        if(ProjectAccepted $stopped $bad){throw "Changed final record $i"}
    }
    if((ProjectAccepted $follow $last) -or (Accepted $last)){throw 'No replay or single-launch promotion'}
}
Expect 'resume only rejected project root, analysis and installer under a new lock' ($ok -and $inputScript.Contains('LocalSweep-Probe-Project.lock'))
Expect 'project example in a local user workspace' ($inputScript.Contains('project ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)'))
Expect 'Win11 full transcript' (Accepted $lines)
$historical=$lines.Replace($code,$previousCode)
Expect '1.0.1 evidence is supplemental only' ((Test-ProjectSupplement ($interrupted.Replace($code,$previousCode)) $stopped $last $machine $run $nextId $lastId $msi $batch $previousCode) -and
    !(Test-ClientReceipt $historical $machine $run $msi $batch $previousCode))
if (Get-Command Test-ClientReceipt -ErrorAction SilentlyContinue) {
    foreach($i in 0..($lines.Length-1)) {
        $copy=$lines.Clone()
        $copy[$i]+='!'
        if (Accepted $copy) { throw "Changed line $i accepted" }
    }
    Expect 'no replay with replaced zip or launch' (!(Accepted ($lines -replace $batch,('F'*64))) -and !(Accepted ($lines -replace $run,('b'*32))))
    Expect 'refuse server, foreign third party and wrong baseline' (!(Accepted ($lines -replace 'EnterpriseSEval','ServerStandardEval')) -and
        !(Accepted ($lines -replace $third,('E'*64))) -and !(Accepted ($lines -replace $old,('C'*64))))
    Expect 'no truncated or appended transcript' (!(Accepted $lines[0..27]) -and !(Accepted ($lines+$lines[-1])))
}
$release=Get-Content "$base\packaging\Release.ps1" -Raw
Expect 'publish guarded by signatures and Win11 batch receipt' ($release.Contains('Assert-ReleaseReadiness $root') -and $release.Contains('Test-ClientReceipt') -and $release.Contains('Get-AuthenticodeSignature'))
# Feed the same synthetic bytes from an in-memory reservation to the lab and
# to the publication gate. Substitute only the file inputs, never a receipt rule.
& {
    . "$base\lab\Retest.ps1"
    $pin='A'*64
    $approval=@{batch=$batch;approvedAt=1800000000;expires=1800000010;licensedUntil=1800000020}
    $reservation=Read-RetestRecord "$run $pin $batch 1800000001 $('E'*64)" $approval $pin
    $fixtureMsi=$msi
    $fixtureRoot=Join-Path $base 'artifacts\fixture-only'
    function Assert-ReleaseFiles($path,$digest) {
        if ($path -cne $fixtureRoot -or $digest -cne $batch) { throw 'Wrong test batch' }
    }
    function Get-Content([string]$LiteralPath,[switch]$Raw) {
        if ($LiteralPath -cne "$fixtureRoot\manifest.json") { throw 'Wrong test manifest' }
        @{productCode=$code} | ConvertTo-Json
    }
    function Get-FileHash([string]$LiteralPath) {
        if ($LiteralPath -cne "$fixtureRoot\LocalSweep-1.0.2-win-x64.msi") { throw 'Wrong test MSI' }
        @{Hash=$fixtureMsi}
    }
    foreach ($separator in @("`n","`r`n")) {
        $bytes=[Text.Encoding]::ASCII.GetBytes(($lines -join $separator)+$separator)
        Assert-RetestTranscript $bytes $machine $reservation.id $msi $approval.batch $code
        $refusal=''
        try { Assert-ReleaseReadiness $fixtureRoot $batch ([Convert]::ToBase64String($bytes)) '' }
        catch { $refusal=$_.Exception.Message }
        Expect 'same raw 33-line bytes reach release signer check' ($refusal -ceq 'Release signer not configured')
    }
    # Publication infers its ID from the first line. The lab must also match the reservation.
    $wrongId=[Text.Encoding]::ASCII.GetBytes(($lines -replace $run,$nextId) -join "`n")
    $refusal=''
    try { Assert-RetestTranscript $wrongId $machine $reservation.id $msi $approval.batch $code }
    catch { $refusal=$_.Exception.Message }
    Expect 'reject consistent ID different from reservation' ($refusal -like 'Incomplete or mismatched single retest*')
    $mixed=$lines.Clone()
    $mixed[1]=$mixed[1].Replace($run,$nextId)
    foreach ($variant in @(($lines[0..31] -join "`n"),($mixed -join "`n"),
            (($lines -replace $batch,('F'*64)) -join "`n"),(($previous+$stopped+$last) -join "`n"))) {
        $bytes=[Text.Encoding]::ASCII.GetBytes($variant)
        $refusal=''
        try { Assert-RetestTranscript $bytes $machine $reservation.id $msi $approval.batch $code }
        catch { $refusal=$_.Exception.Message }
        Expect 'reject incomplete, changed or supplemental bytes at retest' ($refusal -like 'Incomplete or mismatched single retest*')
        $refusal=''
        try { Assert-ReleaseReadiness $fixtureRoot $batch ([Convert]::ToBase64String($bytes)) '' }
        catch { $refusal=$_.Exception.Message }
        Expect 'same bytes rejected before signer at release' ($refusal -ceq 'Different or incomplete Windows 11 test batch')
    }
}
if ($failures) { throw "$failures Win11 requirements failed" }
