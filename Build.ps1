[CmdletBinding()]
param([switch]$Test)
$ErrorActionPreference = 'Stop'
Push-Location -LiteralPath $PSScriptRoot
try {
$ProgressPreference = 'SilentlyContinue'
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
if ($Test) {
    & $dotnet run --project tests -c Release -- --ui
    if ($LASTEXITCODE -ne 0) { throw "Tests failed ($LASTEXITCODE)" }
}
& $dotnet publish src/LocalSweep.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:DebugType=None -o app
if ($LASTEXITCODE -ne 0) { throw "Build failed ($LASTEXITCODE)" }
} finally {
    Pop-Location
}
