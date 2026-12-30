# Windows PowerShell 5.1. Launch only a reviewed unsigned 1.0.1 candidate.
$ErrorActionPreference='Stop'
. "$PSScriptRoot\PackageInput.ps1"

$artifacts=Join-Path (Split-Path -Parent $PSScriptRoot) 'artifacts'
$build=Join-Path $artifacts 'build-v2201'
if (Test-Path -LiteralPath $build) {
    $digest='CEF429FA1D6F24DE1E79397B5C00C553BF5BEAE7E7F8F497A928E0C6A65219E1'
} else {
    $build=Join-Path $artifacts 'build-ci'
    $digest='80E2E449BAD41FCB57CE8BE9278BAB7589F404FBAAAFBA846B9A61D7315403A8'
}
# Do not try another build if the selected one is incomplete or changed.
if (!(Test-Path -LiteralPath $build -PathType Container)) {
    throw '找不到候選套件。請依 README.md 準備 artifacts\build-ci 內的 app 與 release\manifest.json。'
}
$app=Assert-PackageDirectory "$build\app"
$release=Assert-PackageDirectory "$build\release"
$manifest=Get-Item -Force -LiteralPath "$release\manifest.json"
if ($manifest.PSIsContainer -or ($manifest.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
    throw 'manifest.json 必須是一般檔案。'
}
$bytes=[IO.File]::ReadAllBytes($manifest.FullName)
$inputStream=[IO.MemoryStream]::new($bytes,$false)
try { $hash=(Get-FileHash -InputStream $inputStream -Algorithm SHA256).Hash }
finally { $inputStream.Dispose() }
if ($hash -cne $digest) { throw 'manifest.json 與核准的候選版本不符。' }

$package=[Text.Encoding]::UTF8.GetString($bytes) | ConvertFrom-Json
$files=@(Get-PackageFiles $app '1.0.1')
if ($package.version -cne '1.0.1' -or $package.productCode -cne $productCode -or
    $files.Count -ne 9 -or $package.files.Count -ne $files.Count) { throw '候選套件版本或檔案數量不符。' }
foreach ($file in $files) {
    $entry=@($package.files | Where-Object path -CEQ $file.path)
    if ($entry.Count -ne 1 -or $entry[0].length -ne $file.length -or $entry[0].sha256 -cne $file.sha256) {
        throw "候選套件檔案不符：$($file.path)"
    }
}

$exe=Join-Path $app 'LocalSweep.exe'
if ($env:LOCALSWEEP_CHECK_ONLY -ceq '1') {
    Write-Output "PASS LocalSweep 1.0.1 - 9 files - $exe"
    return
}
Start-Process -FilePath $exe -WorkingDirectory $app
