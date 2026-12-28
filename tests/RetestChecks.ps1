# Pure host-side contract checks. No Start, VMware, optical media or guest execution.
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$launch=Get-Content -LiteralPath "$root\lab\Invoke-Lab.ps1" -Raw
$read=Get-Content -LiteralPath "$root\lab\Test-Lab.ps1" -Raw
$guest=Get-Content -LiteralPath "$root\lab\LabStart.ps1" -Raw
$failures=0
function Expect-Retest([string]$Case,[bool]$Ok) {
    if ($Ok) { "PASS $Case" } else { "FAIL $Case"; $script:failures++ }
}
function Reject-Retest([string]$Case,[scriptblock]$Call,[string]$Reason) {
    try { $null=& $Call } catch {
        if ($_.Exception.Message -notmatch $Reason) { throw }
        "PASS $Case"
        return
    }
    throw "Expected refusal: $Case"
}
$entry=(Get-Command "$root\lab\Invoke-Lab.ps1").Parameters
$reader=(Get-Command "$root\lab\Test-Lab.ps1").Parameters
Expect-Retest 'guard: separate explicit start approval for signed full run' ($entry.ContainsKey('Retest') -and $entry.ContainsKey('RetestApprovalHash'))
Expect-Retest 'guard: guest validates current license before Probe' ($guest.Contains('Assert-GuestLicense') -and $guest.IndexOf('Assert-GuestLicense') -lt $guest.IndexOf('& $probe'))
Expect-Retest 'once: additional full run cannot overwrite the historical reservation' ($launch.Contains('retest-attempt.lock') -and $launch.Contains('before-retest.vmx.backup'))
Expect-Retest 'receipt: read the new batch independently of the original lock' ($reader.ContainsKey('Retest') -and $reader.ContainsKey('RetestApprovalHash') -and
    $read.IndexOf('if ($Retest)') -ge 0 -and $read.IndexOf('if ($Retest)') -lt $read.IndexOf('$attempt='))
if ($failures) { throw "$failures retest contracts failed" }

. "$root\lab\LabHardware.ps1"
. "$root\lab\Retest.ps1"
. "$root\lab\GuestLicense.ps1"
$fixture=Join-Path $root ('artifacts\retest-checks-'+[guid]::NewGuid().ToString('N')+'\build-fixture')
$null=New-Item -ItemType Directory -Path $fixture
function Add-RetestFixture($Path,[string]$Text) {
    $s=[IO.File]::Open($Path,'CreateNew','Write','None')
    try { $s.Write([Text.Encoding]::UTF8.GetBytes($Text)) } finally { $s.Dispose() }
    (Get-FileHash -LiteralPath $Path).Hash
}
# Neither files nor names here describe a real approval, VM disk, ISO or guest log.
$now=[DateTimeOffset]::UtcNow.ToUnixTimeSeconds()
$machine='LS0123456789AB'
$data=[ordered]@{purpose='LocalSweep-1.0.1-clean-retest';machine=$machine;buildId='fixture'
    commit=('a'*40);signer=('B'*40);batch=('C'*64);history=('D'*64);baseline=('E'*64)
    observation=('F'*64);descriptor=('1'*64);licenseEvidence=(Add-RetestFixture "$fixture\license-evidence.txt" 'TEST ONLY')
    capturedAt=[string]($now-60);approvedAt=[string]($now-10);expires=[string]($now+1200);licensedUntil=[string]($now+3600)}
$json=$data | ConvertTo-Json -Compress
$pin=Add-RetestFixture "$fixture\retest-approval.json" $json
$a=Read-RetestApproval $fixture $pin $machine 'fixture'
Expect-Retest 'approval binds all digest fields' ($a.batch -ceq $data.batch -and $a.baseline -ceq $data.baseline)
Reject-Retest 'wrong approval hash' { Read-RetestApproval $fixture ('0'*64) $machine 'fixture' } 'Unapproved retest'
Reject-Retest 'wrong guest' { Read-RetestApproval $fixture $pin 'LS0123456789AC' 'fixture' } 'identity'
Reject-Retest 'wrong build' { Read-RetestApproval $fixture $pin $machine 'another' } 'identity'
function Reject-Approval([string]$Case,[string]$Text,[string]$Reason) {
    $dir=Join-Path $fixture $Case
    $null=New-Item -ItemType Directory -Path $dir
    $testPin=Add-RetestFixture "$dir\retest-approval.json" $Text
    $null=Add-RetestFixture "$dir\license-evidence.txt" 'CHANGED'
    Reject-Retest $Case { Read-RetestApproval $dir $testPin $machine 'fixture' } $Reason
}
Reject-Approval 'license-evidence-tampered' $json 'license evidence'
Reject-Approval 'duplicate-field' ($json.Replace('{','{"purpose":"extra",')) 'duplicate'
Reject-Approval 'unknown-field' ($json.Replace('{','{"extra":"x",')) 'Unexpected'
Reject-Approval 'missing-history' ($json.Replace('"history":"'+$data.history+'",','')) 'identity'
Reject-Approval 'authorization-beyond-license' ($json.Replace($data.expires,[string]($now+3601))) 'window'
Assert-RetestWindow $a $a.approvedAt
Reject-Retest 'unapproved time' { Assert-RetestWindow $a ($a.approvedAt-1) } 'not active'
Reject-Retest 'expired time' { Assert-RetestWindow $a $a.expires } 'not active'
$valid=@{ApplicationID='55c92734-d682-4d71-983e-d6ec3f16059f';LicenseIsAddon=$false
    LicenseFamily='EnterpriseSEval';LicenseStatus=1;EvaluationEndDate=[datetime]::UtcNow.AddDays(1)}
