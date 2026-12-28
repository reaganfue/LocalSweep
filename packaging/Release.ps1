[CmdletBinding()]
param([switch]$Publish)
$ErrorActionPreference='Stop'

function Assert-Approval($Run,[string]$Approved,[string]$Main,[string]$Tag) {
    if ($Approved -cnotmatch '^[0-9a-f]{40}$' -or $Main -cne $Approved -or $Tag -cne $Approved -or
        $Run.head_sha -cne $Approved -or $Run.status -cne 'completed' -or $Run.conclusion -cne 'success' -or
        $Run.head_branch -cne 'main' -or $Run.event -cne 'push' -or $Run.path -cne '.github/workflows/build.yml') {
        throw 'Build, main, tag and approval must describe the same successful main push.'
    }
}
function Assert-ReleaseFiles([string]$Root,[string]$ApprovedDigest) {
    $expected=@('LocalSweep-1.0.0-win-x64.msi','LocalSweep-1.0.0-win-x64.zip','manifest.json')
    $actual=@(Get-ChildItem -LiteralPath $Root -Force)
    if ($actual.Count -ne 4 -or ($actual | Where-Object { $_.PSIsContainer -or $_.LinkType }) -or
        (Compare-Object ($expected+'SHA256SUMS.txt') $actual.Name -CaseSensitive)) { throw 'Unexpected release files' }
    $sums=Join-Path $Root 'SHA256SUMS.txt'
    if ($ApprovedDigest -notmatch '^[a-f0-9]{64}$' -or (Get-FileHash -LiteralPath $sums).Hash -ne $ApprovedDigest) {
        throw 'Different checksums than approved'
    }
    $lines=@(Get-Content -LiteralPath $sums)
    if ($lines.Count -ne $expected.Count) { throw 'Incomplete checksums' }
    foreach ($name in $expected) {
        $hash=(Get-FileHash -LiteralPath (Join-Path $Root $name)).Hash.ToLowerInvariant()
        if ($lines -cnotcontains "$hash  $name") { throw "Different asset: $name" }
    }
    if ((Get-Content -LiteralPath "$Root\manifest.json" -Raw | ConvertFrom-Json).version -cne '1.0.0') {
        throw 'Unexpected manifest'
    }
}
function Assert-RemoteAssets($Info,[bool]$IsDraft,[string]$tag,[array]$files) {
    if ($Info.tag_name -cne $tag -or $Info.draft -ne $IsDraft -or $Info.assets.Count -ne $files.Count) { throw 'Release state changed' }
    foreach ($file in $files) {
        $matchesByName=@($Info.assets | Where-Object name -CEQ $file.Name)
        $digest='sha256:'+(Get-FileHash -LiteralPath $file.FullName).Hash.ToLowerInvariant()
        if ($matchesByName.Count -ne 1 -or $matchesByName[0].state -ne 'uploaded' -or $matchesByName[0].digest -cne $digest) {
            throw "Unverified remote digest: $($file.Name)"
        }
    }
}
if (!$Publish) { return }
if ($env:GITHUB_ACTIONS -cne 'true' -or $env:GITHUB_REPOSITORY -cne 'reaganfue/LocalSweep' -or
    $env:GITHUB_EVENT_NAME -cne 'workflow_dispatch' -or $env:GITHUB_REF -cne 'refs/heads/main' -or
    $env:GITHUB_SHA -cne $env:APPROVED_COMMIT -or $env:APPROVED_RUN -notmatch '^\d+$') { throw 'Manual main dispatch required' }

function Invoke-GitHubCli {
    $out=& gh @args
    if ($LASTEXITCODE -ne 0) { throw 'Check remote state before taking any further action.' }
    return $out
}
function Get-Remote([string]$Endpoint) {
    Invoke-GitHubCli api "repos/$env:GITHUB_REPOSITORY/$Endpoint" | ConvertFrom-Json
}
function Confirm-Release {
    $run=Get-Remote "actions/runs/$env:APPROVED_RUN"
    $main=(Get-Remote 'git/ref/heads/main').object.sha
    $ref=(Get-Remote "git/ref/tags/$tag").object
    if ($ref.type -ceq 'tag') { $ref=(Get-Remote "git/tags/$($ref.sha)").object }
    if ($ref.type -cne 'commit') { throw 'Expected a commit tag' }
    Assert-Approval $run $env:APPROVED_COMMIT $main $ref.sha
}
$tag='v1.0.0'
Confirm-Release
$root=Join-Path $env:RUNNER_TEMP ([guid]::NewGuid().ToString('N'))
Invoke-GitHubCli run download $env:APPROVED_RUN --name LocalSweep-win-x64 --dir $root
Assert-ReleaseFiles $root $env:APPROVED_DIGEST
$files=@(Get-ChildItem -LiteralPath $root -File)
$existing=Invoke-GitHubCli api --paginate "repos/$env:GITHUB_REPOSITORY/releases?per_page=100" --jq '.[].tag_name'
if ($existing -contains $tag) { throw 'Existing release or draft. Inspect it, never overwrite.' }
Confirm-Release
$paths=$files.FullName
Invoke-GitHubCli release create $tag --verify-tag --draft --title 'LocalSweep v1.0.0' --notes-file CHANGELOG.md @paths
$draft=Invoke-GitHubCli release view $tag --json databaseId,isDraft,tagName | ConvertFrom-Json
if (!$draft.isDraft -or $draft.tagName -cne $tag -or !$draft.databaseId) { throw 'No matching draft' }
$endpoint="releases/$($draft.databaseId)"
Assert-ReleaseFiles $root $env:APPROVED_DIGEST
Assert-RemoteAssets (Get-Remote $endpoint) $true $tag $files
Confirm-Release
$receipt=Invoke-GitHubCli api -X PATCH "repos/$env:GITHUB_REPOSITORY/$endpoint" -F draft=false | ConvertFrom-Json
Assert-RemoteAssets $receipt $false $tag $files
Assert-RemoteAssets (Get-Remote $endpoint) $false $tag $files
Write-Host "Published and verified $($receipt.html_url)"
