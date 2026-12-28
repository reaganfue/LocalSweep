# Host only. Inputs come from the registered lab and an independently reviewed
# approval digest. Never infer a clean baseline or issue approval from live data.
function Get-RetestHashSet([string]$Work,[string[]]$Names) {
    $lines=foreach ($name in $Names) {
        $path=Join-Path $Work $name
        Assert-LocalFile $path
        $hash=(Get-FileHash -LiteralPath $path -Algorithm SHA256 -ErrorAction Stop).Hash
        if ($hash -cnotmatch '\A[A-F0-9]{64}\z') { throw 'Unreadable retest input' }
        "$hash  $name"
    }
    $bytes=[Text.Encoding]::UTF8.GetBytes(($lines -join [char]10)+[char]10)
    [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes))
}

function Get-RetestBaselineHash([string]$Work) {
    $names=@('lab.vmx','disk.vmdk','nvram')+@(1..19 | ForEach-Object { 'disk-s{0:D3}.vmdk' -f $_ })
    Get-RetestHashSet $Work $names
}

function Get-RetestHistoryHash([string]$Work) {
    $names=@('setup.log','disk-observation.json','before-run.vmx.backup',
        'before-third.vmx.backup','before-project.vmx.backup')
    foreach ($lock in 'attempt.lock','third-attempt.lock','project-attempt.lock') {
        Assert-LocalFile "$Work\$lock"
        if ([IO.File]::ReadAllText("$Work\$lock") -cnotmatch '\A([0-9a-f]{32}) ') { throw 'Bad original run identity' }
        $names+=@($lock,($Matches[1]+'.log'))
    }
    Get-RetestHashSet $Work $names
}

function Read-RetestApproval([string]$Build,[string]$Pin,[string]$Machine,[string]$BuildId) {
    $path="$Build\retest-approval.json"
    Assert-LocalFile $path
    if ((Get-Item -LiteralPath $path).Length -gt 8192) { throw 'Oversized approval' }
    $raw=[IO.File]::ReadAllBytes($path)
    if ($Pin -cnotmatch '\A[A-F0-9]{64}\z' -or [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($raw)) -cne $Pin) {
        throw 'Unapproved retest document'
    }
    $doc=[Text.Json.JsonDocument]::Parse([Text.UTF8Encoding]::new($false,$true).GetString($raw))
    try {
        $fields=@('purpose','machine','buildId','commit','signer','batch','history','baseline','observation','descriptor',
            'licenseEvidence','capturedAt','approvedAt','expires','licensedUntil')
        $a=@{}
        foreach ($p in $doc.RootElement.EnumerateObject()) {
            if ($p.Name -cnotin $fields -or $a.ContainsKey($p.Name) -or $p.Value.ValueKind -ne 'String') {
                throw 'Unexpected or duplicate approval field'
            }
            $a[$p.Name]=$p.Value.GetString()
        }
        if ($a.Count -ne $fields.Count -or $a.purpose -cne 'LocalSweep-1.0.1-clean-retest' -or
            $a.machine -cne $Machine -or $a.buildId -cne $BuildId -or $a.buildId -ieq 'v2201' -or
            $a.commit -cnotmatch '\A[a-f0-9]{40}\z' -or $a.signer -cnotmatch '\A[A-F0-9]{40}\z') {
            throw 'Retest identity mismatch'
        }
        foreach ($key in 'batch','history','baseline','observation','descriptor','licenseEvidence') {
            if ($a[$key] -cnotmatch '\A[A-F0-9]{64}\z') { throw "Bad approval digest: $key" }
        }
        foreach ($key in 'capturedAt','approvedAt','expires','licensedUntil') {
            if ($a[$key] -cnotmatch '\A[1-9][0-9]{9}\z') { throw "Invalid UTC epoch: $key" }
            $a[$key]=[long]$a[$key]
        }
        if ($a.capturedAt -ge $a.approvedAt -or $a.approvedAt -ge $a.expires -or $a.expires -gt $a.licensedUntil) {
            throw 'Invalid approval window'
        }
        Assert-LocalFile "$Build\license-evidence.txt"
        if (!(Get-Item -LiteralPath "$Build\license-evidence.txt").Length -or
            (Get-FileHash -LiteralPath "$Build\license-evidence.txt").Hash -cne $a.licenseEvidence) {
            throw 'Missing or changed license evidence'
        }
        return $a
    } finally { $doc.Dispose() }
}

