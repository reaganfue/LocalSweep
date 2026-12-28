# No product execution. Retain the isolated fixtures for inspection.
[CmdletBinding()]
param([string]$App,[string]$Library)
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$helper="$root\packaging\BuildInputs.ps1"
if (Test-Path -LiteralPath $helper) { . $helper }
$folder=Join-Path $root ('artifacts\inputs-'+[guid]::NewGuid().ToString('N'))
$failures=0
function Check([string]$name,[bool]$ok) {
    if ($ok) { "PASS $name" } else { "FAIL $name"; $script:failures++ }
}
function Write-Fixture($path,[byte[]]$content) {
    $null=[IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($path))
    $s=[IO.File]::Open($path,'CreateNew','Write')
    try { $s.Write($content) } finally { $s.Dispose() }
}
$lf=[byte[]](0xEF,0xBB,0xBF,65,10,66,10)
$crlf=[byte[]](0xEF,0xBB,0xBF,65,13,10,66,13,10)
$binary=[byte[]](0,13,10,255)
foreach ($side in 'a','b') {
    $source="$folder\$side"
    foreach ($file in 'src\Text.cs','src\Main.xaml','src\LocalSweep.csproj','src\app.manifest',
        'lab\GuestProbe\GuestProbe.csproj','lab\GuestProbe\Program.cs','engine\LICENSE.txt','engine\NOTICE.txt') {
        $bytes=if ($side -eq 'a') { $lf } else { $crlf }
        Write-Fixture "$source\$file" $bytes
    }
    foreach ($file in 'engine\analyze.exe','src\LocalSweep.ico') { Write-Fixture "$source\$file" $binary }
    # Before the fix both entry points consumed the original checkout.
    $target=$source
    if (Get-Command New-BuildInputs -CommandType Function -ErrorAction SilentlyContinue) {
        $target="$folder\stage-$side"
        New-BuildInputs $source $target
    }
    foreach ($file in 'src\Text.cs','engine\LICENSE.txt','engine\NOTICE.txt','lab\GuestProbe\Program.cs') {
        Check "$side $file canonical bytes" ([Convert]::ToHexString([IO.File]::ReadAllBytes("$target\$file")) -ceq 'EFBBBF410A420A')
    }
    Check "$side icon untouched" ([Convert]::ToHexString([IO.File]::ReadAllBytes("$target\src\LocalSweep.ico")) -ceq '000D0AFF')
    Check "$side checkout untouched" ([Convert]::ToHexString([IO.File]::ReadAllBytes("$source\src\Text.cs")) -ceq [Convert]::ToHexString([byte[]]$bytes))
}
if ($failures) { throw "$failures inconsistent source inputs" }
$refused=$false
try { New-BuildInputs "$folder\a" "$folder\stage-b" } catch { $refused=$_.Exception.Message.Contains('already exists') }
Check 'refuse occupied staging directory' $refused
$bad="$folder\bad.txt"
Write-Fixture $bad ([byte[]](0xEF,0xBB,0xBF,65,10,67,10))
Check 'do not normalize the delivered file' ((Get-FileHash "$folder\b\engine\NOTICE.txt").Hash -cne (Get-InputTextHash "$folder\b\engine\NOTICE.txt"))
Check 'content edits still differ' ((Get-FileHash $bad).Hash -cne (Get-InputTextHash "$folder\b\engine\NOTICE.txt"))
# A clean checkout omits the ignored analyzer. Never trust an unrelated local copy.
$accepted="$folder\approved"
Write-Fixture "$accepted\engine\analyze.exe" ([byte[]](7,8,9))
foreach ($case in 'missing','stale') {
    $source="$folder\checkout-$case"
    foreach ($file in 'src\Text.cs','lab\GuestProbe\Program.cs','engine\NOTICE.txt','engine\LICENSE.txt') {
        Write-Fixture "$source\$file" $lf
    }
    if ($case -eq 'stale') { Write-Fixture "$source\engine\analyze.exe" $binary }
    $target="$folder\probe-input-$case"
    New-BuildInputs $source $target $accepted
    $file="$target\engine\analyze.exe"
    Check "Probe uses the approved analyzer with $case local engine" ((Test-Path -LiteralPath $file) -and
        (Get-FileHash -LiteralPath $file).Hash -ceq (Get-FileHash -LiteralPath "$accepted\engine\analyze.exe").Hash)
}
if ($failures) { throw "$failures invalid probe inputs" }
$engine="$folder\checkout-stale"
$refused=$false
try { Assert-ProbeDependencies $accepted $engine } catch { $refused=$_.Exception.Message.Contains('different probe dependency: engine\analyze.exe') }
Check 'changed probe analyzer blocked before reservation' $refused
if ($App -or $Library) {
    if (!$App -or !$Library) { throw 'Both app and library required' }
    $appPath=(Get-Item -LiteralPath $App).FullName
    $libraryPath=(Get-Item -LiteralPath $Library).FullName
    Assert-ProductBundle $appPath $libraryPath
    $changed=[IO.File]::ReadAllBytes($libraryPath)
    $changed[-1]=$changed[-1] -bxor 1
    Write-Fixture "$folder\different.dll" $changed
    $refused=$false
    try { Assert-ProductBundle $appPath "$folder\different.dll" } catch { $refused=$_.Exception.Message -ceq 'Assembly differs' }
    Check 'reject a one-byte change in the named assembly' $refused
}
if ($failures) { throw "$failures consistency checks failed" }
