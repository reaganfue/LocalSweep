$vmware='C:\Program Files (x86)\VMware\VMware Workstation'
$workspace=Split-Path -Parent $PSScriptRoot
function Assert-LocalFile([string]$path) {
    $file=Get-Item -LiteralPath $path -Force
    if ($file.PSIsContainer -or $file.FullName -notmatch '^[a-z]:\\' -or
        [IO.DriveInfo]::new($file.FullName).DriveType -ne 'Fixed') { throw 'Expected local file' }
    for ($item=$file; $item; $item=if ($item.PSIsContainer) { $item.Parent } else { $item.Directory }) {
        if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Link refused' }
    }
}
# The registration stays on the owner's computer. Reserve once across all
# lab roots, including concurrent setup attempts. An unreadable claim blocks setup.
$clientLabFile=Join-Path $workspace 'artifacts\Windows11Lab.json'
function Get-RegisteredLab {
    if (!(Test-Path -LiteralPath $clientLabFile)) {
        if (Test-Path -LiteralPath "$workspace\artifacts\Windows11Lab.md") { throw 'Missing lab registration. Check the local handoff.' }
        return
    }
    Assert-LocalFile $clientLabFile
    $record=Get-Content -LiteralPath $clientLabFile -Raw | ConvertFrom-Json
    if ($record.LabRoot -notmatch '^[A-Za-z]:\\LocalSweepLab-[a-zA-Z0-9_-]+$' -or
        $record.Machine -cnotmatch '^LS[A-F0-9]{12}$') { throw 'Check existing Windows11Lab.json before proceeding' }
    return $record
}
function Register-ClientLab([string]$LabRoot,[string]$Machine) {
    $content=[Text.Encoding]::UTF8.GetBytes(([ordered]@{LabRoot=$LabRoot;Machine=$Machine} | ConvertTo-Json))
    $parent=[IO.Directory]::CreateDirectory((Split-Path -Parent $clientLabFile))
    if ($parent.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Linked project output directory' }
    $reservation=[IO.File]::Open($clientLabFile,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
    try { $reservation.Write($content); $reservation.Flush($true) } finally { $reservation.Dispose() }
}
function Confirm-ClientLab($Binding,[string]$LabRoot,[string]$Machine) {
    if (!$Binding -or $Binding.Machine -cne $Machine -or $Binding.LabRoot -ine $LabRoot) {
        throw 'Use the registered Windows 11 guest only. See artifacts\Windows11Lab.md.'
    }
}

# Inspect the requested lab folder and the historical project area, even
# when an earlier VM is no longer listed by Workstation. No files are opened
# inside a linked directory, and no guest is powered on.
function Get-LabResources([string]$LabRoot) {
    $project=Join-Path $workspace 'artifacts'
    $binding=Get-RegisteredLab
    $locations=@($LabRoot,$binding.LabRoot,$project) | Where-Object {$_} | Sort-Object -Unique
    foreach ($path in $locations) {
        if (!(Test-Path -LiteralPath $path -PathType Container)) { continue }
        if ((Get-Item -LiteralPath $path -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw 'Refusing a linked lab folder'
        }
        foreach ($folder in Get-ChildItem -LiteralPath $path -Directory -Force -Filter 'LS*') {
            if ($folder.Name -notmatch '^LS[0-9A-F]{12}$') { continue }
            if (!($folder.Attributes -band [IO.FileAttributes]::ReparsePoint) -and
                !(Test-Path -LiteralPath (Join-Path $folder.FullName 'lab.vmx')) -and
                !(Test-Path -LiteralPath (Join-Path $folder.FullName 'disk.vmdk')) -and
                (Test-Path -LiteralPath (Join-Path $folder.FullName 'retired.txt'))) { continue }
            $os='Unknown'; $state='Unknown'; $size=$null; $media=$null
            if (!($folder.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
                $files=@(Get-ChildItem -LiteralPath $folder.FullName -File -Force)
                $size=($files | Where-Object Extension -eq '.vmdk' | Measure-Object Length -Sum).Sum
                $initial=Join-Path $folder.FullName 'initial.txt'
                if ($files.Name -contains 'initial.txt') {
                    Assert-LocalFile $initial
                    $source=Get-Content -LiteralPath $initial
                    if ($source -contains 'guestOS = "windows2019srv-64"') { $os='Server2025' }
                    if ($source -contains 'guestOS = "windows9-64"') { $os='Win11' }
                    $media=($source -match '^sata0:0\.fileName = "' -replace '^sata0:0\.fileName = "|"$','') -join ''
                }
                $state='Incomplete'
                if ($files.Name -contains 'attempt.lock') { $state='Reserved' }
                elseif ($files.Name -contains 'setup.log') {
                    $receipt=Join-Path $folder.FullName 'setup.log'
                    Assert-LocalFile $receipt
                    if ((Get-Content $receipt -Tail 1) -ceq "$($folder.Name) setup READY") { $state='Ready' }
                }
            }
            [pscustomobject]@{Machine=$folder.Name; System=$os; State=$state; DiskBytes=$size; Media=$media; Folder=$folder.FullName}
        }
    }
}

function Assert-LabCreation([object[]]$Resources) {
    $prior=@($Resources | Where-Object System -ne 'Server2025')
    if ($prior.Count) {
        throw "Existing client or unknown lab: $($prior.Machine -join ', '). Review these guests first. No VM, ISO or disk was created."
    }
}

function Get-LabConfig([string]$machine,[string]$isoFile,[switch]$Client) {
    $config=@"
.encoding = "UTF-8"
config.version = "8"
virtualHW.version = "19"
displayName = "$machine"
guestOS = "windows2019srv-64"
firmware = "bios"
bios.bootOrder = "hdd,cdrom"
numvcpus = "4"
cpuid.coresPerSocket = "4"
memsize = "4096"
pciBridge0.present = "TRUE"
pciBridge4.present = "TRUE"
pciBridge4.virtualDev = "pcieRootPort"
pciBridge4.functions = "8"
pciBridge5.present = "TRUE"
pciBridge5.virtualDev = "pcieRootPort"
pciBridge5.functions = "8"
pciBridge6.present = "TRUE"
pciBridge6.virtualDev = "pcieRootPort"
pciBridge6.functions = "8"
pciBridge7.present = "TRUE"
pciBridge7.virtualDev = "pcieRootPort"
pciBridge7.functions = "8"
scsi0.present = "TRUE"
scsi0.virtualDev = "lsisas1068"
scsi0:0.present = "TRUE"
scsi0:0.fileName = "disk.vmdk"
sata0.present = "TRUE"
sata0:0.present = "TRUE"
sata0:0.deviceType = "cdrom-image"
sata0:0.fileName = "$isoFile"
sata0:1.present = "TRUE"
sata0:1.deviceType = "cdrom-image"
sata0:1.fileName = "setup.iso"
floppy0.present = "FALSE"
ethernet0.present = "FALSE"
usb.present = "FALSE"
ehci.present = "FALSE"
usb_xhci.present = "FALSE"
sound.present = "FALSE"
vmci0.present = "FALSE"
printer0.present = "FALSE"
sharedFolder.maxNum = "0"
isolation.tools.hgfs.disable = "TRUE"
isolation.tools.copy.disable = "TRUE"
isolation.tools.paste.disable = "TRUE"
isolation.tools.dnd.disable = "TRUE"
serial0.present = "TRUE"
serial0.fileType = "file"
serial0.fileName = "setup.log"
serial0.tryNoRxLoss = "FALSE"
serial0.yieldOnMsrRead = "TRUE"
tools.syncTime = "FALSE"
mks.enable3d = "FALSE"
"@
    if ($Client) {
        $config=$config.Replace('windows2019srv-64','windows9-64').Replace('firmware = "bios"','firmware = "efi"')
        $config+=[Environment]::NewLine+@"
uefi.secureBoot.enabled = "TRUE"
managedVM.autoAddVTPM = "software"
bios.forceSetupOnce = "FALSE"
"@
    }
    return $config
}
function Assert-PrivateDisk([string]$work) {
    Assert-LocalFile "$work\disk.vmdk"
    $descriptor=Get-Content -LiteralPath "$work\disk.vmdk"
    $extents=@($descriptor | Where-Object { $_ -match '^(RW|RDONLY|NOACCESS)' })
    if ($descriptor -cnotcontains 'createType="twoGbMaxExtentSparse"' -or
        $descriptor -cnotcontains 'parentCID=ffffffff' -or $descriptor -match 'parentFileNameHint|physical|rawdisk' -or !$extents) {
        throw 'Expected private sparse disk without backing device'
    }
    foreach ($line in $extents) {
        if ($line -cnotmatch '^RW \d+ SPARSE "(disk-s\d{3}\.vmdk)"\s*$') { throw 'Unexpected extent' }
        Assert-LocalFile "$work\$($Matches[1])"
    }
    return $extents.Count
}

# Read only. Observe the existing disk while Workstation owns all extents.
function Get-ClientDiskObservation {
    $binding=Get-RegisteredLab
    if (!$binding) { throw 'Missing lab registration' }
    $machine=$binding.Machine
    $work=Join-Path $binding.LabRoot $machine
    $vmx="$work\lab.vmx"
    $running=@(& "$vmware\vmrun.exe" -T ws list)
    if ($LASTEXITCODE -or $running.Count -ne 2 -or $running[1] -cne $vmx -or
        !(Test-Path -LiteralPath "$work\disk.vmdk.lck")) { throw 'Expected only the registered running guest' }
    foreach ($file in 'lab.vmx','vmware.log','disk.vmdk','initial.txt') { Assert-LocalFile "$work\$file" }
    $null=Get-ClientRunConfig ([IO.File]::ReadAllText($vmx)) $machine ('1'*32)
    $media=@(Get-Content -LiteralPath "$work\initial.txt" | Where-Object { $_ -match '^sata0:0\.fileName = "' })
    if ($media.Count -ne 1 -or $media[0] -notmatch '^sata0:0\.fileName = "([^"]+\.iso)"$' -or
        (Get-LabConfig $machine $Matches[1] -Client) -cne [IO.File]::ReadAllText("$work\initial.txt") -or
        !(Select-String -LiteralPath "$work\vmware.log" -SimpleMatch "DISK: OPEN scsi0:0 '$work\disk.vmdk'" -Quiet)) {
        throw 'Original private disk required'
    }
    $parts=@(foreach ($i in 1..19) {
        $file=Join-Path $work ('disk-s{0:D3}.vmdk' -f $i)
        Assert-LocalFile $file
        try {
            [IO.File]::Open($file,'Open','Read','None').Dispose()
            throw 'Extent not in use'
        } catch [IO.IOException] { if (($_.Exception.HResult -band 65535) -ne 32) { throw } }
        $stream=[IO.File]::Open($file,'Open','Read','ReadWrite')
        $bytes=[byte[]]::new(24)
        try { $stream.ReadExactly($bytes,0,24) } finally { $stream.Dispose() }
        if ([Text.Encoding]::ASCII.GetString($bytes,0,4) -cne 'KDMV') { throw 'Invalid sparse extent' }
        $item=Get-Item -LiteralPath $file
        [ordered]@{Name=$item.Name; Sectors=[BitConverter]::ToInt64($bytes,12)
            Created=$item.CreationTimeUtc.Ticks.ToString(); Header=[Convert]::ToHexString($bytes)}
    })
    if (($parts | ForEach-Object { $_.Sectors } | Measure-Object -Sum).Sum -ne 150994944) { throw 'Wrong disk size' }
    [ordered]@{Machine=$machine; Path=$vmx; Initial=(Get-FileHash -LiteralPath "$work\initial.txt").Hash
        TimeUTC=[DateTime]::UtcNow; Parts=$parts}
}

# Workstation can seal the descriptor when it provisions the vTPM. In that
# case require independent pins for the live observation and the stopped
# descriptor. Never accept a different VMX, an extra disk or a linked extent.
function Assert-ClientDisk([string]$work,[string]$ObservationHash,[string]$DescriptorHash) {
    if (!$ObservationHash -or !$DescriptorHash) { throw 'Both independent disk pins are required' }
    $machine=Split-Path -Leaf $work
    Confirm-ClientLab (Get-RegisteredLab) (Split-Path -Parent $work) $machine
    foreach ($file in 'disk.vmdk','lab.vmx','initial.txt','vmware.log','disk-observation.json') {
        Assert-LocalFile "$work\$file"
    }
    $snapshot="$work\disk-observation.json"
    if ((Get-FileHash -LiteralPath $snapshot).Hash -cne $ObservationHash -or
        (Get-FileHash -LiteralPath "$work\disk.vmdk").Hash -cne $DescriptorHash -or
        (Get-ChildItem -LiteralPath $work -Force -Filter '*.vmdk').Count -ne 20 -or
        (Get-ChildItem -LiteralPath $work -Force -Filter '*.lck')) { throw 'Changed or busy private guest disk' }
    $record=Get-Content -LiteralPath $snapshot -Raw | ConvertFrom-Json
    $entries=Get-Content -LiteralPath "$work\vmware.log"
    if ($record.Machine -cne $machine -or $record.Path -cne "$work\lab.vmx" -or
        $record.Initial -cne (Get-FileHash -LiteralPath "$work\initial.txt").Hash -or
        $record.Parts.Count -ne 19 -or
        !($entries -match [regex]::Escape("DISK: OPEN scsi0:0 '$work\disk.vmdk'")) -or
        !($entries -match 'DISKUTIL: scsi0:0 : capacity=150994944 logical sector size=512') -or
        !($entries -match 'VMX exit \(0\)')) { throw 'No matching private disk session' }
    for ($i=1;$i -le 19;$i++) {
        $name='disk-s{0:D3}.vmdk' -f $i
        $part=$record.Parts[$i-1]
        $path=Join-Path $work $name
        Assert-LocalFile $path
        $file=Get-Item -LiteralPath $path
        $stream=[IO.File]::Open($path,'Open','Read','None')
        $header=[byte[]]::new(24)
        try { $stream.ReadExactly($header,0,24) } finally { $stream.Dispose() }
        $sectors=if ($i -eq 19) { 1179648 } else { 8323072 }
        if ($part.Name -cne $name -or $part.Created -cne $file.CreationTimeUtc.Ticks.ToString() -or
            $part.Sectors -ne $sectors -or [BitConverter]::ToInt64($header,12) -ne $sectors -or
            [Text.Encoding]::ASCII.GetString($header,0,4) -cne 'KDMV' -or
            [Convert]::ToHexString($header) -cne $part.Header) { throw "Private disk extent changed: $name" }
    }
    return 19
}

# Keep the existing guest's identity, firmware state and vTPM. Reject extra
# devices or an edited topology before selecting the read-only test disc.
function Get-ClientRunConfig([string]$Config,[string]$Machine,[string]$Id,[string]$Prior='') {
    if ($Prior) {
        if ($Prior -cnotmatch '^[a-f0-9]{32}$' -or $Prior -eq $Id -or
            !$Config.Contains('sata0:0.fileName = "'+$Prior+'.iso"') -or
            !$Config.Contains('serial0.fileName = "'+$Prior+'.log"') -or
            !$Config.Contains('sata0:1.present = "FALSE"')) { throw 'Unexpected prior disc or serial output' }
        # Normalize only in memory, then validate and replace both paths below.
        $Config=$Config.Replace('serial0.fileName = "'+$Prior+'.log"','serial0.fileName = "setup.log"').Replace(
            'sata0:1.present = "FALSE"','sata0:1.present = "TRUE"')
    }
    if ($Machine -cnotmatch '^LS[A-F0-9]{12}$' -or $Id -cnotmatch '^[a-f0-9]{32}$') { throw 'Bad lab identifiers' }
    $values=@{}
    foreach ($line in ($Config -split '\r?\n')) {
        if (!$line.Trim()) { continue }
        if ($line -notmatch '^([.\w:-]+)\s*=\s*"([^"]*)"\s*$') { throw 'Unexpected VMX syntax' }
        $key=$Matches[1]; $value=$Matches[2]
        if ($values.ContainsKey($key)) { throw 'Duplicate configuration key' }
        $values[$key]=$value
        if ($key -match '^(scsi|sata|nvme|ide|usb|ethernet|parallel|serial|floppy|sharedFolder|sound|printer|vmci|ehci)' -and
            $key -notmatch '^(scsi0(:0)?|sata0(:[01])?|serial0)\.' -and $key -ne 'sharedFolder.maxNum' -and
            !($key -match '\.present$' -and $value -eq 'FALSE')) { throw "Unexpected device $key" }
    }
    $required=@{
        'displayName'=$Machine; 'firmware'='efi'; 'uefi.secureBoot.enabled'='TRUE'; 'vtpm.present'='TRUE'
        'sharedFolder.maxNum'='0'; 'isolation.tools.hgfs.disable'='TRUE'; 'isolation.tools.copy.disable'='TRUE'
        'isolation.tools.paste.disable'='TRUE'; 'isolation.tools.dnd.disable'='TRUE'; 'ethernet0.present'='FALSE'
        'usb.present'='FALSE'; 'scsi0:0.fileName'='disk.vmdk'; 'sata0:0.deviceType'='cdrom-image'
        'sata0:1.deviceType'='cdrom-image'; 'sata0:1.present'='TRUE'
        'scsi0.present'='TRUE'; 'scsi0:0.present'='TRUE'; 'sata0.present'='TRUE'; 'serial0.present'='TRUE'
        'serial0.fileType'='file'; 'serial0.fileName'='setup.log'
    }
    foreach ($key in $required.Keys) {
        if ($required[$key] -cne $values[$key]) { throw "Changed guest setting $key" }
    }
    foreach ($device in 'sata0:0','serial0','scsi0:0') {
        $setting="$device.startConnected"
        if ($values.ContainsKey($setting) -and $values[$setting] -ne 'TRUE') { throw "Disconnected $device" }
    }
    if ($values['sata0:1.fileName'] -cnotin 'setup.iso','resume.iso' -or $values['scsi0:0.redo']) {
        throw 'Unexpected setup disc or disk overlay'
    }
    if ($values['sata0:0.fileName'] -notmatch '\.iso$' -or $values['sata0:0.present'] -ne 'TRUE') {
        throw 'No installation media'
    }
    $result=$Config -replace '(?im)^sata0:0\.fileName\s*=.*$',('sata0:0.fileName = "'+$Id+'.iso"')
    $result=$result -replace '(?im)^sata0:1\.present\s*=.*$','sata0:1.present = "FALSE"'
    return $result -replace '(?im)^serial0\.fileName\s*=.*$',('serial0.fileName = "'+$Id+'.log"')
}