function Assert-RetestWindow($Approval,[long]$Time) {
    if ($Time -lt $Approval.approvedAt -or $Time -ge $Approval.expires -or $Time -ge $Approval.licensedUntil) {
        throw 'Retest authorization not active'
    }
}

function Assert-RetestHistory([string]$Work,$Approval) {
    # Verify the original chain against its own unsigned batch, never the new BuildId.
    $machine=Split-Path -Leaf $Work
    $lab=Split-Path -Parent $Work
    $null=& "$PSScriptRoot\Test-Lab.ps1" -LabRoot $lab -Machine $machine -BuildId v2201 -Supplement
    if ((Get-RetestHistoryHash $Work) -cne $Approval.history -or
        (Get-FileHash -LiteralPath "$Work\disk-observation.json").Hash -cne $Approval.observation) {
        throw 'Changed original retest evidence'
    }
    $first=Get-Item -LiteralPath "$Work\attempt.lock"
    $original=[IO.File]::ReadAllText($first.FullName).Split(' ')
    if ($Approval.capturedAt -ge ([DateTimeOffset]$first.CreationTimeUtc).ToUnixTimeSeconds() -or
        $original[2] -ceq $Approval.batch) { throw 'Expected a pre-test baseline and a new batch' }
}

function Assert-RetestSignatures([string]$Build,$Approval) {
    $release="$Build\release"
    Assert-ReleaseFiles $release $Approval.batch
    $manifest=Get-Content -LiteralPath "$release\manifest.json" -Raw | ConvertFrom-Json
    $entry=@($manifest.files | Where-Object path -CEQ 'LocalSweep.exe')
    $exe="$Build\app\LocalSweep.exe"
    Assert-LocalFile $exe
    if ($entry.Count -ne 1 -or $manifest.files.Count -ne 9 -or
        $manifest.productCode -cne '{1B7CABF1-02E2-4A43-97F4-5EB98FBE2A3C}' -or
        (Get-FileHash -LiteralPath $exe).Hash -cne $entry[0].sha256) { throw 'Unexpected retest executable' }
    foreach ($file in $exe,"$release\LocalSweep-1.0.1-win-x64.msi") {
        $sig=Get-AuthenticodeSignature -LiteralPath $file -ErrorAction Stop
        if ($sig.Status -ne 'Valid' -or !$sig.TimeStamperCertificate -or $sig.SignatureType -ne 'Authenticode' -or
            $sig.SignerCertificate.Thumbprint -cne $Approval.signer -or
            $sig.SignerCertificate.Subject -eq $sig.SignerCertificate.Issuer) { throw 'Trusted timestamped retest signatures required' }
    }
}

function Assert-RetestStart([string]$Work,[string]$Build,[string]$Pin,[string]$Observation,[string]$Descriptor) {
    $machine=Split-Path -Leaf $Work
    Confirm-ClientLab (Get-RegisteredLab) (Split-Path -Parent $Work) $machine
    foreach ($name in 'retest-attempt.lock','before-retest.vmx.backup') {
        if (Test-Path -LiteralPath "$Work\$name") { throw 'Retest already reserved. Inspect evidence. Never replay.' }
    }
    $a=Read-RetestApproval $Build $Pin $machine (Split-Path -Leaf $Build).Substring(6)
    Assert-RetestWindow $a ([DateTimeOffset]::UtcNow.ToUnixTimeSeconds())
    if ($Observation -cne $a.observation -or $Descriptor -cne $a.descriptor) { throw 'Retest disk approval mismatch' }
    $revision=& git --no-optional-locks -C "$PSScriptRoot\.." rev-parse HEAD
    if ($LASTEXITCODE -or $revision -cne $a.commit) { throw 'Wrong retest source commit' }
    $changes=& git --no-optional-locks -C "$PSScriptRoot\.." status --porcelain --untracked-files=all -- src lab packaging engine Build.ps1
    if ($LASTEXITCODE -or $changes) { throw 'Uncommitted retest source' }
    Assert-RetestHistory $Work $a
    Assert-RetestSignatures $Build $a
    Assert-LocalFile "$Work\lab.vmx"
    if ((Get-FileHash -LiteralPath "$Work\lab.vmx").Hash -cne (Get-FileHash -LiteralPath "$Work\before-run.vmx.backup").Hash -or
        (Get-ChildItem -LiteralPath $Work -Force | Where-Object { $_.Extension -in '.lck','.vmsn','.vmss','.vmem' })) {
        throw 'Expected the original stopped pre-test configuration'
    }
    if ((Get-RetestBaselineHash $Work) -cne $a.baseline) { throw 'Full pre-test baseline mismatch' }
    Assert-RetestWindow $a ([DateTimeOffset]::UtcNow.ToUnixTimeSeconds())
    return $a
}

