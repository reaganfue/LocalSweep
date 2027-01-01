# Windows PowerShell 5.1. Launch only a reviewed unsigned candidate.
$ErrorActionPreference='Stop'
. "$PSScriptRoot\PackageInput.ps1"

$artifacts=Join-Path (Split-Path -Parent $PSScriptRoot) 'artifacts'
$ready=Join-Path $artifacts 'ux-ready'
$v10201=Join-Path $artifacts 'build-v10201'
$v10201Digest='105E50DF81E09C663AE60FB9065A8C61B9700A2AF6D9F592407A68C3D8B77E5E'
$status01=Join-Path $artifacts 'build-status01'
$status01Digest='3F0CC0E349FF3C25DFCF3CA985BAEEA03B5C931BD3B62EF36137546F1632AE1C'
$h101=Join-Path $artifacts 'build-h101'
$h101Digest='CE9333C0AA076D308771CBAB4512F0B1F61AE5A476A1665308638A7804013105'
$rp02=Join-Path $artifacts 'build-rp02'
$rp02Digest='BDDF109CED9C85B216ABAE749F8F9F14F783C8C5A2B8183C670A2C397C9EE288'
$parity=Join-Path $artifacts 'build-parity01'
$parityDigest='ACFF4F4D8764A002CE71729AB318D00253D96DF5BD28FC07EDD1754B4DC50B7C'
$guiDigest='A9AEE756455FC0BB9405491B22BB0340AFFF1C53F48C7AD5CC559D05DE513E89'
if (Test-Path -LiteralPath $v10201) {
    $build=$v10201
    $digest=$v10201Digest
} elseif (Test-Path -LiteralPath $status01) {
    $build=$status01
    $digest=$status01Digest
} elseif (Test-Path -LiteralPath $h101) {
    $build=$h101
    $digest=$h101Digest
} elseif (Test-Path -LiteralPath $rp02) {
    $build=$rp02
    $digest=$rp02Digest
} elseif (Test-Path -LiteralPath $parity) {
    $build=$parity
    $digest=$parityDigest
} elseif (Test-Path -LiteralPath $ready) {
    $build=Join-Path $ready 'artifacts\build-ci'
    $digest=$guiDigest
} elseif (Test-Path -LiteralPath "$artifacts\build-v2201") {
    $build=Join-Path $artifacts 'build-v2201'
    $digest='CEF429FA1D6F24DE1E79397B5C00C553BF5BEAE7E7F8F497A928E0C6A65219E1'
} else {
    $build=Join-Path $artifacts 'build-ci'
    $digest=@(
        '80E2E449BAD41FCB57CE8BE9278BAB7589F404FBAAAFBA846B9A61D7315403A8'
        $guiDigest
        $parityDigest
        $rp02Digest
        $h101Digest
        $status01Digest
        $v10201Digest
    )
}
# Do not try another build if the selected one is incomplete or changed.
if (!(Test-Path -LiteralPath $build -PathType Container)) {
    throw "找不到候選套件。請確認 $build 內的 app 與 release\manifest.json。"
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
if ($digest -cnotcontains $hash) { throw 'manifest.json 與核准的候選版本不符。' }

# Only a previously approved digest can select the 1.0.1 identity.
$legacy=$hash -cne $v10201Digest
$version=if ($legacy) { '1.0.1' } else { '1.0.2' }
if ($legacy) { $productCode='{1B7CABF1-02E2-4A43-97F4-5EB98FBE2A3C}' }
$package=[Text.Encoding]::UTF8.GetString($bytes) | ConvertFrom-Json
# Keep the same files open for shared reading only from validation through
# process creation. Never open a linked engine directory or payload file.
$null=Assert-PackageDirectory "$app\engine"
$handles=[Collections.Generic.List[IO.FileStream]]::new()
try {
    foreach ($name in $payload.Keys) {
        $item=Get-Item -LiteralPath (Join-Path $app $name) -Force
        if ($item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "候選套件必須使用一般檔案：$name"
        }
        $handles.Add([IO.File]::Open($item.FullName,'Open','Read','Read'))
    }
    $files=@(Get-PackageFiles $app $version -LegacyCandidate:$legacy)
    if ($package.version -cne $version -or $package.productCode -cne $productCode -or
        $files.Count -ne 9 -or $package.files.Count -ne $files.Count) { throw '候選套件版本或檔案數量不符。' }
    foreach ($file in $files) {
        $entry=@($package.files | Where-Object path -CEQ $file.path)
        if ($entry.Count -ne 1 -or $entry[0].length -ne $file.length -or $entry[0].sha256 -cne $file.sha256) {
            throw "候選套件檔案不符：$($file.path)"
        }
    }

    $exe=Join-Path $app 'LocalSweep.exe'
    if ($env:LOCALSWEEP_CHECK_ONLY -ceq '1') {
        Write-Output "PASS LocalSweep $version - 9 files - $exe"
        return
    }
    Start-Process -FilePath $exe -WorkingDirectory $app
} finally {
    foreach ($handle in $handles) { $handle.Dispose() }
}
