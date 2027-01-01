# The real CMD runs in check-only mode. Intercept GUI dispatch in a child scope.
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$cmd=Join-Path $root 'LocalSweep.cmd'
if (!(Test-Path -LiteralPath $cmd -PathType Leaf)) { throw 'Missing repository root LocalSweep.cmd' }
$build=if (Test-Path -LiteralPath "$root\artifacts\build-v10201") { 'build-v10201' }
       elseif (Test-Path -LiteralPath "$root\artifacts\build-status01") { 'build-status01' }
       elseif (Test-Path -LiteralPath "$root\artifacts\build-h101") { 'build-h101' }
       elseif (Test-Path -LiteralPath "$root\artifacts\build-rp02") { 'build-rp02' }
       elseif (Test-Path -LiteralPath "$root\artifacts\build-parity01") { 'build-parity01' }
       elseif (Test-Path -LiteralPath "$root\artifacts\ux-ready") { 'ux-ready\artifacts\build-ci' }
       elseif (Test-Path -LiteralPath "$root\artifacts\build-v2201") { 'build-v2201' } else { 'build-ci' }
$expected="$root\artifacts\$build\app"
$prior=$env:LOCALSWEEP_CHECK_ONLY
Push-Location -LiteralPath $PSScriptRoot
try {
    $env:LOCALSWEEP_CHECK_ONLY='1'
    $selected=@(& $cmd)
    if ($LASTEXITCODE -or $selected.Count -ne 1 -or $selected[0] -cne "PASS LocalSweep 1.0.2 - 9 files - $expected\LocalSweep.exe") {
        throw "Wrong root launcher target. Expected $expected\LocalSweep.exe, received $selected"
    }
    "PASS root launcher target $expected\LocalSweep.exe"
    & {
        $calls=[Collections.Generic.List[string]]::new()
        # Probe sharing with read access only. The launcher must keep all nine
        # files open through dispatch and release them on every exit path.
        $candidatePaths=@(Get-ChildItem -LiteralPath $expected -File -Recurse -Force).FullName
        if ($candidatePaths.Count -ne 9) { throw 'Expected nine candidate files' }
        function Assert-LauncherHandles([bool]$Held) {
            foreach ($path in $candidatePaths) {
                try {
                    $probe=[IO.File]::Open($path,'Open','Read','None')
                    $probe.Dispose()
                } catch [IO.IOException] {
                    if ($Held -and ($_.Exception.HResult -band 0xffff) -eq 32) { continue }
                    throw
                }
                if ($Held) { throw "Verified file not held during dispatch: $path" }
            }
        }
        function Capture-LauncherStart([string]$FilePath,[string]$WorkingDirectory) {
            if ($args.Count -or $FilePath -cne "$expected\LocalSweep.exe" -or $WorkingDirectory -cne $expected) {
                throw 'Expected GUI without CLI arguments in the verified app folder'
            }
            Assert-LauncherHandles $true
            $calls.Add($FilePath)
        }
        Set-Alias -Name Start-Process -Value Capture-LauncherStart -Scope Local
        $null=& "$root\packaging\Launch.ps1"
        if ($calls.Count) { throw 'Check-only attempted GUI startup' }
        Assert-LauncherHandles $false
        $env:LOCALSWEEP_CHECK_ONLY=$null
        & "$root\packaging\Launch.ps1"
        if ($calls.Count -ne 1) { throw 'Expected exactly one GUI invocation' }
        Assert-LauncherHandles $false
        'PASS simulated GUI dispatch without arguments'

        # Change only the observed EXE hash. Do not modify the verified package.
        function Read-LauncherHash([string]$LiteralPath,[string]$Algorithm,[IO.Stream]$InputStream) {
            $record=Microsoft.PowerShell.Utility\Get-FileHash @PSBoundParameters
            if ($LiteralPath -ceq "$expected\LocalSweep.exe") { $record.Hash='0'*64 }
            $record
        }
        Set-Alias -Name Get-FileHash -Value Read-LauncherHash -Scope Local
        $refused=$false
        try { & "$root\packaging\Launch.ps1" } catch {
            if (!$_.Exception.Message.EndsWith('LocalSweep.exe')) { throw }
            $refused=$true
        }
        if (!$refused -or $calls.Count -ne 1) { throw 'Mismatched executable was not blocked' }
        Assert-LauncherHandles $false
        'PASS reject a changed executable hash before dispatch'
        'PASS hold nine files through dispatch and release on exit'
    }

    # A checkout without the approved package must not select the old root app.
    $env:LOCALSWEEP_CHECK_ONLY='1'
    $tmp=Join-Path $root ('artifacts\launcher check ! & '+[guid]::NewGuid().ToString('N'))
    $null=New-Item -ItemType Directory -Path $tmp
    foreach ($dir in 'packaging','engine','app') { $null=New-Item -ItemType Directory -Path "$tmp\$dir" }
    foreach ($file in 'LocalSweep.cmd','packaging\Launch.ps1','packaging\PackageInput.ps1',
                       'packaging\BuildInputs.ps1','engine\LICENSE.txt','engine\NOTICE.txt') {
        [IO.File]::Copy("$root\$file","$tmp\$file",$false)
    }
    [IO.File]::WriteAllText("$tmp\app\LocalSweep.exe",'invalid test fixture')
    function Assert-LauncherRefusal([string]$Case,[string]$Reason) {
        $PSNativeCommandUseErrorActionPreference=$false
        $output=@(& "$tmp\LocalSweep.cmd" 2>&1) -join ' '
        if ($LASTEXITCODE -ne 1 -or $output -notmatch $Reason) { throw "Expected refusal for $Case. $output" }
        "PASS $Case"
    }
    Assert-LauncherRefusal 'no legacy root app fallback' 'build-ci'
    $bad="$tmp\artifacts\build-v2201"
    $null=New-Item -ItemType Directory -Path "$bad\release"
    $null=New-Item -ItemType Directory -Path "$bad\app"
    [IO.File]::WriteAllText("$bad\release\manifest.json",'{"version":"1.0.1","files":[]}')
    Assert-LauncherRefusal 'reject an untrusted manifest' 'manifest.json'

    $null=New-Item -ItemType Directory -Path "$tmp\artifacts\ux-ready"
    Assert-LauncherRefusal 'incomplete new GUI must not fall back to v2201' 'build-ci'
    $null=New-Item -ItemType Directory -Path "$tmp\artifacts\build-parity01"
    Assert-LauncherRefusal 'incomplete parity build must not fall back to earlier candidates' 'build-parity01'
    $null=New-Item -ItemType Directory -Path "$tmp\artifacts\build-rp02"
    Assert-LauncherRefusal 'incomplete rp02 build must not fall back to parity01' 'build-rp02'
    $null=New-Item -ItemType Directory -Path "$tmp\artifacts\build-h101"
    Assert-LauncherRefusal 'incomplete h101 build must not fall back to rp02' 'build-h101'
    $null=New-Item -ItemType Directory -Path "$tmp\artifacts\build-status01"
    Assert-LauncherRefusal 'incomplete status01 build must not fall back to h101' 'build-status01'

    $null=New-Item -ItemType Directory -Path "$tmp\artifacts\build-v10201"
    Assert-LauncherRefusal 'incomplete 1.0.2 build must not fall back to status01' 'build-v10201'

    $result=@(& $cmd)
    if ($LASTEXITCODE -or !($result -like 'PASS LocalSweep 1.0.2 - 9 files*')) {
        throw "Launcher check failed: $result"
    }
    'PASS check-only from outside the project root'
} finally {
    $env:LOCALSWEEP_CHECK_ONLY=$prior
    Pop-Location
}
