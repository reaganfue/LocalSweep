# Read-only contracts. Never invoke the guest entry point or installer here.
$ErrorActionPreference='Stop'
Set-Location (Split-Path -Parent $PSScriptRoot)
$failures=0
function Assert-Contract($name,$ok) {
    if ($ok) { "PASS $name" } else { "FAIL $name"; $script:failures++ }
}
function Read-Source($path) { if (Test-Path -LiteralPath $path) { Get-Content -LiteralPath $path -Raw } else { '' } }
Assert-Contract 'v1 product metadata' ((Read-Source src/LocalSweep.csproj) -match '<Version>1\.0\.2</Version>')
Assert-Contract 'DPI awareness' ((Read-Source src/app.manifest) -match 'PerMonitorV2')
$vm=(Read-Source lab/New-Lab.ps1)+(Read-Source lab/LabHardware.ps1)
Assert-Contract 'sparse private offline disk' ($vm.Contains('twoGbMaxExtentSparse') -and $vm.Contains('ethernet0.present = "FALSE"') -and $vm.Contains('parentCID=ffffffff') -and $vm.Contains('hgfs.disable = "TRUE"'))
$guest=Read-Source lab/LabStart.ps1
Assert-Contract 'reject host, require optical and one-shot' ($guest.Contains('Win32_DiskDrive') -and $guest.Contains('VMware') -and $guest.Contains('CDRom') -and $guest.Contains('CreateNew'))
$launch=Read-Source lab/Invoke-Lab.ps1
Assert-Contract 'single-use host reservation even across new run IDs' ($launch.Contains('attempt.lock') -and $launch.Contains('FileMode]::CreateNew') -and $launch.Contains('Start-Process') -and $launch.IndexOf('attempt.lock') -lt $launch.IndexOf('Start-Process'))
$probe=Read-Source lab/GuestProbe/Program.cs
Assert-Contract 'one attempt per guest independent of run ID' ($probe.Contains('LocalSweep-Probe.lock') -and $probe.Contains('EnterpriseSEval'))
Assert-Contract 'real recycle and restore with hash and conflict' ($probe.Contains('new WindowsRecycleBin()') -and $probe.Contains('CleanupExecution.Restore') -and $probe.Contains('SHA256') -and $probe.Contains('conflict'))
Assert-Contract 'native app dispatch with MSI exit and independent readback' ($probe.Contains('AppDispatch.Installer') -and $probe.Contains('AppPresence.Missing') -and $probe.Contains('ExitCode'))
Assert-Contract 'verified build output' ((Read-Source Build.ps1).Contains('Test-Package.ps1') -and (Read-Source Build.ps1).Contains('SHA256SUMS.txt'))
$release=Read-Source .github/workflows/release.yml
Assert-Contract 'release only by dispatch from accepted build' ($release.Contains('workflow_dispatch:') -and $release.Contains('build_run_id') -and $release.Contains('checksums_sha256') -and $release.Contains('commit_sha') -and !$release.Contains('pull_request'))
if ($failures) { throw "$failures release checks failed" }
