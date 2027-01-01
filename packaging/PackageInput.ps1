# The pinned SDK publishes a WPF single-file app plus five native dependencies.
# Keep the product identity stable for this release across repeat builds.
$productCode = '{43EAC42B-8520-435B-B715-6231FE9EF06F}'
$upgradeCode = '{4B8F7ABC-02B2-428B-BC2C-267528845E81}'
. "$PSScriptRoot\BuildInputs.ps1"
$payload = [ordered]@{
    'LocalSweep.exe' = $null
    'D3DCompiler_47_cor3.dll' = 'A05F99734F7C4822FEFC12B367AF21FD0976ED6608752FB1E1E80B6ECE7ECBBB'
    'PenImc_cor3.dll' = '9C04983E0A31CCFFB3A331E21B99B02067C88AE0E7ADEE8D814D48804E1059C7'
    'PresentationNative_cor3.dll' = '0EE58932EFBE967AA303F344295242AC0DF86AC160FF7511E236FF7BCA3AF75A'
    'vcruntime140_cor3.dll' = 'D5E4D9A3E835FA679450145D6A7D94E36573A509317111904D9B3712C30D9066'
    'wpfgfx_cor3.dll' = '2DF695DA6DBC67E4C1EDCD61755401289821F8C53814F3C0B9BEB381229AF12C'
    'engine/analyze.exe' = '49D4363E4467EE784BC9F7AAA96CBBF62AECE4D87F34072FD00D049CF85EB85F'
    'engine/LICENSE.txt' = Get-InputTextHash "$PSScriptRoot\..\engine\LICENSE.txt"
    'engine/NOTICE.txt' = Get-InputTextHash "$PSScriptRoot\..\engine\NOTICE.txt"
}

function Assert-PackageDirectory([string]$Path, [switch]$AllowNew) {
    if ($Path -notmatch '^[a-z]:[\\/][^:]+$') { throw "Expected an absolute local path: $Path" }
    $full = [IO.Path]::GetFullPath($Path).TrimEnd('\')
    if ($full -ine $Path.Replace('/','\').TrimEnd('\')) { throw "Non-canonical path: $Path" }
    $dir = [IO.DirectoryInfo]::new($full)
    if ($AllowNew -and !$dir.Exists) { $dir = $dir.Parent }
    while ($null -ne $dir) {
        if (!$dir.Exists -or ($dir.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "Missing or linked package directory: $dir"
        }
        $dir = $dir.Parent
    }
    return $full
}

function Get-PackageFiles([string]$Root, [string]$ReleaseVersion, [switch]$LegacyCandidate) {
    $expectedVersion = if ($LegacyCandidate) { '1.0.1' } else { '1.0.2' }
    if ($ReleaseVersion -cne $expectedVersion) { throw 'Review the product and dependencies before changing the release version.' }
    foreach ($folder in @('', 'engine/')) {
        $path = Join-Path $Root $folder
        foreach ($item in Get-ChildItem -LiteralPath $path -Force) {
            $name = $folder + $item.Name
            if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
                ($item.PSIsContainer -and $name -cne 'engine') -or
                (!$item.PSIsContainer -and $payload.Keys -cnotcontains $name)) {
                throw "Unexpected or linked publish entry: $name"
            }
        }
    }
    $app = Join-Path $Root 'LocalSweep.exe'
    $info = [Diagnostics.FileVersionInfo]::GetVersionInfo($app)
    if ($info.ProductName -cne 'LocalSweep' -or $info.FileVersion -cne "$ReleaseVersion.0" -or
        ($info.ProductVersion -split '\+')[0] -cne $ReleaseVersion) { throw 'LocalSweep product/version mismatch' }
    $reader = [IO.BinaryReader]::new([IO.File]::OpenRead($app))
    try {
        $reader.BaseStream.Position = 60
        $reader.BaseStream.Position = $reader.ReadUInt32()
        if ($reader.ReadUInt32() -ne 0x4550 -or $reader.ReadUInt16() -ne 0x8664) { throw 'Expected win-x64 PE' }
    } finally { $reader.Dispose() }
    foreach ($name in $payload.Keys) {
        $file = Get-Item -LiteralPath (Join-Path $Root $name) -Force
        $hash = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash
        if ($payload[$name] -and $payload[$name] -cne $hash) { throw "Unexpected dependency hash: $name" }
        [pscustomobject]@{path=$name;sha256=$hash;length=$file.Length}
    }
}

function New-PackageWorkspace([string]$OutputDirectory) {
    $parent = [IO.Path]::GetDirectoryName($OutputDirectory)
    $work = Join-Path $parent ('pkg-' + [guid]::NewGuid().ToString('N'))
    return (New-Item -ItemType Directory -Path $work).FullName
}
