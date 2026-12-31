# Run with Windows PowerShell 5.1. Only interact with the instance launched here.
param([switch]$Drive, [string]$AppDirectory)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
$workspace = Split-Path -Parent $PSScriptRoot
if (!$AppDirectory) { $AppDirectory = Join-Path $workspace 'app' }
$exe = Join-Path $AppDirectory 'LocalSweep.exe'
$sample = Join-Path $workspace ('artifacts\smoke-' + [guid]::NewGuid().ToString('N'))
$child = Join-Path $sample ([string][char]0x6E2C + [char]0x8A66 + ' folder')
[IO.Directory]::CreateDirectory($child) | Out-Null
[IO.File]::WriteAllBytes((Join-Path $child 'one.tmp'),[byte[]]::new(300))
[IO.File]::WriteAllBytes((Join-Path $sample 'two.tmp'),[byte[]]::new(100))
function Get-SampleManifest {
    Get-ChildItem -LiteralPath $sample -File -Recurse | ForEach-Object {
        '{0}|{1}|{2}|{3}' -f $_.FullName,$_.LastWriteTimeUtc.Ticks,$_.CreationTimeUtc.Ticks,(Get-FileHash -LiteralPath $_.FullName).Hash
    }
}
$before = @(Get-SampleManifest)
$aliasCreated = $false
$process = $null
try {
    if ($Drive) {
        # Temporary, session-local DOS drive for this test folder. No mount or format.
        # Remove only the exact association made by this run, without broadcasting it.
        Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.Text;
public static class TestDrive {
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
    public static extern bool DefineDosDevice(int flags, string drive, string target);
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
    public static extern uint QueryDosDevice(string drive, StringBuilder target, int length);
    public static string Target(string drive) {
        var text = new StringBuilder(32768);
        if (QueryDosDevice(drive,text,text.Capacity) != 0) return text.ToString();
        if (Marshal.GetLastWin32Error() == 2) return null;
        throw new System.ComponentModel.Win32Exception();
    }
}
'@
        $letter = 90..75 | ForEach-Object { ([string][char]$_)+':' } | Where-Object { ![TestDrive]::Target($_) } | Select-Object -First 1
        if (!$letter) { throw 'No free test drive' }
        $mapping = '\??\' + $sample
        $aliasCreated = [TestDrive]::DefineDosDevice(9,$letter,$mapping)
        if (!$aliasCreated -or [TestDrive]::Target($letter) -ne $mapping) { throw 'Cannot verify test mapping' }
        Write-Output "Temporary drive $letter for $sample"
    }
    $process = Start-Process -FilePath $exe -PassThru -WorkingDirectory $sample -WindowStyle Normal
    $deadline = [datetime]::UtcNow.AddSeconds(25)
    do {
        Start-Sleep -Milliseconds 150
        $process.Refresh()
        if ($process.HasExited -or [datetime]::UtcNow -gt $deadline) {throw 'Window did not open'}
    } until ($process.MainWindowHandle -ne [IntPtr]::Zero)
    $window = [Windows.Automation.AutomationElement]::FromHandle($process.MainWindowHandle)
    function Find-Widget([string]$id) {
        $condition=[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::AutomationIdProperty, $id)
        $window.FindFirst([Windows.Automation.TreeScope]::Descendants,$condition)
    }
    function Wait-Widget([string]$id, [string]$expected='') {
        $end = [datetime]::UtcNow.AddSeconds(20)
        do {
            Start-Sleep -Milliseconds 100
            $control=Find-Widget $id
            if ($control -and -not $control.Current.IsOffscreen -and (!$expected -or $control.Current.Name -eq $expected)) { return $control }
        } while ([datetime]::UtcNow -lt $end)
        throw "Control $id did not reach '$expected'"
    }
    function Invoke-Widget([string]$id) {
        (Wait-Widget $id).GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
    }
    Write-Output ('Build ' + (Get-FileHash -LiteralPath $exe).Hash)
    Write-Output ('Engine ' + (Get-FileHash -LiteralPath (Join-Path $AppDirectory 'engine\analyze.exe')).Hash)
    $target = Wait-Widget 'Target'
    $value = $target.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)
    if ($Drive) {
        $drives = Wait-Widget 'Drives'
        $condition = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::ListItem)
        $matched = $false
        foreach($row in $drives.FindAll([Windows.Automation.TreeScope]::Children,$condition)) {
            $row.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
            if ($value.Current.Value -eq ($letter+'\')) { $matched = $true; break }
        }
        if (!$matched -or [TestDrive]::Target($letter) -ne $mapping) { throw 'Did not select isolated drive' }
        Write-Output "PASS selected drive root $($value.Current.Value)"
    } else {
        $value.SetValue($sample)
    }
    $deepMode = (Wait-Widget 'DeepMode').GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern)
    if ($deepMode.Current.ToggleState -ne [Windows.Automation.ToggleState]::Off) { throw 'Unexpected deep scan' }
    $deepMode.Toggle()
    if ($deepMode.Current.ToggleState -ne [Windows.Automation.ToggleState]::On) { throw 'Cannot opt in' }
    Write-Output 'PASS packaged deep scan is opt-in'
    Invoke-Widget 'StartScan'
    $size = Wait-Widget 'TotalSize' '400 B'
    $count = Wait-Widget 'FileCount' '2'
    Write-Output ("PASS published scan: {0}, {1} files" -f $size.Current.Name,$count.Current.Name)
    Invoke-Widget 'NavPreview'
    $preview = Wait-Widget 'SelectedSize' '0 B'
    $empty = Wait-Widget 'PreviewEmpty'
    if ([string]::IsNullOrEmpty($empty.Current.Name)) {throw 'Missing preview explanation'}
    Write-Output 'PASS preview has no candidates outside known roots'
    Invoke-Widget 'NavSimulation'
    $null = Wait-Widget 'IncludedBytes' '0 B'
    $trial = Wait-Widget 'RunSimulation'
    if ($trial.Current.IsEnabled) {throw 'Simulation enabled with no selection'}
    Invoke-Widget 'Deep'
    $null = Wait-Widget 'DeepBytes' '0 B'
    Write-Output 'PASS published simulation shows zero bytes and requires a selection'
    if ((Wait-Widget 'PrepareCleanup').Current.IsEnabled) { throw 'Cleanup enabled without a verified plan' }
    Invoke-Widget 'NavHistory'
    $null = Wait-Widget 'StartHere'
    $null = Wait-Widget 'OpenBin'
    Write-Output 'PASS empty history and disabled cleanup in the packaged app'
    if (!$Drive) {
        Invoke-Widget 'NavFiles'
        $rootPath=(Wait-Widget 'FileRoot').GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)
        if ($rootPath.Current.Value -ne $sample) { throw 'File analysis did not inherit the fixture path' }
        Invoke-Widget 'ScanFiles'
        $deadline = [datetime]::UtcNow.AddSeconds(20)
        do {
            Start-Sleep -Milliseconds 100
            if ([datetime]::UtcNow -gt $deadline) { throw 'Missing file analysis result' }
        } until ((Wait-Widget 'FileStatus').Current.Name -like '*400 B*')
        # A1.01/04/08/10: the scan shows a summary and the overview only offers inspection.
        $summary = Wait-Widget 'OverviewSummary'
        if ($summary.Current.Name -notlike '*400 B*') { throw 'Overview does not show the 400 B scope' }
        Invoke-Widget 'OverviewTab'
        $overview = Wait-Widget 'OverviewList'
        $items = [Windows.Automation.PropertyCondition]::new(
            [Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::ListItem)
        if ($overview.FindAll([Windows.Automation.TreeScope]::Children, $items).Count -ne 1) {
            throw 'Expected one overview source for the two sample files'
        }
        foreach ($id in 'ReviewSelected','OpenFiles','PreviewFile') {
            $action = Find-Widget $id
            if ($action -and !$action.Current.IsOffscreen -and $action.Current.IsEnabled) {
                throw "Unexpected action available on overview: $id"
            }
        }
        Invoke-Widget 'OverviewMap'
        $null = Wait-Widget 'MapTotal' '400 B'
        Write-Output 'PASS read-only overview opens the full 400 B map'
        Invoke-Widget 'MapTab'
        $null = Wait-Widget 'MapTotal' '400 B'
        Write-Output 'PASS packaged file scan and treemap agree on 400 B'
        function Wait-MapRows([int]$expectedRows) {
            $list = Wait-Widget 'MapList'
            $end = [datetime]::UtcNow.AddSeconds(5)
            do {
                $rows = $list.FindAll([Windows.Automation.TreeScope]::Children, $items)
                if ($rows.Count -eq $expectedRows) { return }
                Start-Sleep -Milliseconds 100
            } while ([datetime]::UtcNow -lt $end)
            throw "Expected $expectedRows map rows, found $($rows.Count)"
        }
        Wait-MapRows 2
        $query = (Wait-Widget 'DirectorySearch').GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)
        $query.SetValue('two')
        Wait-MapRows 1
        $null = Wait-Widget 'MapTotal' '400 B'
        Invoke-Widget 'ClearDirectoryQuery'
        Wait-MapRows 2
        if ($query.Current.Value -ne '') { throw 'Directory search was not cleared' }
        Write-Output 'PASS A2.03 directory search preserves 400 B and clearing restores both rows'
        Invoke-Widget 'NavApps'
        $deadline = [datetime]::UtcNow.AddSeconds(20)
        do {
            Start-Sleep -Milliseconds 100
            if ([datetime]::UtcNow -gt $deadline) { throw 'Application inventory did not finish' }
        } until ((Wait-Widget 'Search').Current.IsEnabled)
        if ((Wait-Widget 'Proceed').Current.IsEnabled) { throw 'Uninstall enabled with no selection' }
        Write-Output 'PASS installed app search ready, uninstall disabled without selection'
    }
    if (Compare-Object $before @(Get-SampleManifest)) {throw 'Changed fixture'}
    Write-Output 'PASS original names, creation/write times and hashes unchanged'
} finally {
    try {
        if ($process -and !$process.HasExited) {
            $null = $process.CloseMainWindow()
            if (!$process.WaitForExit(10000)) { throw 'Test window still open' }
        }
    } finally {
        if ($aliasCreated) {
            if (![TestDrive]::DefineDosDevice(15,$letter,$mapping) -or [TestDrive]::Target($letter) -eq $mapping) { throw 'Could not release test drive' }
            Write-Output "PASS released temporary $letter mapping"
        }
    }
}
