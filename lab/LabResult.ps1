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
