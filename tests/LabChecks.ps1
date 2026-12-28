# A synthetic serial transcript, no guest, installer, disk or Shell operation.
$ErrorActionPreference='Stop'
$lab=Join-Path (Split-Path -Parent $PSScriptRoot) 'lab'
$machine='LS0123456789AB'
$run='a'*32
$hash='B'*64
$product='{3255D127-6CDC-4BE4-A182-5A5614F5D44D}'
$messages=@(
    'ISOLATED 10.0.26100.0 Microsoft Windows Server 2025 Standard Evaluation'
    'EDITION ServerStandardEval BUILD 26100'
    "MSI $hash"
    'install exit=0'
    "PASS INSTALLED-HASHES-9 $product"
    'PASS OFFLINE-GUI'
    'uninstall exit=0'
    'PASS MSI'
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
if (Test-Path -LiteralPath "$lab\LabResult.ps1") { . "$lab\LabResult.ps1" }
function Accepted([string[]]$transcript) {
    if (!(Get-Command Test-LabReceipt -CommandType Function -ErrorAction SilentlyContinue)) { return $false }
    Test-LabReceipt $transcript $machine $run $hash $product
}
if (!(Accepted $lines)) { throw 'Failed to recognize complete receipt for current payload' }
Write-Host 'PASS synthetic complete receipt'
function Deny([string]$case,[string[]]$transcript) {
    if (Accepted $transcript) { throw "Accepted $case" }
    Write-Host "PASS rejected $case"
}
if (!(Accepted ($lines -replace 'IDENTITY CASE','IDENTITY EXACT'))) { throw 'Rejected exact case receipt' }
Write-Host 'PASS same identity and spelling'
Deny 'missing tail' $lines[0..24]
Deny 'missing identity' ($lines | Where-Object { $_ -notmatch 'SHELL IDENTITY' })
Deny 'data from a different directory' ($lines -replace 'IDENTITY CASE','IDENTITY MISMATCH')
Deny 'missing analysis handoff' ($lines | Where-Object { $_ -notmatch 'PASS ANALYSIS' })
Deny 'missing installer' ($lines | Where-Object { $_ -notmatch 'PASS INSTALLER' })
Deny 'missing volume' ($lines | Where-Object { $_ -notmatch 'PASS OPTIMIZE' })
Deny 'missing system' ($lines | Where-Object { $_ -notmatch 'PASS SYSTEM' })
Deny 'missing project' ($lines | Where-Object { $_ -notmatch 'PASS PROJECT' })
Deny 'invalid dns' ($lines -replace 'dns:1:0','dns:ok')
Deny 'invalid health' ($lines -replace 'disk-health:1:1:0:0:0','disk-health:1:0:0:0:0')
Deny 'recycle failed' ($lines -replace '00270008','80270008')
Deny 'restore extra status' ($lines -replace 'RESTORE STATUS 00000000','RESTORE STATUS 00000001')
Deny 'missing recycle status' ($lines | Where-Object { $_ -notmatch 'RECYCLE STATUS' })
Deny 'wrong execution' ($lines -replace $run,('c'*32))
Deny 'wrong machine' ($lines -replace $machine,'LSABCDEF123456')
Deny 'wrong build hash' ($lines -replace $hash,('D'*64))
Deny 'wrong edition' ($lines -replace 'ServerStandardEval','ServerDatacenter')
Deny 'uninstall failed' ($lines -replace 'uninstall exit=0','uninstall exit=1603')
Deny 'missing cancel' ($lines | Where-Object { $_ -notmatch 'CANCEL' })
Deny 'injected completion' ($lines+$lines[25])
Deny 'reordered lines' ($lines[0..3]+$lines[5,4]+$lines[6..25])
