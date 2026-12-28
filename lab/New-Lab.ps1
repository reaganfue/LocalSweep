# PowerShell 7, VMware Workstation. Never accept a VMX, physical disk or existing VM.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Iso,
    [Parameter(Mandatory)][ValidatePattern('^[0-9a-fA-F]{64}$')][string]$IsoHash,
    [Parameter(Mandatory)][string]$LabRoot,
    [switch]$UnattendedBoot,
    [switch]$Start,
    [switch]$AcceptClientEvaluation
)
$ErrorActionPreference='Stop'
. "$PSScriptRoot\LabHardware.ps1"
if (!$AcceptClientEvaluation) { throw 'Evaluation terms not accepted' }
$LabRoot=(Get-Item -LiteralPath $LabRoot).FullName
if ($LabRoot -notmatch '^[A-Za-z]:\\LocalSweepLab-[a-zA-Z0-9_-]+$' -or
    (Get-Item -LiteralPath $LabRoot).Attributes -band [IO.FileAttributes]::ReparsePoint -or
    [IO.DriveInfo]::new($LabRoot).DriveType -ne 'Fixed') { throw 'Expected dedicated local lab folder' }
$prior=@(Get-LabResources $LabRoot)
$prior | Format-Table Machine,System,State,DiskBytes,Media | Out-Host
Assert-LabCreation $prior
$binding=Get-RegisteredLab
if ($binding) { throw "Already reserved: $($binding.Machine). Inspect that guest and its media before proceeding." }
Assert-LocalFile $Iso
$isoFile=(Get-Item -LiteralPath $Iso).FullName
if ($isoFile -notmatch '\.iso$' -or (Get-FileHash -LiteralPath $isoFile).Hash -ne $IsoHash) { throw 'Unexpected media' }
$machine='LS'+[guid]::NewGuid().ToString('N').Substring(0,12).ToUpperInvariant()
Register-ClientLab $LabRoot $machine
$work=Join-Path $LabRoot $machine
$seed=Join-Path $work 'seed'
[void](New-Item -ItemType Directory -Path $work)
[void](New-Item -ItemType Directory -Path $seed)
if ($UnattendedBoot) {
    # English LTSC 2024 evaluation, build 26100.1742. Select Microsoft's own
    # efisys_noprompt.bin as the El Torito EFI image on a private copy only.
    # No boot program, Windows file, signature or hardware check is changed.
    $source=[IO.File]::OpenRead($isoFile)
    try {
        $block=2048
        $header=[byte[]]::new(5MB)
        $source.ReadExactly($header,0,$header.Length)
        $partition=[BitConverter]::ToUInt32($header,259*$block+188)
        $entry=($partition+[BitConverter]::ToUInt32($header,813499-15))*$block
        $details=$entry+176+[BitConverter]::ToUInt32($header,$entry+168)
        $offset=$partition+[BitConverter]::ToUInt32($header,$details+4)
        $catalog=[BitConverter]::ToUInt32($header,17*$block+71)*$block
        if ($source.Length -ne 5112850432 -or $partition -ne 304 -or $catalog -ne 22*$block -or
            [Text.Encoding]::BigEndianUnicode.GetString($header,813499,38) -cne 'efisys_noprompt.bin' -or
            [BitConverter]::ToUInt32($header,$details) -ne 1474560 -or $offset -ne 2478338 -or
            $header[$catalog+65] -ne 0xEF -or [BitConverter]::ToUInt32($header,$catalog+104) -ne 536) {
            throw 'Unrecognized Windows installation media layout'
        }
        $source.Position=$offset*$block
        $boot=[byte[]]::new(512)
        $source.ReadExactly($boot,0,512)
        if ([Text.Encoding]::ASCII.GetString($boot,54,5) -cne 'FAT12' -or
            [BitConverter]::ToUInt16($boot,510) -ne 0xAA55) { throw 'Invalid EFI system image' }
        $source.Position=$header.Length
        [BitConverter]::GetBytes([uint32]$offset).CopyTo($header,$catalog+104)
        $isoFile="$work\install.iso"
        $output=[IO.File]::Open($isoFile,[IO.FileMode]::CreateNew)
        try { $output.Write($header); $source.CopyTo($output); $output.Flush($true) }
        finally { $output.Dispose() }
        Assert-LocalFile $isoFile
    } finally { $source.Dispose() }
}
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
    & "$vmware\vmware-vdiskmanager.exe" -c -s 72GB -a lsilogic -t 1 disk.vmdk
    if ($LASTEXITCODE -ne 0) { throw 'Private virtual disk creation failed' }
    $config=Get-LabConfig $machine $isoFile -Client
    $path="$work\lab.vmx"
    [IO.File]::WriteAllText($path,$config)
    [IO.File]::WriteAllText("$work\initial.txt",$config)
    Assert-LocalFile $path
    Assert-LocalFile "$work\setup.iso"
    $extentCount=Assert-PrivateDisk $work
    if ([IO.File]::ReadAllText($path) -cne $config -or (Test-Path setup.log)) { throw 'Configuration changed' }
    Write-Output "$machine verified offline hardware and $extentCount sparse extents"
    if ($Start) {
        # Workstation 16.2 adds the vTPM when vmware.exe opens the powered-off VM.
        # Starting via vmrun nogui alone does not provision it.
        Start-Process -FilePath "$vmware\vmware.exe" -ArgumentList @('-x',$path) -WindowStyle Hidden
    }
} finally { Pop-Location }
