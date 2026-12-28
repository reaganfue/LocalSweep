[CmdletBinding()]
param([Parameter(Mandatory)][string]$Directory)
$ErrorActionPreference='Stop'
. "$PSScriptRoot\Release.ps1"
$root=(Resolve-Path -LiteralPath $Directory).Path
$sha=(Get-FileHash -LiteralPath "$root\SHA256SUMS.txt").Hash
$commit='a'*40
$run=[pscustomobject]@{path='.github/workflows/build.yml';head_sha=$commit;event='push';head_branch='main';conclusion='success';status='completed'}
function Assert-Refused([string]$case,[scriptblock]$call) {
    try { & $call } catch { Write-Host "PASS refused $case"; return }
    throw "Expected refusal: $case"
}
Assert-Approval $run $commit $commit $commit
Assert-ReleaseFiles $root $sha
Assert-Refused 'missing Windows 11 receipt' { Assert-ReleaseReadiness $root $sha '' ('A'*40) }
Assert-Refused 'invalid Windows 11 receipt' { Assert-ReleaseReadiness $root $sha 'YWJj' ('A'*40) }
Assert-Refused 'different tag' { Assert-Approval $run $commit $commit ('b'*40) }
Assert-Refused 'different main' { Assert-Approval $run $commit ('b'*40) $commit }
Assert-Refused 'different approval' { Assert-Approval $run ('b'*40) $commit $commit }
$run.event='pull_request'
Assert-Refused 'pull request' { Assert-Approval $run $commit $commit $commit }
$run.event='push'
$run.conclusion='failure'
Assert-Refused 'failed run' { Assert-Approval $run $commit $commit $commit }
Assert-Refused 'different checksums' { Assert-ReleaseFiles $root ('0'*64) }
Assert-Refused 'missing release asset' { Assert-ReleaseFiles (Split-Path -Parent $root) $sha }
$files=@(Get-ChildItem -LiteralPath $root -File)
$tag='v1.0.1'
$draft=[pscustomobject]@{tag_name=$tag;draft=$true;assets=@(
    foreach ($file in $files) {
        [pscustomobject]@{name=$file.Name;state='uploaded';digest=('sha256:'+(Get-FileHash -LiteralPath $file.FullName).Hash.ToLowerInvariant())}
    }
)}
Assert-RemoteAssets $draft $true $tag $files
Assert-Refused 'still a draft' { Assert-RemoteAssets $draft $false $tag $files }
$draft.draft=$false
Assert-Refused 'already published' { Assert-RemoteAssets $draft $true $tag $files }
$draft.draft=$true
$draft.assets[0].state='starter'
Assert-Refused 'incomplete upload' { Assert-RemoteAssets $draft $true $tag $files }
$draft.assets[0].state='uploaded'
$draft.assets[1].digest='sha256:'+('b'*64)
Assert-Refused 'changed draft asset' { Assert-RemoteAssets $draft $true $tag $files }
Write-Host 'PASS release approval and file checks. No remote operations.'
