[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Source,
    [Parameter(Mandatory)][string]$Destination,
    [Parameter(Mandatory)][string]$Version
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
. "$PSScriptRoot\PackageInput.ps1"
Add-Type -AssemblyName System.IO.Compression.FileSystem

function Invoke-MsiQuery([string]$Sql, $Record = $null) {
    $view = $database.OpenView($Sql)
    try {
        if ($null -eq $Record) { $view.Execute() } else { $view.Execute($Record) }
    } finally { $view.Close() }
}

function Add-MsiRow([string]$Table, [string]$Columns, [array]$Values) {
    $fields = $Columns.Split(' ')
    $record = $installer.CreateRecord($fields.Count)
    if ($Values.Count -ne $fields.Count) { throw "Invalid row for $Table" }
    for ($i=0; $i -lt $fields.Count; $i++) {
        if ($null -eq $Values[$i]) { continue }
        if ($Values[$i] -is [int]) { $record.IntegerData($i+1) = $Values[$i] }
        else { $record.StringData($i+1) = [string]$Values[$i] }
    }
    $columnsSql = '`' + ($fields -join '`,`') + '`'
    $parameters = (@('?') * $fields.Count) -join ','
    Invoke-MsiQuery ('INSERT INTO `' + $Table + '` (' + $columnsSql + ') VALUES (' + $parameters + ')') $record
}

function Write-Installer([string]$Target) {
    $installer = New-Object -ComObject WindowsInstaller.Installer
    $database = $installer.OpenDatabase($Target, 3)
    try {
        $summary = $database.SummaryInformation(12)
        $summary.Property(1) = 1252
        $summary.Property(2) = 'Installation Database'
        $summary.Property(3) = 'LocalSweep'
        $summary.Property(4) = 'LocalSweep'
        $summary.Property(7) = 'x64;1033'
        $summary.Property(9) = [guid]::NewGuid().ToString('B').ToUpperInvariant()
        $summary.Property(14) = 500
        $summary.Property(15) = 2
        $summary.Property(18) = 'Windows Installer'
        $summary.Property(19) = 2
        $summary.Persist()

        Invoke-MsiQuery 'CREATE TABLE `Property` (`Property` CHAR(72) NOT NULL, `Value` CHAR(0) NOT NULL LOCALIZABLE PRIMARY KEY `Property`)'
        Invoke-MsiQuery 'CREATE TABLE `Directory` (`Directory` CHAR(72) NOT NULL, `Directory_Parent` CHAR(72), `DefaultDir` CHAR(255) NOT NULL LOCALIZABLE PRIMARY KEY `Directory`)'
        Invoke-MsiQuery 'CREATE TABLE `Feature` (`Feature` CHAR(38) NOT NULL, `Feature_Parent` CHAR(38), `Title` CHAR(64) LOCALIZABLE, `Description` CHAR(255) LOCALIZABLE, `Display` SHORT, `Level` SHORT NOT NULL, `Directory_` CHAR(72), `Attributes` SHORT NOT NULL PRIMARY KEY `Feature`)'
        Invoke-MsiQuery 'CREATE TABLE `Component` (`Component` CHAR(72) NOT NULL, `ComponentId` CHAR(38), `Directory_` CHAR(72) NOT NULL, `Attributes` SHORT NOT NULL, `Condition` CHAR(255), `KeyPath` CHAR(72) PRIMARY KEY `Component`)'
        Invoke-MsiQuery 'CREATE TABLE `FeatureComponents` (`Feature_` CHAR(38) NOT NULL, `Component_` CHAR(72) NOT NULL PRIMARY KEY `Feature_`, `Component_`)'
        Invoke-MsiQuery 'CREATE TABLE `File` (`File` CHAR(72) NOT NULL, `Component_` CHAR(72) NOT NULL, `FileName` CHAR(255) NOT NULL LOCALIZABLE, `FileSize` LONG NOT NULL, `Version` CHAR(72), `Language` CHAR(20), `Attributes` SHORT, `Sequence` SHORT NOT NULL PRIMARY KEY `File`)'
        Invoke-MsiQuery 'CREATE TABLE `Media` (`DiskId` SHORT NOT NULL, `LastSequence` SHORT NOT NULL, `DiskPrompt` CHAR(64) LOCALIZABLE, `Cabinet` CHAR(255), `VolumeLabel` CHAR(32), `Source` CHAR(72) PRIMARY KEY `DiskId`)'
        Invoke-MsiQuery 'CREATE TABLE `InstallExecuteSequence` (`Action` CHAR(72) NOT NULL, `Condition` CHAR(255), `Sequence` SHORT PRIMARY KEY `Action`)'

        Invoke-MsiQuery 'CREATE TABLE `Upgrade` (`UpgradeCode` CHAR(38) NOT NULL, `VersionMin` CHAR(20), `VersionMax` CHAR(20), `Language` CHAR(255), `Attributes` LONG NOT NULL, `Remove` CHAR(255), `ActionProperty` CHAR(72) NOT NULL PRIMARY KEY `UpgradeCode`, `VersionMin`, `VersionMax`, `Language`, `Attributes`)'
        Invoke-MsiQuery 'CREATE TABLE `LaunchCondition` (`Condition` CHAR(255) NOT NULL, `Description` CHAR(255) NOT NULL LOCALIZABLE PRIMARY KEY `Condition`)'
        Add-MsiRow Upgrade 'UpgradeCode VersionMax Attributes ActionProperty' @($upgradeCode,$Version,0,'OLDPRODUCT')
        Add-MsiRow Upgrade 'UpgradeCode VersionMin Attributes ActionProperty' @($upgradeCode,$Version,2,'NEWERPRODUCT')
        Add-MsiRow LaunchCondition 'Condition Description' @('Installed OR NOT NEWERPRODUCT','A newer LocalSweep version is already installed.')
        $properties = @{
            SecureCustomProperties='NEWERPRODUCT;OLDPRODUCT'
            ProductCode=$productCode; UpgradeCode=$upgradeCode; ProductName='LocalSweep'; Manufacturer='LocalSweep'
            ProductVersion=$Version; ProductLanguage='1033'; ALLUSERS='1'; INSTALLLEVEL='1'; ARPNOMODIFY='1'
        }
        foreach ($key in $properties.Keys) { Add-MsiRow Property 'Property Value' @($key,$properties[$key]) }
        Add-MsiRow Directory 'Directory DefaultDir' @('TARGETDIR','SourceDir')
        Add-MsiRow Directory 'Directory Directory_Parent DefaultDir' @('ProgramFiles64Folder','TARGETDIR','.')
        Add-MsiRow Directory 'Directory Directory_Parent DefaultDir' @('AppDir','ProgramFiles64Folder','LOCALSW~1|LocalSweep')
        Add-MsiRow Directory 'Directory Directory_Parent DefaultDir' @('EngineDir','AppDir','engine')
        Add-MsiRow Feature 'Feature Title Display Level Attributes' @('Main','LocalSweep',1,1,0)
        Add-MsiRow Media 'DiskId LastSequence Cabinet' @(1,$files.Count,'#payload.cab')

        # Each component has one permanent identity and one file key path.
        $components = @{
            'LocalSweep.exe' = '{0F373683-41A7-4695-8A74-93771C2A0357}'
            'D3DCompiler_47_cor3.dll' = '{E6DF97BB-C604-44CA-963B-5DFDC1D53C20}'
            'PenImc_cor3.dll' = '{E2557D5F-B332-4CD5-BF6F-8E63DEF878CF}'
            'PresentationNative_cor3.dll' = '{7D2C89EE-0513-4A42-9BF0-04EC1247D1CC}'
            'vcruntime140_cor3.dll' = '{A6A4F6E5-268E-41E1-BA86-3FFE62849EE5}'
            'wpfgfx_cor3.dll' = '{F5665A6D-A7CF-4473-8334-1B5F297571E6}'
            'engine/analyze.exe' = '{04779B73-7B23-4950-971A-D8B7E614FF82}'
            'engine/LICENSE.txt' = '{496577F2-A34C-455E-B084-3D755E2FF8B3}'
            'engine/NOTICE.txt' = '{1EC9132A-6566-4626-8207-E13B058BC876}'
        }
        $sequence = 0
        foreach ($file in $files) {
            $sequence++
            $name = [IO.Path]::GetFileName($file.path)
            $folder = if ($file.path.StartsWith('engine/')) { 'EngineDir' } else { 'AppDir' }
            $longName = "LS$sequence$([IO.Path]::GetExtension($name))|$name"
            $fileVersion = $installer.FileVersion((Join-Path $Source $file.path), $false)
            Add-MsiRow Component 'Component ComponentId Directory_ Attributes KeyPath' @("C$sequence",$components[$file.path],$folder,256,"F$sequence")
            Add-MsiRow FeatureComponents 'Feature_ Component_' @('Main',"C$sequence")
            Add-MsiRow File 'File Component_ FileName FileSize Version Attributes Sequence' @("F$sequence","C$sequence",$longName,[int]$file.length,$fileVersion,512,$sequence)
        }
        $actions = [ordered]@{
            FindRelatedProducts=25; LaunchConditions=100
            ValidateProductID=700; CostInitialize=800; FileCost=900; CostFinalize=1000
            InstallValidate=1400; InstallInitialize=1500; ProcessComponents=1600; UnpublishFeatures=1800
            RemoveFiles=3500; InstallFiles=4000; RegisterUser=6000; RegisterProduct=6100
            PublishFeatures=6300; PublishProduct=6400; InstallFinalize=6600
        }
        foreach ($action in $actions.Keys) { Add-MsiRow InstallExecuteSequence 'Action Sequence' @($action,$actions[$action]) }
        Add-MsiRow InstallExecuteSequence 'Action Condition Sequence' @('RemoveExistingProducts','OLDPRODUCT AND NOT Installed',1510)
        $stream = $installer.CreateRecord(2)
        $stream.StringData(1) = 'payload.cab'
        $stream.SetStream(2, "$work\payload.cab")
        Invoke-MsiQuery 'INSERT INTO `_Streams` (`Name`,`Data`) VALUES (?,?)' $stream
        $database.Commit()
    } finally {
        [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($database)
    }
}

$Source = Assert-PackageDirectory $Source
$Destination = Assert-PackageDirectory $Destination -AllowNew
if ($Destination.StartsWith("$Source\",[StringComparison]::OrdinalIgnoreCase) -or $Destination -eq $Source) {
    throw 'Destination must be separate from the publish source'
}
if ([IO.Directory]::Exists($Destination) -and (Get-ChildItem -LiteralPath $Destination -Force)) {
    throw 'Expected a new or empty destination'
}
$files = @(Get-PackageFiles $Source $Version)
$work = New-PackageWorkspace $Destination
$base = "LocalSweep-$Version-win-x64"
# Use ASCII-only relative paths in MakeCab even when the repository path is Unicode.
$directives = @(
    '.Set CabinetNameTemplate=payload.cab', '.Set DiskDirectoryTemplate=.', '.Set MaxDiskSize=0',
    '.Set MaxCabinetSize=0', '.Set Cabinet=on', '.Set Compress=on', '.Set CompressionType=MSZIP'
)
$zip = [IO.Compression.ZipFile]::Open("$work\$base.zip", 'Create')
try {
    $sequence = 0
    foreach ($file in $files) {
        $sequence++
        $staged = "$work\F$sequence"
        [IO.File]::Copy((Join-Path $Source $file.path),$staged)
        if ((Get-FileHash -LiteralPath $staged).Hash -cne $file.sha256) { throw "Changed source: $($file.path)" }
        [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,$staged,$file.path)
        $directives += "F$sequence"
    }
} finally { $zip.Dispose() }
[IO.File]::WriteAllLines("$work\package.ddf",$directives,[Text.Encoding]::ASCII)
Push-Location -LiteralPath $work
try {
    & "$([Environment]::SystemDirectory)\makecab.exe" /V1 /F package.ddf | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "MakeCab failed ($LASTEXITCODE)" }
} finally { Pop-Location }
Write-Installer "$work\$base.msi"
$manifest = [ordered]@{version=$Version;productCode=$productCode;files=$files} | ConvertTo-Json -Depth 4
[IO.File]::WriteAllText("$work\manifest.json",$manifest)
[void][IO.Directory]::CreateDirectory($Destination)
foreach ($name in @("$base.zip","$base.msi",'manifest.json')) {
    [IO.File]::Copy("$work\$name","$Destination\$name")
}
Write-Host "Packaged $base ($($files.Count) files, $productCode)"
