param([Parameter(Mandatory)][string]$AppDirectory)
$ErrorActionPreference='Stop'
$exe=(Resolve-Path (Join-Path $AppDirectory 'LocalSweep.exe')).Path
$fixture=[IO.Directory]::CreateDirectory((Join-Path $PSScriptRoot ("..\artifacts\cli-"+[guid]::NewGuid().ToString('N')))).FullName
$report=Join-Path $fixture 'result.json'
[IO.File]::WriteAllText((Join-Path $fixture 'sample.txt'),'abc')
function Test-CommandReport([string[]]$Arguments,[int]$Expected=0) {
    $options=[Diagnostics.ProcessStartInfo]::new($exe)
    $options.UseShellExecute=$false
    $options.CreateNoWindow=$true
    $options.RedirectStandardOutput=$true
    $options.StandardOutputEncoding=[Text.Encoding]::UTF8
    foreach($arg in $Arguments) { $options.ArgumentList.Add($arg) }
    $child=[Diagnostics.Process]::Start($options)
    try {
        $task=$child.StandardOutput.ReadToEndAsync()
        if(!$child.WaitForExit(60000)) { throw 'Read-only command timed out' }
        $body=$task.GetAwaiter().GetResult() | ConvertFrom-Json
        if ($child.ExitCode -ne $Expected -or !$body -or
            ($Expected -eq 0 -and (!$body.readOnly -or $body.command -ne $Arguments[0])) -or
            ($Expected -ne 0 -and !$body.error)) {throw "Invalid response from $($Arguments[0]), exit $($child.ExitCode)"}
        Write-Host "PASS CLI $($Arguments[0]) exit $Expected"
        return $body
    } finally { $child.Dispose() }
}
$version=Test-CommandReport @('--version')
if($version.result.version -cne '1.0.2') { throw "Unexpected app version $($version.result.version)" }
$scan=Test-CommandReport @('analyze',$fixture,'--debug','--out',$report)
$saved=[IO.File]::ReadAllText($report) | ConvertFrom-Json
if(!$scan.result -or !$saved.readOnly -or $saved.command -ne 'analyze' -or !$saved.diagnostics) {throw 'Missing CLI export'}
$null=Test-CommandReport @('--version','--out',$report) 2
$null=Test-CommandReport @('status','--json')
$null=Test-CommandReport @('optimize','--dry-run')
$null=Test-CommandReport @('clean','--delete') 2
$options=[Diagnostics.ProcessStartInfo]::new($exe)
$options.UseShellExecute=$false
$options.CreateNoWindow=$true
$options.RedirectStandardOutput=$true
$options.Arguments='status --watch --interval=1s'
$stream=[Diagnostics.Process]::Start($options)
try {
    foreach($i in 1..2) {
        $next=$stream.StandardOutput.ReadLineAsync()
        if(!$next.Wait(15000)) {throw 'Timed out waiting for stream'}
        $sample=$next.Result|ConvertFrom-Json
        if(!$sample.readOnly -or !$sample.result.CollectedAt) {throw 'Missing live snapshot'}
    }
    $stream.StandardOutput.Close()
    if(!$stream.WaitForExit(10000)) {throw 'Stream did not stop on pipe close'}
    Write-Host 'PASS CLI watch streams two samples and stops on disconnect'
} finally {
    if(!$stream.HasExited) { $stream.Kill() }
    $stream.Dispose()
}
