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
function Get-LabConfig([string]$machine,[string]$isoFile) {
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
    return $config
}
function Assert-PrivateDisk([string]$work) {
    Assert-LocalFile "$work\disk.vmdk"
    $descriptor=Get-Content -LiteralPath disk.vmdk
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
