# Runs only on a newly provisioned offline lab guest. No host action on refusal.
$ErrorActionPreference='Stop'
$media=[IO.DriveInfo]::new($PSScriptRoot)
if ($media.DriveType -ne 'CDRom' -or $media.VolumeLabel -ne 'LOCALSWEEP') { throw 'Expected lab optical media' }
$machine=[IO.File]::ReadAllText("$PSScriptRoot\machine.txt")
if ($machine -cnotmatch '^LS[A-F0-9]{12}$' -or $env:COMPUTERNAME -cne $machine) { throw 'Wrong guest' }
$system=Get-CimInstance Win32_ComputerSystem
$disks=@(Get-CimInstance Win32_DiskDrive)
$drives=@([IO.DriveInfo]::GetDrives() | Where-Object DriveType -ne CDRom)
if ($system.Manufacturer -notlike 'VMware*' -or $system.Model -notlike 'VMware*' -or
    $disks.Count -ne 1 -or $disks[0].Model -notlike '*VMware*' -or $disks[0].InterfaceType -ne 'SCSI' -or
    $drives.Count -ne 1 -or $drives[0].Name -ne 'C:\' -or $drives[0].VolumeLabel -ne 'LocalSweepLab' -or
    (Get-CimInstance Win32_NetworkAdapterConfiguration -Filter 'IPEnabled=True') -or
    (Get-CimInstance Win32_NetworkAdapter -Filter 'PhysicalAdapter=True') -or
    (Get-Service -Name VMTools -ErrorAction SilentlyContinue)) { throw 'Not an isolated lab' }

$os=Get-CimInstance Win32_OperatingSystem
$tpm=Get-CimInstance -Namespace root\CIMV2\Security\MicrosoftTpm -ClassName Win32_Tpm
if ($os.ProductType -ne 1 -or $os.BuildNumber -ne '26100' -or $os.Caption -notlike 'Microsoft Windows 11 Enterprise*' -or
    !(Confirm-SecureBootUEFI) -or $tpm.SpecVersion -notlike '2.0*' -or !$tpm.IsEnabled_InitialValue) {
    throw 'Not supported Windows 11 hardware'
}
$setup=!(Test-Path -LiteralPath "$PSScriptRoot\run.txt")
$id=if ($setup) { 'setup' } else { [IO.File]::ReadAllText("$PSScriptRoot\run.txt") }
if (!$setup -and $id -cnotmatch '^[0-9a-f]{32}$') { throw 'Bad run ID' }
$lock=[IO.File]::Open("C:\LocalSweep-$id.lock",[IO.FileMode]::CreateNew)
$lock.Dispose()
$port=[IO.Ports.SerialPort]::new('COM1',115200,'None',8,'One')
$port.WriteTimeout=10000
$port.Open()
function Send-Result([string]$message) {
    $port.WriteLine("$machine $id $message")
    $port.BaseStream.Flush()
}
try {
    Send-Result ("ISOLATED " + [Environment]::OSVersion.Version + " " + (Get-CimInstance Win32_OperatingSystem).Caption)
    if ($setup) {
        $startup=[Environment]::GetFolderPath('Startup')
        $command='@for %%D in (D E F G H) do @if exist %%D:\run.txt powershell.exe -NoProfile -ExecutionPolicy Bypass -File %%D:\LabStart.ps1'
        $writer=[IO.StreamWriter]::new([IO.File]::Open("$startup\LocalSweepLab.cmd",[IO.FileMode]::CreateNew))
        try { $writer.WriteLine($command) } finally { $writer.Dispose() }
        Send-Result 'READY'
    } else {
        if (!(Test-Path 'C:\LocalSweep-setup.lock')) { throw 'Missing initial boot' }
        . "$PSScriptRoot\GuestLicense.ps1"
        $products=@(Get-CimInstance -ClassName SoftwareLicensingProduct -ErrorAction Stop -Filter "ApplicationID='55c92734-d682-4d71-983e-d6ec3f16059f' AND PartialProductKey IS NOT NULL" -Property ApplicationID,LicenseFamily,LicenseIsAddon,LicenseStatus,EvaluationEndDate)
        Assert-GuestLicense $products ([datetime]::UtcNow)
        $env:LOCALSWEEP_GUEST_RUN=$id
        $probe="$PSScriptRoot\probe\LocalSweep.GuestProbe.exe"
        if ((Get-FileHash -LiteralPath $probe).Hash -ne [IO.File]::ReadAllText("$PSScriptRoot\probe.sha256")) { throw 'Probe changed' }
        & $probe | ForEach-Object { Send-Result $_ }
        if ($LASTEXITCODE -ne 0) { throw "Probe failed $LASTEXITCODE" }
        Send-Result 'COMPLETE'
    }
} catch {
    Send-Result ("FAILED " + $_.Exception.Message)
} finally {
    Start-Sleep -Seconds 2
    $port.Close()
    & "$env:SystemRoot\System32\shutdown.exe" /s /t 5
}
