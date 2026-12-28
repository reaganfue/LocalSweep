# PowerShell 7, VMware Workstation. Never accept a VMX, physical disk or existing VM.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Iso,
    [Parameter(Mandatory)][ValidatePattern('^[0-9a-fA-F]{64}$')][string]$IsoHash,
    [switch]$Start,
    [switch]$AcceptServerEvaluation
)
$ErrorActionPreference='Stop'
. "$PSScriptRoot\LabHardware.ps1"
if (!$AcceptServerEvaluation) { throw 'Evaluation terms not accepted' }
Assert-LocalFile $Iso
$isoFile=(Get-Item -LiteralPath $Iso).FullName
if ($isoFile -notmatch '\.iso$' -or (Get-FileHash -LiteralPath $isoFile).Hash -ne $IsoHash) { throw 'Unexpected media' }
$machine='LS'+[guid]::NewGuid().ToString('N').Substring(0,12).ToUpperInvariant()
$work=Join-Path $workspace "artifacts\$machine"
$seed=Join-Path $work 'seed'
[void](New-Item -ItemType Directory -Path $work)
[void](New-Item -ItemType Directory -Path $seed)
$answer=(Get-Content -Raw -LiteralPath "$PSScriptRoot\Autounattend.template.xml").Replace('__MACHINE__',$machine).Replace('__PASSWORD__',('Ev9!'+[guid]::NewGuid().ToString('N')))
$null=[xml]$answer
[IO.File]::WriteAllText("$seed\Autounattend.xml",$answer)
Copy-Item -LiteralPath "$PSScriptRoot\LabStart.ps1" -Destination $seed
[IO.File]::WriteAllText("$seed\machine.txt",$machine)
Assert-LocalFile "$seed\machine.txt"
Push-Location -LiteralPath $work
try {
    & "$vmware\mkisofs.exe" -quiet -J -R -iso-level 3 -V LOCALSWEEP -o setup.iso seed
    if ($LASTEXITCODE -ne 0) { throw 'Setup media creation failed' }
    & "$vmware\vmware-vdiskmanager.exe" -c -s 48GB -a lsilogic -t 1 disk.vmdk
    if ($LASTEXITCODE -ne 0) { throw 'Private virtual disk creation failed' }
    $config=Get-LabConfig $machine $isoFile
    $path="$work\lab.vmx"
    [IO.File]::WriteAllText($path,$config)
    [IO.File]::WriteAllText("$work\initial.txt",$config)
    Assert-LocalFile $path
    Assert-LocalFile "$work\setup.iso"
    $extentCount=Assert-PrivateDisk $work
    if ([IO.File]::ReadAllText($path) -cne $config -or (Test-Path setup.log)) { throw 'Configuration changed' }
    Write-Output "$machine verified offline hardware and $extentCount sparse extents"
    if ($Start) {
        & "$vmware\vmrun.exe" -T ws start $path nogui
        if ($LASTEXITCODE -ne 0) { throw 'Check vmware.log and vmrun list before continuing' }
    }
} finally { Pop-Location }
