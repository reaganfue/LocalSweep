# Read-only. Require the whole ordered sequence, never just the last line.
function Test-LabReceipt([string[]]$Lines,[string]$Machine,[string]$Run,[string]$Hash,[string]$Product) {
    if ($Machine -cnotmatch '^LS[A-F0-9]{12}$' -or $Run -cnotmatch '^[a-f0-9]{32}$' -or
        $Hash -cnotmatch '^[0-9A-F]{64}$' -or $Product -cne '{3255D127-6CDC-4BE4-A182-5A5614F5D44D}') { return $false }
    $prefix="$Machine $Run "
    if ($Lines.Count -ne 26 -or
        $Lines[20] -cnotmatch "^$($prefix)SHELL IDENTITY (CASE|EXACT)$" -or
        $Lines[17] -cnotmatch "^$($prefix)PASS DISK-HEALTH disk-health:1:1:0:0:0$" -or
        $Lines[18] -cnotmatch "^$($prefix)PASS DNS dns:[0-9]+:[0-9]+$" -or
        $Lines[9] -cnotmatch "^$($prefix)RECYCLE STATUS (00000000|00270008)$" -or
        $Lines[10] -cnotmatch "^$($prefix)RESTORE STATUS (00000000|00270008)$") { return $false }
    $required=@(
        'EDITION ServerStandardEval BUILD 26100'
        "MSI $Hash"
        'install exit=0'
        "PASS INSTALLED-HASHES-9 $Product"
        'PASS OFFLINE-GUI'
        'uninstall exit=0'
        'PASS MSI'
        'PASS LOCK-ACL'
        $Lines[9].Substring($prefix.Length)
        $Lines[10].Substring($prefix.Length)
        'PASS SINGLE'
        'PASS CANCEL-AFTER-ONE'
        'PASS CONFLICT'
        'PASS BATCH-100'
        'PASS RECYCLE-RESTORE'
        'PASS STATUS'
        $Lines[17].Substring($prefix.Length)
        $Lines[18].Substring($prefix.Length)
        'PASS OPTIMIZE volume:Healthy'
        $Lines[20].Substring($prefix.Length)
        'PASS SYSTEM'
        'PASS PROJECT'
        'PASS ANALYSIS'
        'PASS INSTALLER'
        'COMPLETE'
    )
    if ($Lines.Count -ne 1+$required.Count -or
        $Lines[0] -cnotmatch "^$($prefix)ISOLATED [0-9.]+ Microsoft Windows Server 2025 Standard Evaluation$") { return $false }
    for ($i=0;$i -lt $required.Count;$i++) {
        if ($Lines[$i+1] -cne $prefix+$required[$i]) { return $false }
    }
    return $true
}

# Client receipts are deliberately incompatible with the historical Server evidence.
$baselineDigest='702DD2D099489F6171B0571EA411AEFFDDA99F88906994F859D8B6F2FBAE8526'
$thirdDigest='6DC822569E777D9A3ECD5FFCBC22B55600AF87E6C5D9810A64E8566CF5A4AF9F'
function Test-ClientReceipt([string[]]$Lines,[string]$Machine,[string]$Run,[string]$Hash,[string]$Batch,[string]$Product) {
    if ($Machine -cnotmatch '^LS[A-F0-9]{12}$' -or $Run -cnotmatch '^[a-f0-9]{32}$' -or
        $Hash -cnotmatch '^[0-9A-F]{64}$' -or $Batch -cnotmatch '^[0-9A-F]{64}$' -or
        $Product -cne '{43EAC42B-8520-435B-B715-6231FE9EF06F}') { return $false }
    $expected=Get-ClientPatterns $Hash $Batch $Product
    if ($Lines.Count -ne $expected.Count) { return $false }
    for ($i=0;$i -lt $expected.Count;$i++) {
        if ($Lines[$i] -cnotmatch ("\A$Machine $Run "+$expected[$i]+'\z')) { return $false }
    }
    return $true
}

function Get-ClientPatterns([string]$Hash,[string]$Batch,[string]$Product) {
    @(
        'ISOLATED 10\.0\.26100\.0 Microsoft Windows 11 Enterprise (LTSC (2024 )?)?Evaluation'
        'EDITION EnterpriseSEval BUILD 26100'
        "BATCH $Batch BASE $baselineDigest THIRD $thirdDigest"
        "MSI $Hash"
        'baseline exit=0'
        'upgrade exit=0'
        ('PASS INSTALLED-HASHES-9 '+[regex]::Escape($Product))
        'downgrade exit=1603'
        'PASS UPGRADE'
        'PASS OFFLINE-GUI'
        'uninstall exit=0'
        'PASS MSI'
        'third-install exit=0'
        'third-uninstall exit=0'
        'PASS THIRD'
        'PASS LOCK-ACL'
        'RECYCLE STATUS (00000000|00270008)'
        'RESTORE STATUS (00000000|00270008)'
        'PASS SINGLE'
        'PASS CANCEL-AFTER-ONE'
        'PASS CONFLICT'
        'PASS BATCH-100'
        'PASS RECYCLE-RESTORE'
        'PASS STATUS'
        'PASS DISK-HEALTH disk-health:1:1:0:0:0'
        'PASS DNS dns:[0-9]+:[0-9]+'
        'PASS OPTIMIZE volume:Healthy'
        'SHELL IDENTITY (CASE|EXACT)'
        'PASS SYSTEM'
        'PASS PROJECT'
        'PASS ANALYSIS'
        'PASS INSTALLER'
        'COMPLETE'
    )
}