$time=[datetime]::UtcNow
Assert-GuestLicense @($valid) $time
Reject-Retest 'license expired at evaluation boundary' { Assert-GuestLicense @($valid) $valid.EvaluationEndDate } 'active Windows'
Reject-Retest 'no license result' { Assert-GuestLicense @() $time } 'active Windows'
Reject-Retest 'ambiguous license result' { Assert-GuestLicense @($valid,$valid) $time } 'active Windows'
foreach ($pair in @(@('LicenseStatus',2),@('LicenseIsAddon',$true),@('ApplicationID','other'),@('EvaluationEndDate',$null),@('LicenseFamily','other'))) {
    $bad=$valid.Clone()
    $bad[$pair[0]]=$pair[1]
    Reject-Retest "reject invalid $($pair[0])" { Assert-GuestLicense @($bad) $time } 'active Windows'
}
$digests=foreach ($tail in 'x','y') {
    $dir=Join-Path $fixture $tail
    $null=New-Item -ItemType Directory -Path $dir
    $null=Add-RetestFixture "$dir\sample.bin" (('0'*24)+$tail)
    Get-RetestHashSet $dir @('sample.bin')
}
Expect-Retest 'same header different content' ($digests.Count -eq 2 -and $digests[0] -cne $digests[1])
$bomBytes=[Text.Encoding]::Unicode.GetPreamble()+[Text.Encoding]::Unicode.GetBytes('SAMPLE')
Reject-Retest 'BOM-aware local input cannot pass ASCII handoff' { ConvertFrom-RetestReceipt $bomBytes } 'receipt encoding'
$chars=('SAMPLE','END')

