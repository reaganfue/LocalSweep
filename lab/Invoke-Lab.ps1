# Use only the private disk issued by New-Lab, after a clean READY shutdown.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^LS[A-F0-9]{12}$')][string]$Machine,
    [Parameter(Mandatory)][ValidatePattern('^[a-zA-Z0-9_-]+$')][string]$BuildId,
    [switch]$Start
)
$ErrorActionPreference='Stop'
. "$PSScriptRoot\LabHardware.ps1"
$work=Join-Path $workspace "artifacts\$Machine"
$build=Join-Path $workspace "artifacts\build-$BuildId"
$assets="$build\release"
$package='LocalSweep-1.0.0-win-x64.msi'
$reservation="$work\attempt.lock"
if (Test-Path -LiteralPath $reservation) { throw 'A run has been reserved. Inspect the matching receipt. Never replay on this guest.' }
Assert-LocalFile "$work\setup.log"
Assert-LocalFile "$work\seed\machine.txt"
if ([IO.File]::ReadAllText("$work\seed\machine.txt") -cne $Machine -or
    (Get-Content -LiteralPath "$work\setup.log" -Tail 1) -cne "$Machine setup READY") { throw 'No setup receipt' }
& "$([Environment]::SystemDirectory)\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -File "$workspace\packaging\Test-Package.ps1" -Source "$build\app" -Destination $assets -Version 1.0.0
if ($LASTEXITCODE -ne 0) { throw 'Unverified payload' }

$id=[guid]::NewGuid().ToString('N')
$seed=Join-Path $work $id
$probe="$seed\probe"
[void](New-Item -ItemType Directory -Path $seed)
$env:DOTNET_ROOT="$workspace\.tools\dotnet"
$env:DOTNET_CLI_HOME="$workspace\.tools\home"
$env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE='false'
& "$env:DOTNET_ROOT\dotnet.exe" publish "$PSScriptRoot\GuestProbe" -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:DebugType=None --artifacts-path "$work\compiled-$id" -o $probe
if ($LASTEXITCODE -ne 0) { throw 'Probe build failed' }

# Both single-file bundles must contain the same product assembly.
$library=[IO.File]::ReadAllBytes("$work\compiled-$id\bin\LocalSweep\release_win-x64\LocalSweep.dll")
Add-Type -TypeDefinition @"
using System;
public static class BundleCheck
{
    public static bool Includes(byte[] bundle,byte[] dll) => dll.Length>0 && bundle.AsSpan().IndexOf(dll)>=0;
}
"@
foreach ($exe in "$build\app\LocalSweep.exe","$probe\LocalSweep.GuestProbe.exe") {
    $bundle=[IO.File]::ReadAllBytes($exe)
    if (![BundleCheck]::Includes($bundle,$library)) { throw 'Assembly differs' }
}
Copy-Item -LiteralPath "$PSScriptRoot\LabStart.ps1","$assets\$package","$assets\manifest.json","$work\seed\machine.txt" -Destination $seed
$hash=(Get-FileHash -LiteralPath "$assets\$package").Hash
[IO.File]::WriteAllText("$seed\run.txt",$id)
[IO.File]::WriteAllText("$seed\probe.sha256",(Get-FileHash -LiteralPath "$probe\LocalSweep.GuestProbe.exe").Hash)
[IO.File]::WriteAllText("$seed\msi.sha256",$hash)
Push-Location -LiteralPath $work
try {
    & "$vmware\mkisofs.exe" -quiet -J -R -iso-level 3 -V LOCALSWEEP -o "$id.iso" $id
    if ($LASTEXITCODE -ne 0) { throw 'Test ISO failed' }
    Assert-LocalFile "$work\$id.iso"
    $cfg=(Get-LabConfig $Machine "$id.iso").Replace('serial0.fileName = "setup.log"',('serial0.fileName = "'+$id+'.log"'))
    $cfg=($cfg -split '\r?\n' | Where-Object { $_ -notmatch '^sata0:1\.' }) -join [Environment]::NewLine
    $vmx="$work\$id.vmx"
    [IO.File]::WriteAllText($vmx,$cfg)
    Assert-LocalFile $vmx
    $null=Assert-PrivateDisk $work
    $running=& "$vmware\vmrun.exe" -T ws list
    if ($LASTEXITCODE -ne 0 -or $running -match [regex]::Escape($work) -or (Get-ChildItem -Force -Filter '*.lck') -or
        [IO.File]::ReadAllText($vmx) -cne $cfg -or (Test-Path "$id.log")) { throw 'Check lab state' }
    Write-Output "$Machine $id MSI $hash"
    if ($Start) {
        $stream=[IO.File]::Open($reservation,[IO.FileMode]::CreateNew)
        try { $stream.Write([Text.Encoding]::ASCII.GetBytes("$id $hash")); $stream.Flush($true) }
        finally { $stream.Dispose() }
        & "$vmware\vmrun.exe" -T ws start $vmx nogui
        if ($LASTEXITCODE -ne 0) { throw 'Check VM state. Do not replay' }
    }
} finally { Pop-Location }