# Supplemental checks do not satisfy the single-launch release gate.

function Test-ProjectStop($First,$Middle,$Machine,$Run,$NextId,$Hash,$Batch,$Product) {
    if ($NextId -cnotmatch '^[a-f0-9]{32}$' -or $NextId -eq $Run -or $Middle.Count -ne 24 -or
        !(Test-ThirdStop $First $Machine $Run $Hash $Batch $Product)) { return $false }
    $full=Get-ClientPatterns $Hash $Batch $Product
    $expected=$full[0..3]+@("CONTINUE THIRD $Run")+$full[12..28]
    for ($i=0;$i -lt $expected.Count;$i++) {
        if ($Middle[$i] -cnotmatch ("\A$Machine $NextId "+$expected[$i]+'\z')) { return $false }
    }
    $reason=[Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes('請選擇本機固定磁碟上的專案或專案集合，不支援磁碟根目錄、連結或受保護位置。'))
    return ($Middle[22] -ceq "$Machine $NextId FAIL PROJECT IOException 80131620 $reason" -and
        $Middle[23] -ceq "$Machine $NextId FAILED Probe failed 1")
}

function Test-ProjectSupplement($First,$Middle,$Tail,$Machine,$Run,$NextId,$LastId,$Hash,$Batch,$Product) {
    if ($LastId -cnotmatch '^[a-f0-9]{32}$' -or $LastId -in $Run,$NextId -or
        !(Test-ProjectStop $First $Middle $Machine $Run $NextId $Hash $Batch $Product)) { return $false }
    $full=Get-ClientPatterns $Hash $Batch $Product
    $expected=$full[0..3]+@("CONTINUE PROJECT $NextId")+$full[29..($full.Length-1)]
    if ($Tail.Count -ne $expected.Count) { return $false }
    for ($i=0;$i -lt $expected.Count;$i++) {
        if ($Tail[$i] -cnotmatch ("\A$Machine $LastId "+$expected[$i]+'\z')) { return $false }
    }
    return $true
}

function Test-ThirdStop([string[]]$First,[string]$Machine,[string]$Run,[string]$Hash,[string]$Batch,[string]$Product) {
    if ($Machine -cnotmatch '^LS[A-F0-9]{12}$' -or $Run -cnotmatch '^[a-f0-9]{32}$' -or
        $Hash -cnotmatch '^[0-9A-F]{64}$' -or $Batch -cnotmatch '^[0-9A-F]{64}$' -or
        $Product -cnotin '{1B7CABF1-02E2-4A43-97F4-5EB98FBE2A3C}','{43EAC42B-8520-435B-B715-6231FE9EF06F}' -or $First.Count -notin 13,14) { return $false }
    $prefix="$Machine $Run "
    $expected=Get-ClientPatterns $Hash $Batch $Product
    for($i=0;$i -lt 12;$i++){
        if ($First[$i] -cnotmatch ("\A"+$prefix+$expected[$i]+'\z')) { return $false }
    }
    if ($First.Count -eq 13) {
        # The installer help window can hold the output pipe open after the
        # timeout. No success or CLI exit may be inferred from this record.
        return $First[12] -ceq ($prefix+'FAIL THIRD TimeoutException 80131505 VGhlIG9wZXJhdGlvbiBoYXMgdGltZWQgb3V0Lg==')
    }
    return ($First[12] -cmatch ("\A"+$prefix+'FAIL THIRD TimeoutException 80131505 [A-Za-z0-9+/]+={0,2}\z') -and
        $First[13] -ceq ($prefix+'FAILED Probe failed 1'))
}

function Test-ThirdSupplement([string[]]$First,[string[]]$Rest,[string]$Machine,[string]$Run,[string]$NextId,[string]$Hash,[string]$Batch,[string]$Product) {
    if ($NextId -cnotmatch '^[a-f0-9]{32}$' -or $NextId -eq $Run -or
        !(Test-ThirdStop $First $Machine $Run $Hash $Batch $Product)) { return $false }
    $full=Get-ClientPatterns $Hash $Batch $Product
    $expected=$full[0..3]+@("CONTINUE THIRD $Run")+$full[12..($full.Length-1)]
    if ($Rest.Count -ne $expected.Count) { return $false }
    for ($i=0;$i -lt $Rest.Count;$i++) {
        if ($Rest[$i] -cnotmatch ("\A$Machine $NextId "+$expected[$i]+'\z')) { return $false }
    }
    return $true
}