foreach ($newline in @("`n","`r`n")) {
    $bytes=[Text.Encoding]::ASCII.GetBytes(($chars -join $newline)+$newline)
    $decoded=@(ConvertFrom-RetestReceipt $bytes)
    Expect-Retest 'preserve serial lines for publication' ($decoded.Count -eq 2 -and $decoded[0] -ceq 'SAMPLE' -and $decoded[1] -ceq 'END')
}
Reject-Retest 'refuse UTF16 with BOM' { ConvertFrom-RetestReceipt ([Text.Encoding]::Unicode.GetPreamble()+[Text.Encoding]::Unicode.GetBytes("SAMPLE`nEND")) } 'receipt encoding'
Reject-Retest 'refuse lone CR' { ConvertFrom-RetestReceipt ([Text.Encoding]::ASCII.GetBytes("SAMPLE`rEND")) } 'receipt encoding'
Reject-Retest 'refuse oversize encoded input' { ConvertFrom-RetestReceipt ([Text.Encoding]::ASCII.GetBytes('x'*12289)) } 'receipt size'
Expect-Retest 'preserve excess trailing line for strict count' (@(ConvertFrom-RetestReceipt ([Text.Encoding]::ASCII.GetBytes("SAMPLE`n`n"))).Count -eq 2)
# Exercise only the host gate, never Invoke-Lab -Start. Use a child scope for
# the external observations. No real lab, certificate, guest or media is accessed.
& {
    $testBinding=[pscustomobject]@{LabRoot=$fixture;Machine=$data.machine}
    $workPath=Join-Path $fixture $data.machine
    $state=@{revision=$data.commit;baseline=$data.baseline;history=$true;trusted=$true;seen=@()}
    $LASTEXITCODE=0
    function Get-RegisteredLab { $testBinding }
    function git {
        if ($args -contains 'rev-parse') { $state.revision }
        elseif ($args -notcontains 'status') { throw 'Unexpected Git request' }
    }
    function Assert-RetestHistory($work,$approval) {
        if (!$state.history -or $approval.history -cne $data.history -or $work -cne $workPath) { throw 'Fixture history changed' }
        $state.seen+='history'
    }
    function Assert-ReleaseFiles($path,$batch) {
        if ($batch -cne $data.batch -or $path -cne "$fixture\release") { throw 'Unexpected fixture release' }
    }
    function Get-Content([string]$LiteralPath,[switch]$Raw) {
        if ($LiteralPath -cne "$fixture\release\manifest.json") { throw 'Unexpected fixture input' }
        @{productCode='{1B7CABF1-02E2-4A43-97F4-5EB98FBE2A3C}';files=@(@{path='LocalSweep.exe';sha256=('2'*64)})+@(1..8)} | ConvertTo-Json -Depth 4
    }
    function Get-AuthenticodeSignature([string]$LiteralPath) {
        $state.seen+=[IO.Path]::GetExtension($LiteralPath)
        @{Status='Valid';TimeStamperCertificate=$state.trusted;SignatureType='Authenticode'
            SignerCertificate=@{Thumbprint=$data.signer;Subject='fixture';Issuer='fixture issuer'}}
    }
    function Get-FileHash([string]$LiteralPath) {
        if ($LiteralPath -ceq "$fixture\license-evidence.txt") { return Microsoft.PowerShell.Utility\Get-FileHash -LiteralPath $LiteralPath }
        if ($LiteralPath -ceq "$fixture\app\LocalSweep.exe") { return @{Hash=('2'*64)} }
        if ($LiteralPath -cin "$workPath\lab.vmx","$workPath\before-run.vmx.backup") { return @{Hash=('3'*64)} }
        throw 'Unexpected fixture hash'
    }
    function Assert-LocalFile([string]$path) {
        if ($path -cnotin "$fixture\retest-approval.json","$fixture\license-evidence.txt","$fixture\app\LocalSweep.exe","$workPath\lab.vmx") { throw 'Unexpected fixture path' }
    }
    function Get-ChildItem([string]$LiteralPath,[switch]$Force) { if ($LiteralPath -cne $workPath) { throw 'Unexpected fixture directory' } }
    function Get-RetestBaselineHash($work) { $state.seen+='baseline'; $state.baseline }
    $call={ Assert-RetestStart $workPath $fixture $pin $data.observation $data.descriptor }
    $approved=& $call
    Expect-Retest 'substituted host gate checks history, both signatures and baseline' ($approved.batch -ceq $data.batch -and ($state.seen -join ',') -ceq 'history,.exe,.msi,baseline')
    $state.baseline='0'*64
    Reject-Retest 'changed whole baseline' $call 'Full pre-test baseline mismatch'
    $state.baseline=$data.baseline
    $state.trusted=$false
    Reject-Retest 'absent timestamp' $call 'timestamped retest signatures'
    $state.history=$false
    Reject-Retest 'missing prior evidence' $call 'Fixture history changed'
    $state.revision='0'*40
    Reject-Retest 'wrong source revision' $call 'Wrong retest source commit'
}
$first='a'*32
$second='b'*32
$record="$first $pin $($a.batch) $now $('2'*64)"
$other=$record.Replace($first,$second)
$records=@($record,$other)
$result=@($records | ForEach-Object -Parallel {
    $ErrorActionPreference='Stop'
    . "$using:root\lab\Retest.ps1"
    try { Write-RetestReservation $using:fixture $_; 'created' } catch [IO.IOException] { 'refused' }
} -ThrottleLimit 2)
$path="$fixture\retest-attempt.lock"
$saved=[IO.File]::ReadAllText($path)
Expect-Retest 'one writer wins fixed-name reservation' (($result -join ',') -in 'created,refused','refused,created' -and $saved -cin $records)
try { Write-RetestReservation $fixture $other; throw 'Replay accepted' } catch [IO.IOException] {}
Expect-Retest 'failed retry preserves exact bytes' ([IO.File]::ReadAllText($path) -ceq $saved)
$parsed=Read-RetestRecord $saved $a $pin
Expect-Retest 'record binds id and media' ($parsed.id -ceq $saved.Split(' ')[0] -and $parsed.isoHash -ceq ('2'*64))
Reject-Retest 'record from another approval' { Read-RetestRecord $saved $a ('0'*64) } 'Unmatched'
Reject-Retest 'record from another batch' { Read-RetestRecord ($saved.Replace($a.batch,('0'*64))) $a $pin } 'Unmatched'
Reject-Retest 'interrupted lock cannot authorize' { Read-RetestRecord $saved.Substring(0,64) $a $pin } 'Unmatched'
Reject-Retest 'expired at reservation' { Read-RetestRecord ($saved.Replace([string]$now,[string]$a.expires)) $a $pin } 'not active'
Reject-Retest 'no fallback to legacy reader' { & "$root\lab\Test-Lab.ps1" -Retest -BuildId fixture -Machine $machine -RetestApprovalHash $pin } 'registered lab'
Expect-Retest 'retest rejects supplements and consumes one strict transcript' ($read.Contains('!$RetestApprovalHash -or $Supplement') -and
    $read.Contains('Assert-RetestTranscript $bytes $Machine $id $actual $approval.batch $product') -and
    $launch.Contains('$Retest -and ($ContinueThird -or $ContinueProject') -and $launch.Contains('New-RetestReservation $work $id'))
if ($failures) { throw "$failures retest contracts failed" }