function New-RetestReservation([string]$Work,[string]$Id,$Approval,[string]$Pin) {
    if ($Id -cnotmatch '\A[0-9a-f]{32}\z' -or (Test-Path -LiteralPath "$Work\$Id.log") -or
        (Test-Path -LiteralPath "$Work\before-retest.vmx.backup")) { throw 'Retest output already exists' }
    Assert-LocalFile "$Work\$Id.iso"
    $isoHash=(Get-FileHash -LiteralPath "$Work\$Id.iso").Hash
    $at=[DateTimeOffset]::UtcNow.ToUnixTimeSeconds()
    Assert-RetestWindow $Approval $at
    $record="$Id $Pin $($Approval.batch) $at $isoHash"
    Write-RetestReservation $Work $record
    return $record
}

function Write-RetestReservation([string]$Work,[string]$Record) {
    $stream=[IO.File]::Open("$Work\retest-attempt.lock",'CreateNew','Write','None')
    try {
        $stream.Write([Text.Encoding]::ASCII.GetBytes($record))
        $stream.Flush($true)
    } finally { $stream.Dispose() }
}

# Match the release input's raw ASCII and 16384-character Base64 limit.
# Remove at most one line ending, so extra empty records still fail strict counting.
function ConvertFrom-RetestReceipt([byte[]]$Bytes) {
    if (!$Bytes.Length -or $Bytes.Length -gt 12288) { throw 'Invalid retest receipt size' }
    $text=[Text.Encoding]::GetEncoding(28591).GetString($Bytes)
    if ($text -cmatch '[^\x20-\x7E\r\n]|\r(?!\n)') { throw 'Invalid retest receipt encoding' }
    return ($text -creplace '\r?\n\z','') -csplit '\r?\n'
}

function Assert-RetestTranscript([byte[]]$Bytes,[string]$Machine,[string]$Id,[string]$Msi,[string]$Batch,[string]$Product) {
    $lines=@(ConvertFrom-RetestReceipt $Bytes)
    if (!(Test-ClientReceipt $lines $Machine $Id $Msi $Batch $Product)) {
        throw 'Incomplete or mismatched single retest. Never replay.'
    }
}

function Read-RetestReservation([string]$Work,$Approval,[string]$Pin) {
    Assert-LocalFile "$Work\retest-attempt.lock"
    $result=Read-RetestRecord ([IO.File]::ReadAllText("$Work\retest-attempt.lock")) $Approval $Pin
    $id=$result.id
    Assert-LocalFile "$Work\$id.iso"
    if ((Get-FileHash -LiteralPath "$Work\$id.iso").Hash -cne $result.isoHash) { throw 'Retest disc changed' }
    return $id
}

function Read-RetestRecord([string]$Record,$Approval,[string]$Pin) {
    if ($record -cnotmatch '\A([0-9a-f]{32}) ([A-F0-9]{64}) ([A-F0-9]{64}) ([0-9]{10}) ([A-F0-9]{64})\z' -or
        $Matches[2] -cne $Pin -or $Matches[3] -cne $Approval.batch) { throw 'Unmatched retest reservation' }
    $id=$Matches[1]; $at=[long]$Matches[4]; $isoHash=$Matches[5]
    Assert-RetestWindow $Approval $at
    return @{id=$id;isoHash=$isoHash}
}
