# The first two functions also run under Windows PowerShell 5.1.
# Use a one-to-one byte mapping so a BOM and non-ASCII bytes survive unchanged.
function Get-InputTextBytes([string]$Path) {
    $encoding=[Text.Encoding]::GetEncoding(28591)
    $text=$encoding.GetString([IO.File]::ReadAllBytes($Path))
    return ,$encoding.GetBytes($text.Replace([string][char]13+[char]10,[string][char]10))
}

function Get-InputTextHash([string]$Path) {
    $sha=[Security.Cryptography.SHA256]::Create()
    try { return [BitConverter]::ToString($sha.ComputeHash((Get-InputTextBytes $Path))).Replace('-','') }
    finally { $sha.Dispose() }
}

function New-BuildInputs([string]$Source,[string]$Target,[string]$VerifiedApp) {
    if (Test-Path -LiteralPath $Target) { throw 'Build input directory already exists' }
    $null=New-Item -ItemType Directory -Path $Target -ErrorAction Stop
    foreach ($relative in 'src','lab\GuestProbe','engine') {
        $dir=Get-Item -LiteralPath "$Source\$relative" -Force -ErrorAction Stop
        if ($dir.LinkType -or !$dir.PSIsContainer) { throw "Invalid source directory $relative" }
        $null=New-Item -ItemType Directory -Path "$Target\$relative" -ErrorAction Stop
        # A clean checkout has no ignored analyzer. Only use the verified payload in the lab.
        $usePayload=$VerifiedApp -and $relative -ceq 'engine'
        if ($usePayload) {
            [IO.File]::Copy("$VerifiedApp\engine\analyze.exe","$Target\engine\analyze.exe",$false)
        }
        foreach ($item in Get-ChildItem -LiteralPath $dir.FullName -Force -ErrorAction Stop) {
            if ($usePayload -and $item.Name -ieq 'analyze.exe') { continue }
            if ($item.PSIsContainer -and $item.Name -in 'bin','obj') { continue }
            if ($item.LinkType -or $item.PSIsContainer) { throw "Unexpected source tree entry: $item" }
            $out="$Target\$relative\$($item.Name)"
            if ($item.Extension -in '.cs','.csproj','.xaml','.manifest','.txt') {
                $bytes=Get-InputTextBytes $item.FullName
                $stream=[IO.File]::Open($out,'CreateNew','Write','None')
                try { $stream.Write($bytes) } finally { $stream.Dispose() }
            } elseif ($item.Extension -in '.ico','.exe') {
                [IO.File]::Copy($item.FullName,$out,$false)
            } else { throw "Unreviewed build input: $item" }
        }
    }
}

function Assert-BuildSdk([string]$Dotnet) {
    $version=& $Dotnet --version
    if ($LASTEXITCODE -or $version -cne '10.0.405') { throw 'Expected .NET SDK 10.0.405' }
}

# Read the named entry from the SDK's uncompressed v6 single-file bundle.
# Extra data (including an Authenticode signature) is not an assembly entry.
function Assert-ProductBundle([string]$Exe,[string]$Library) {
    $null=[Reflection.Assembly]::LoadFrom("$PSScriptRoot\..\.tools\dotnet\sdk\10.0.405\Microsoft.NET.HostModel.dll")
    $offset=0L
    if (![Microsoft.NET.HostModel.Bundle.Bundler]::IsBundle($Exe,[ref]$offset)) { throw 'Expected single-file app' }
    $reader=[IO.BinaryReader]::new([IO.File]::OpenRead($Exe))
    try {
        $reader.BaseStream.Position=$offset
        if ($reader.ReadUInt32() -ne 6 -or $reader.ReadUInt32() -ne 0) { throw 'Unexpected bundle version' }
        $count=$reader.ReadInt32()
        $null=$reader.ReadString()
        $reader.BaseStream.Position+=40 # deps.json, runtimeconfig.json, flags
        $found=$false
        for ($i=0;$i -lt $count;$i++) {
            $position=$reader.ReadInt64()
            $length=$reader.ReadInt64()
            $compressed=$reader.ReadInt64()
            $type=$reader.ReadByte()
            $name=$reader.ReadString()
            if ($name -ine 'LocalSweep.dll') { continue }
            $dll=[IO.File]::ReadAllBytes($Library)
            if ($found -or $name -cne 'LocalSweep.dll' -or $type -ne 1 -or $compressed -ne 0 -or
                $length -le 0 -or $length -ne $dll.Length -or $position -lt 0 -or $position -gt $offset-$length) {
                throw 'Invalid product assembly entry'
            }
            $resume=$reader.BaseStream.Position
            $reader.BaseStream.Position=$position
            $bytes=$reader.ReadBytes($dll.Length)
            if (![Linq.Enumerable]::SequenceEqual($bytes,$dll)) { throw 'Assembly differs' }
            $reader.BaseStream.Position=$resume
            $found=$true
        }
        if (!$found) { throw 'Product assembly missing' }
    } finally { $reader.Dispose() }
}

function Assert-ProbeDependencies([string]$App,[string]$Probe) {
    foreach ($name in 'engine\analyze.exe','engine\LICENSE.txt','engine\NOTICE.txt',
        'D3DCompiler_47_cor3.dll','PenImc_cor3.dll','PresentationNative_cor3.dll','vcruntime140_cor3.dll','wpfgfx_cor3.dll') {
        $expected=(Get-FileHash -LiteralPath "$App\$name" -ErrorAction Stop).Hash
        if ((Get-FileHash -LiteralPath "$Probe\$name" -ErrorAction Stop).Hash -cne $expected) {
            throw "Missing or different probe dependency: $name"
        }
    }
}

function Publish-CheckedProbe([string]$Dotnet,[string]$Inputs,[string]$Compiled,[string]$Probe,[string]$App) {
    Assert-BuildSdk $Dotnet
    & $Dotnet publish "$Inputs\lab\GuestProbe" -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:DebugType=None --artifacts-path $Compiled -o $Probe
    if ($LASTEXITCODE -ne 0) { throw 'Probe build failed' }
    $library="$Compiled\bin\LocalSweep\release_win-x64\LocalSweep.dll"
    Assert-ProductBundle "$App\LocalSweep.exe" $library
    Assert-ProductBundle "$Probe\LocalSweep.GuestProbe.exe" $library
    Assert-ProbeDependencies $App $Probe
}
