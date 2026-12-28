# Windows PowerShell 5.1 on the isolated guest. Never output licensing data.
function Assert-GuestLicense([object[]]$Products,[datetime]$Now) {
    $windows=@($Products | Where-Object {
        $_.ApplicationID -eq '55c92734-d682-4d71-983e-d6ec3f16059f' -and
        $_.LicenseFamily -ceq 'EnterpriseSEval' -and $_.LicenseIsAddon -eq $false
    })
    if ($windows.Count -ne 1 -or $windows[0].LicenseStatus -ne 1 -or
        $windows[0].EvaluationEndDate -isnot [datetime] -or
        $windows[0].EvaluationEndDate.ToUniversalTime() -le $Now.ToUniversalTime()) {
        throw 'Cannot establish an active Windows evaluation license'
    }
}
