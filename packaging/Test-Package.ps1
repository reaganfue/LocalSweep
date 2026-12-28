[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Source,
    [Parameter(Mandatory)][string]$Destination,
    [Parameter(Mandatory)][string]$Version
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$base = "LocalSweep-$Version-win-x64"
$required = @("$base.zip", "$base.msi", 'manifest.json')
$missing = @($required | Where-Object { -not [IO.File]::Exists((Join-Path $Destination $_)) })
if ($missing.Count) { throw "Missing offline package outputs: $($missing -join ', ')" }
. "$PSScriptRoot\PackageInput.ps1"
Add-Type -AssemblyName System.IO.Compression.FileSystem
$Source = Assert-PackageDirectory $Source
$Destination = Assert-PackageDirectory $Destination
$files = @(Get-PackageFiles $Source $Version)
foreach ($item in Get-ChildItem -LiteralPath $Destination -Force) {
    if ($item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
        ($required + 'SHA256SUMS.txt') -cnotcontains $item.Name) { throw "Unexpected package entry: $item" }
}

$manifest = [IO.File]::ReadAllText("$Destination\manifest.json") | ConvertFrom-Json
if ($manifest.productCode -cne $productCode -or $manifest.version -cne $Version -or
    $manifest.files.Count -ne $files.Count) { throw 'Manifest identity or entry count mismatch' }
foreach ($file in $files) {
    $entry = @($manifest.files | Where-Object path -CEQ $file.path)
    if ($entry.Count -ne 1 -or $entry[0].length -ne $file.length -or $entry[0].sha256 -cne $file.sha256) {
        throw "Manifest mismatch: $($file.path)"
    }
}

$zip = [IO.Compression.ZipFile]::OpenRead("$Destination\$base.zip")
try {
    if ($zip.Entries.Count -ne $files.Count) { throw 'Unexpected ZIP entry count' }
    foreach ($file in $files) {
        $entry = $zip.GetEntry($file.path)
        if (!$entry -or $entry.Length -ne $file.length) { throw "Missing or wrong ZIP entry: $($file.path)" }
        $stream = $entry.Open()
        try {
            if ((Get-FileHash -InputStream $stream -Algorithm SHA256).Hash -cne $file.sha256) {
                throw "ZIP content mismatch: $($file.path)"
            }
        } finally { $stream.Dispose() }
    }
} finally { $zip.Dispose() }

function Read-MsiTable([string]$Table,[int]$Columns) {
    $view = $database.OpenView('SELECT * FROM `' + $Table + '`')
    try {
        [void]$view.Execute()
        while ($row = $view.Fetch()) {
            $fields = for ($n=1; $n -le $Columns; $n++) { $row.StringData($n) }
            $fields -join ';'
        }
    } finally { [void]$view.Close() }
}

function Assert-MsiTable([string]$Table,[int]$Columns,[string[]]$Expected) {
    $actual = @(Read-MsiTable $Table $Columns)
    if ($actual.Count -ne $Expected.Count -or (Compare-Object $actual $Expected -CaseSensitive)) {
        throw "MSI $Table mismatch: $($actual -join ', ')"
    }
}

function Export-Cabinet([string]$Path) {
    $view = $database.OpenView('SELECT `Data` FROM `_Streams` WHERE `Name` = ''payload.cab''')
    try {
        $view.Execute()
        $row = $view.Fetch()
        $remaining = $row.DataSize(1)
        # Windows Installer ReadStream format 1 returns one byte per BSTR character.
        $encoding = [Text.Encoding]::GetEncoding(28591)
        $output = [IO.File]::Open($Path,'CreateNew','Write','None')
        try {
            while ($remaining -gt 0) {
                $bytes = $encoding.GetBytes($row.ReadStream(1,[Math]::Min($remaining,1048576),1))
                if (!$bytes.Length) { throw 'Truncated CAB stream' }
                $output.Write($bytes,0,$bytes.Length)
                $remaining -= $bytes.Length
            }
        } finally { $output.Dispose() }
    } finally { $view.Close() }
}

# Inspect only the single-volume, one-folder MakeCab layout produced here.
# Never hand a path-bearing, extra or split CAB entry to Expand.
function Assert-Cabinet([string]$Path) {
    $reader = [IO.BinaryReader]::new([IO.File]::OpenRead($Path))
    try {
        $header = $reader.ReadBytes(44)
        if ([Text.Encoding]::ASCII.GetString($header,0,4) -cne 'MSCF' -or
            [BitConverter]::ToUInt32($header,8) -ne $reader.BaseStream.Length -or
            [BitConverter]::ToUInt32($header,16) -ne 44 -or
            [BitConverter]::ToUInt16($header,26) -ne 1 -or
            [BitConverter]::ToUInt16($header,28) -ne $files.Count -or
            [BitConverter]::ToUInt16($header,30) -ne 0) { throw 'Unexpected CAB header' }
        $sequence = 0
        foreach ($file in $files) {
            $sequence++
            $record = $reader.ReadBytes(16)
            $key = "F$sequence"
            if ([BitConverter]::ToUInt32($record,0) -ne $file.length -or
                [BitConverter]::ToUInt16($record,8) -ne 0 -or
                [Text.Encoding]::ASCII.GetString($reader.ReadBytes($key.Length)) -cne $key -or
                $reader.ReadByte() -ne 0) { throw "Unexpected CAB entry at $sequence" }
        }
    } finally { $reader.Dispose() }
}

$work = New-PackageWorkspace $Destination
$installer = New-Object -ComObject WindowsInstaller.Installer
$database = $installer.OpenDatabase("$Destination\$base.msi",0)
try {
    $summary = $database.SummaryInformation(0)
    if ($summary.Property(7) -cne 'x64;1033' -or $summary.Property(14) -ne 500 -or
        $summary.Property(15) -ne 2 -or [guid]::ParseExact($summary.Property(9),'B') -eq [guid]::Empty) {
        throw 'MSI architecture, compression or package identity mismatch'
    }
    Assert-MsiTable _Tables 1 @('Property','Directory','Feature','Component','FeatureComponents','File','Media','InstallExecuteSequence','Upgrade','LaunchCondition')
    Assert-MsiTable Upgrade 7 @("$upgradeCode;;$Version;;0;;OLDPRODUCT","$upgradeCode;$Version;;;2;;NEWERPRODUCT")
    Assert-MsiTable LaunchCondition 2 @('Installed OR NOT NEWERPRODUCT;A newer LocalSweep version is already installed.')
    Assert-MsiTable Property 2 @(
        'SecureCustomProperties;NEWERPRODUCT;OLDPRODUCT',
        "ProductCode;$productCode","UpgradeCode;$upgradeCode","ProductVersion;$Version",
        'ProductName;LocalSweep','ProductLanguage;1033','Manufacturer;LocalSweep','ALLUSERS;1','INSTALLLEVEL;1','ARPNOMODIFY;1'
    )
    Assert-MsiTable Directory 3 @(
        'TARGETDIR;;SourceDir','ProgramFiles64Folder;TARGETDIR;.',
        'AppDir;ProgramFiles64Folder;LOCALSW~1|LocalSweep','EngineDir;AppDir;engine'
    )
    Assert-MsiTable Feature 8 @('Main;;LocalSweep;;1;1;;0')
    Assert-MsiTable Media 6 @("1;$($files.Count);;#payload.cab;;")
    Assert-MsiTable InstallExecuteSequence 3 @(
        'FindRelatedProducts;;25','LaunchConditions;;100','RemoveExistingProducts;OLDPRODUCT AND NOT Installed;1510',
        'ValidateProductID;;700','CostInitialize;;800','FileCost;;900','CostFinalize;;1000',
        'InstallValidate;;1400','InstallInitialize;;1500','ProcessComponents;;1600','UnpublishFeatures;;1800',
        'RemoveFiles;;3500','InstallFiles;;4000','RegisterUser;;6000','RegisterProduct;;6100',
        'PublishFeatures;;6300','PublishProduct;;6400','InstallFinalize;;6600'
    )
    $components = @(Read-MsiTable Component 6)
    $ids = @{}
    $sequence = 0
    $expectedFiles = foreach ($file in $files) {
        $sequence++
        $dir = if ($file.path.StartsWith('engine/')) { 'EngineDir' } else { 'AppDir' }
        $row = @($components | Where-Object { $_.StartsWith("C$sequence;") })
        if ($row.Count -ne 1) { throw "Missing MSI component C$sequence" }
        $id = ($row[0] -split ';')[1]
        if ([guid]::ParseExact($id,'B') -eq [guid]::Empty -or $ids.ContainsKey($id) -or
            $row[0] -cne "C$sequence;$id;$dir;256;;F$sequence") { throw "Bad MSI component C$sequence" }
        $ids[$id] = $true
        $name = [IO.Path]::GetFileName($file.path)
        $versionField = $installer.FileVersion((Join-Path $Source $file.path),$false)
        "F$sequence;C$sequence;LS$sequence$([IO.Path]::GetExtension($name))|$name;$($file.length);$versionField;;512;$sequence"
    }
    if ($components.Count -ne $files.Count) { throw 'Extra MSI component' }
    Assert-MsiTable FeatureComponents 2 @(1..$files.Count | ForEach-Object { "Main;C$_" })
    Assert-MsiTable File 8 $expectedFiles
    Export-Cabinet "$work\payload.cab"
} finally { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($database) }

Assert-Cabinet "$work\payload.cab"
Push-Location -LiteralPath $work
try {
    & "$([Environment]::SystemDirectory)\expand.exe" payload.cab '-F:*' . | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "CAB extraction failed ($LASTEXITCODE)" }
} finally { Pop-Location }
for ($i=0; $i -lt $files.Count; $i++) {
    $hash = (Get-FileHash -LiteralPath "$work\F$($i+1)" -Algorithm SHA256).Hash
    if ($hash -cne $files[$i].sha256) { throw "MSI content mismatch: $($files[$i].path)" }
}
Write-Host "Verified $base ZIP, MSI tables, embedded CAB and manifest ($($files.Count) files). No installation performed."
