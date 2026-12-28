[CmdletBinding()]
param([switch]$Test, [switch]$Package, [ValidatePattern('^[a-zA-Z0-9_-]+$')][string]$BuildId, [ValidatePattern('^[a-fA-F0-9]{40}$')][string]$SigningThumbprint)
$ErrorActionPreference = 'Stop'
Push-Location -LiteralPath $PSScriptRoot
try {
$ProgressPreference = 'SilentlyContinue'
function Invoke-ReleaseSigning([string]$File) {
    if (!$SigningThumbprint) { return }
    $tool=(Get-Command signtool.exe -CommandType Application -ErrorAction Stop).Source
    & $tool sign /sha1 $SigningThumbprint /fd SHA256 /tr http://timestamp.digicert.com /td SHA256 $File
    if ($LASTEXITCODE -ne 0) { throw 'Signing failed' }
    $sig=Get-AuthenticodeSignature -LiteralPath $File
    if ($sig.Status -ne 'Valid' -or $sig.SignerCertificate.Thumbprint -ne $SigningThumbprint -or
        !$sig.TimeStamperCertificate) { throw 'Unverified timestamp or signer' }
}
if ($SigningThumbprint -and !$Package) { throw 'Signing requires a private packaging stage' }
$publish = Join-Path $PSScriptRoot 'app'
if ($Package) {
    $Test=$true
    if (!$BuildId) { $BuildId=[guid]::NewGuid().ToString('N') }
    $stage=Join-Path $PSScriptRoot "artifacts\build-$BuildId"
    if (Test-Path -LiteralPath $stage) { throw "Use a new BuildId. Keeping $stage" }
    [void](New-Item -ItemType Directory -Path $stage)
    $env:LOCALSWEEP_SHOT_ID="build-$BuildId"
    $publish=Join-Path $stage 'app'
    $assets=Join-Path $stage 'release'
    $version=([xml](Get-Content src/LocalSweep.csproj -Raw)).Project.PropertyGroup.Version
}

$tools = Join-Path $PSScriptRoot '.tools'
$engine = Join-Path $PSScriptRoot 'engine'
[IO.Directory]::CreateDirectory($tools) | Out-Null
[IO.Directory]::CreateDirectory($engine) | Out-Null
function Get-VerifiedAsset($url,$destination,$algorithm,$expected) {
    if (-not (Test-Path -LiteralPath $destination)) {
        Invoke-WebRequest -UseBasicParsing -Uri $url -OutFile $destination -TimeoutSec 420
    }
    if ((Get-FileHash -Algorithm $algorithm -LiteralPath $destination).Hash -ne $expected) { throw "Unexpected checksum for $destination" }
    Write-Host "Verified $destination"
}
Get-VerifiedAsset 'https://github.com/tw93/Mole/releases/download/V1.48.0-windows/analyze-windows-x64.exe' "$engine\analyze.exe" SHA256 '49d4363e4467ee784bc9f7aaa96cbbf62aece4d87f34072fd00d049cf85eb85f'
if (-not (Test-Path -LiteralPath "$tools\dotnet\dotnet.exe")) {
    Get-VerifiedAsset 'https://builds.dotnet.microsoft.com/dotnet/Sdk/10.0.405/dotnet-sdk-10.0.405-win-x64.zip' "$tools\sdk.zip" SHA512 '0f6f74b00a3a610520f722ae54ef00fdd5039df797eae23f42ed705a0d7d156759ca4aedbf888f5039d60d75e9a547e330e03e3f73a567a06c519fb09237c282'
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::ExtractToDirectory("$tools\sdk.zip","$tools\dotnet")
}

$env:DOTNET_ROOT = Join-Path $tools 'dotnet'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
$env:DOTNET_CLI_HOME = Join-Path $tools 'home'
$env:DOTNET_NOLOGO = '1'
$dotnet = Join-Path $env:DOTNET_ROOT 'dotnet.exe'
$project='src/LocalSweep.csproj'
$isolate=@()
if ($Package) { $isolate=@('--artifacts-path',"$stage\compiled") }
if ($Test) {
    & $dotnet run --project tests -c Release @isolate -- --ui
    if ($LASTEXITCODE -ne 0) { throw "Tests failed ($LASTEXITCODE)" }
}
if ($Package) {
    . "$PSScriptRoot\packaging\BuildInputs.ps1"
    Assert-BuildSdk $dotnet
    New-BuildInputs $PSScriptRoot "$stage\inputs"
    $project="$stage\inputs\src\LocalSweep.csproj"
    $isolate=@('--artifacts-path',"$stage\product-compiled")
}
& $dotnet publish $project -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:DebugType=None @isolate -o $publish
if ($LASTEXITCODE -ne 0) { throw "Build failed ($LASTEXITCODE)" }
if ($Package) {
    Invoke-ReleaseSigning "$publish\LocalSweep.exe"
    Publish-CheckedProbe $dotnet "$stage\inputs" "$stage\probe-compiled" "$stage\probe" $publish
    $powershell=Join-Path ([Environment]::SystemDirectory) 'WindowsPowerShell\v1.0\powershell.exe'
    & $powershell -NoProfile -STA -File .\tests\Smoke.ps1 -AppDirectory $publish
    if ($LASTEXITCODE -ne 0) { throw "Packaged GUI smoke failed" }
    & pwsh -NoProfile -File .\tests\CommandChecks.ps1 -AppDirectory $publish
    if ($LASTEXITCODE -ne 0) { throw "Packaged CLI smoke failed" }
    foreach ($script in 'Package.ps1','Test-Package.ps1') {
        & $powershell -NoProfile -File ".\packaging\$script" -Source $publish -Destination $assets -Version $version
        if ($LASTEXITCODE -ne 0) { throw "Packaging step failed: $script" }
        if ($script -eq 'Package.ps1') { Invoke-ReleaseSigning "$assets\LocalSweep-$version-win-x64.msi" }
    }
    $lines=Get-ChildItem -LiteralPath $assets -File | Sort-Object Name | ForEach-Object {
        (Get-FileHash -LiteralPath $_.FullName).Hash.ToLowerInvariant()+'  '+$_.Name
    }
    [IO.File]::WriteAllLines("$assets\SHA256SUMS.txt",[string[]]$lines,[Text.Encoding]::ASCII)
    Write-Host "Verified assets in $assets"
    Write-Host "SHA256SUMS.txt digest $((Get-FileHash -LiteralPath "$assets\SHA256SUMS.txt").Hash)"
}
} finally {
    Pop-Location
}
