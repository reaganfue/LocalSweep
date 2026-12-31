using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace LocalSweep;

// All PowerShell programs are constants. Never pass registry values, display text,
// command-line input or drive labels into the PowerShell parser.
internal static class MaintenanceCommand
{
    internal const string Header="""
        $ErrorActionPreference='Stop'
        $ProgressPreference='SilentlyContinue'
        $WarningPreference='SilentlyContinue'
        $env:PSModulePath=$PSHOME+'\Modules'
        Set-StrictMode -Version 3
        """;

    private const string Health="""
        $disks=@(Storage\Get-PhysicalDisk)
        $rows=foreach ($disk in $disks) {
            $id=$name=''
            $status='Unknown'
            if ($null -ne $disk.PSObject.Properties['DeviceId']) { $id=[string]$disk.DeviceId }
            if ($id -cnotmatch '\A[0-9]+\z') { $id='' }
            if ($null -ne $disk.PSObject.Properties['HealthStatus']) {
                switch -CaseSensitive ([string]$disk.HealthStatus) {
                    'Healthy' { $status='Healthy' }
                    'Warning' { $status='Warning' }
                    'Unhealthy' { $status='Unhealthy' }
                }
            }
            if ($null -ne $disk.PSObject.Properties['FriendlyName']) { $name=[string]$disk.FriendlyName }
            $encoded=[Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($name))
            '{0},{1},{2}' -f $id,$status,$encoded
        }
        [Console]::WriteLine('disk-list:'+$disks.Count+':'+($rows -join '|'))
        """;

    private const string Update="""
        $session=New-Object -ComObject Microsoft.Update.Session
        $searcher=$session.CreateUpdateSearcher()
        $searcher.Online=$false
        $scan=$searcher.Search('IsInstalled=0')
        if ($scan.ResultCode -ne 2 -or $null -eq $scan.Updates) { throw 'incomplete query' }
        $n=0
        foreach ($update in $scan.Updates) {
            if ($update.MsrcSeverity -in @('Important','Critical')) { $n++ }
        }
        [Console]::WriteLine(('windows-update:{0}:{1}' -f $scan.Updates.Count,$n))
        """;

    private const string Delivery="""
        $files=@(CimCmdlets\Get-CimInstance -Namespace root/Microsoft/Windows/DeliveryOptimization -ClassName MSFT_DeliveryOptimizationFile -OperationTimeoutSec 10)
        if ($files.Count -gt 16384) { throw 'too many transfers' }
        $seen=@{}
        $rows=foreach ($file in $files) {
            $id=[string]$file.FileId
            if ($id -notmatch '^[A-Za-z0-9+/=_-]{1,128}$' -or $seen.ContainsKey($id) -or $file.IsPinned -isnot [bool]) { throw 'unverified entry' }
            $seen[$id]=$true
            '{0},{1},{2}' -f $file.Status,([int]$file.IsPinned),$file.FileSizeInCache
        }
        [Console]::WriteLine('delivery:'+$files.Count+':'+($rows -join '|'))
        """;

    private const string Image="""
        $image=Dism\Repair-WindowsImage -Online -CheckHealth
        [Console]::WriteLine('dism:'+[string]$image.ImageHealthState)
        """;

    private const string Dns="""
        $before=@(DnsClient\Get-DnsClientCache).Count
        DnsClient\Clear-DnsClientCache -Confirm:$false
        $after=@(DnsClient\Get-DnsClientCache).Count
        [Console]::WriteLine(('dns:{0}:{1}' -f $before,$after))
        """;

    private const string Disk="""
        function Deny([string]$reason) { [Console]::WriteLine('blocked:'+$reason); exit 0 }
        $letter=$env:LS_DRIVE
        if ($letter -cnotmatch '^[A-Z]$') { Deny 'identity' }
        $vol=@(Storage\Get-Volume -DriveLetter $letter)
        if ($vol.Count -ne 1 -or $vol[0].Path -ne $env:LS_VOLUME -or $vol[0].DriveType -ne 'Fixed') { Deny 'identity' }
        $volume=$vol[0]
        if ($volume.HealthStatus -ne 'Healthy') { Deny 'health' }
        $part=@(Storage\Get-Partition -DriveLetter $letter)
        if ($part.Count -ne 1 -or $null -eq $part[0].DiskNumber) { Deny 'identity' }
        $number=$part[0].DiskNumber
        $drive=@(Storage\Get-Disk -Number $number)
        if ($drive.Count -ne 1 -or $drive[0].HealthStatus -ne 'Healthy') { Deny 'health' }
        $physical=@(Storage\Get-PhysicalDisk | Where-Object { $_.DeviceId -eq [string]$number })
        if ($physical.Count -ne 1 -or $physical[0].HealthStatus -ne 'Healthy') { Deny 'health' }
        $trim=$env:LS_TRIM -eq 'yes'
        if ($trim -and ($volume.FileSystemType -notin @('NTFS','ReFS') -or $physical[0].MediaType -ne 'SSD')) { Deny 'media' }
        $battery=@(CimCmdlets\Get-CimInstance Win32_Battery -OperationTimeoutSec 4)
        if ($battery.Count -gt 0) {
            $sources=@(CimCmdlets\Get-CimInstance -Namespace root/wmi -ClassName BatteryStatus -OperationTimeoutSec 4 | Where-Object { $_.Active })
            if ($sources.Count -lt $battery.Count) { Deny 'power' }
            foreach ($source in $sources) {
                if ($source.PowerOnline -ne $true -or $source.Discharging -ne $false) { Deny 'power' }
            }
        }
        if ($trim) { Storage\Optimize-Volume -InputObject $volume -ReTrim }
        else { Storage\Optimize-Volume -InputObject $volume }
        $check=@(Storage\Get-Volume -DriveLetter $letter)
        if ($check.Count -ne 1 -or $check[0].Path -ne $env:LS_VOLUME -or $check[0].HealthStatus -ne 'Healthy') { throw 'cannot verify' }
        [Console]::WriteLine('volume:Healthy')
        """;

    internal static ProcessStartInfo StartInfo(MaintenanceItem item)
    {
        string root=Environment.SystemDirectory;
        const string shell=@"WindowsPowerShell\v1.0\powershell.exe";
        string file=item.Id switch { "sfc"=>"sfc.exe", "arp"=>"netsh.exe", _=>shell };
        var info=new ProcessStartInfo(Path.Combine(root,file))
        {
            WorkingDirectory=root,UseShellExecute=false,CreateNoWindow=true,
            RedirectStandardOutput=true,RedirectStandardError=true
        };
        info.Environment["PATH"]=root+";"+Path.Combine(root,"wbem");
        info.Environment["PSModulePath"]=Path.Combine(root,@"WindowsPowerShell\v1.0\Modules");
        info.Environment.Remove("PSExecutionPolicyPreference");
        if (item.Id=="sfc") info.ArgumentList.Add("/scannow");
        else if (item.Id=="arp")
        {
            foreach (string arg in new[] { "interface","ip","delete","arpcache" }) info.ArgumentList.Add(arg);
        }
        else
        {
            string program=item.Id switch
            {
                "disk-health"=>Health, "windows-update"=>Update, "dism"=>Image, "dns"=>Dns,"delivery"=>Delivery,
                "optimize"=>Disk, ['r','e','t','r','i','m','-',>= 'A' and <= 'Z']=>Disk,
                _=>throw new InvalidOperationException("不支援的維護操作")
            };
            if (program==Disk)
            {
                info.Environment["LS_DRIVE"]=(item.Id=="optimize" ? root[0] : item.Id[^1]).ToString();
                info.Environment["LS_VOLUME"]=item.Volume ?? throw new InvalidOperationException();
                info.Environment["LS_TRIM"]=item.Id=="optimize" ? "no" : "yes";
            }
            foreach (var arg in new[] { "-NoLogo","-NoProfile","-NonInteractive","-Command",Header+"\n"+program })
                info.ArgumentList.Add(arg);
        }
        return info;
    }
    private static readonly Encoding StrictUtf8=new UTF8Encoding(false,true);

    private static string? DiskName(string encoded)
    {
        try
        {
            var bytes=Convert.FromBase64String(encoded);
            if(Convert.ToBase64String(bytes)!=encoded) return null;
            string name=StrictUtf8.GetString(bytes);
            foreach(var rune in name.EnumerateRunes())
                if(Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format or
                    UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator) return null;
            return name;
        }
        catch(Exception ex) when(ex is FormatException or DecoderFallbackException) { return null; }
    }

    private static MaintenanceResult DiskList(string[] parts)
    {
        const string id="disk-health";
        static MaintenanceResult Invalid()=>new(id,"Unknown",0,"無法核對完整的磁碟清單、裝置編號或狀態，請在 Windows 中確認磁碟健康狀態。");
        if(parts is not ["disk-list",var count,var rows] || rows.Length==0) return Invalid();
        var records=rows.Split('|');
        if(records.Length.ToString(CultureInfo.InvariantCulture)!=count) return Invalid();
        var devices=new HashSet<uint>();
        var lines=new List<string>();
        int healthy=0,warning=0,unhealthy=0,unknown=0;
        foreach(string row in records)
        {
            if(row.Split(',') is not [var number,var status,var encoded] ||
                !number.All(char.IsAsciiDigit) ||
                !uint.TryParse(number,NumberStyles.None,CultureInfo.InvariantCulture,out uint device) ||
                !devices.Add(device) || DiskName(encoded) is not {} name) return Invalid();
            string state;
            switch(status)
            {
                case "Healthy": healthy++; state="健康"; break;
                case "Warning": warning++; state="警告"; break;
                case "Unhealthy": unhealthy++; state="異常"; break;
                case "Unknown": unknown++; state="未知"; break;
                default: return Invalid();
            }
            lines.Add($"磁碟 {device} · {state}"+(string.IsNullOrWhiteSpace(name) ? "" : $"（{name}）"));
        }
        if(warning!=0 || unhealthy!=0)
            lines.Add("請先備份警告或異常磁碟的重要資料，再用原廠工具檢查。僅憑 Windows 回報的健康狀態無法判定故障原因。");
        if(unknown!=0) lines.Add("部分磁碟的健康狀態未知，請在 Windows 中核對。");
        // The lab receipt contains aggregate counts only, even when the display lists devices.
        string evidence=FormattableString.Invariant($"disk-health:{count}:{healthy}:{warning}:{unhealthy}:{unknown}");
        return new(id,unknown!=0 ? "Unknown" : "Completed",0,string.Join(Environment.NewLine,lines),evidence);
    }

    internal static MaintenanceResult Parse(string id,string receipt)
    {
        if(id==DeliveryCache.Id) return DeliveryCache.Parse(receipt);
        var parts=receipt.Split(':');
        if(id=="disk-health" && parts[0]=="disk-list") return DiskList(parts);
        if(id=="delivery")
        {
            MaintenanceResult Unknown()=>new(id,"Unknown",0,"無法完整讀取傳遞最佳化狀態，請在 Windows 儲存空間檢查。");
            if(parts.Length!=3 || parts[0]!=id || !int.TryParse(parts[1],out int total) || total is <0 or >16384)
                return Unknown();
            string[] records=parts[2].Length==0 ? [] : parts[2].Split('|');
            if(records.Length!=total) return Unknown();
            int eligible=0;
            long amount=0;
            foreach(var record in records)
            {
                var fields=record.Split(',');
                if(fields.Length!=3 || fields[1] is not ("0" or "1") ||
                    !uint.TryParse(fields[0],System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out var status) ||
                    !long.TryParse(fields[2],System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out var size))
                    return Unknown();
                if(status is not (1 or 2) || fields[1]!="0" || size==0) continue;
                if(size>long.MaxValue-amount) return Unknown();
                eligible++;
                amount+=size;
            }
            return new(id,"Completed",0,$"已完成且未釘選 {eligible:N0} 筆，共 {Units.Format(amount)}。其餘 {total-eligible:N0} 筆不計入。僅供參考，沒有清理。",
                $"delivery:{eligible}:{amount}:{total-eligible}");
        }
        var values=new List<int>();
        foreach (var field in parts.Skip(1))
        {
            if (!int.TryParse(field,System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out var n)) break;
            values.Add(n);
        }
        string? detail=receipt switch
        {
            "dism:Healthy" when id=="dism"=>"Windows 未標記映像損毀。",
            "dism:Repairable" when id=="dism"=>"映像可修復。請另行安排修復，本次未修復。",
            "dism:NonRepairable" when id=="dism"=>"系統映像無法直接修復，請先備份。",
            _=>null
        };
        if (parts[0]==id && parts.Length==values.Count+1)
        {
            detail=id switch
            {
                "dns" when values.Count==2=>$"DNS 已刷新。快取 {values[0]} → {values[1]} 筆，期間可能已自動重建。",
                "windows-update" when values.Count==2 && values[0]>=values[1]=>$"本機目錄有 {values[0]} 筆未安裝，其中重要或重大 {values[1]} 筆。",
                "disk-health" when values.Count==5 && values[0]>0 && values[0]==values.Skip(1).Sum(n=>(long)n)=>
                    $"磁碟共 {values[0]} 顆，健康 {values[1]}、警告 {values[2]}、異常 {values[3]}、未知 {values[4]}。"+
                    (values[0]!=values[1] ? "請核對狀態並備份。" : ""),
                _=>null
            };
        }
        if (id=="optimize" || id.StartsWith("retrim-",StringComparison.Ordinal))
        {
            if (receipt=="volume:Healthy") detail="工具完成，已回讀同一磁碟區的健康狀態。";
            if (parts is ["blocked",var cause]) return new(id,"Blocked",0,cause switch
            {
                "health"=>"無法確認磁碟與磁碟區均健康，未執行。",
                "power"=>"無法確認所有電池都在外接電源下，未執行。",
                "media"=>"無法確認為 NTFS 或 ReFS 的 SSD，未執行。",
                _=>"無法確認同一個固定磁碟，未執行。"
            },receipt);
        }
        if (detail==null) return new(id,"Unknown",0,"無法辨識完整回執，請核對系統記錄。");
        var state=id=="disk-health" && values[4]!=0 ? "Unknown" : "Completed";
        return new(id,state,0,detail,receipt);
    }
}

internal static partial class MaintenanceService
{
    internal static Task WaitForReceipt(Task exit,Task output,Task errors,CancellationToken token) =>
        Task.WhenAll(exit,output,errors).WaitAsync(token);

    // A maintenance process may still be writing after the user stops waiting.
    // Keep draining its pipes without blocking the caller or closing them early.
    private static async Task<string> Capture(StreamReader reader)
    {
        using (reader) return await reader.ReadToEndAsync().ConfigureAwait(false);
    }

    private static async Task<MaintenanceResult> RunCommandAsync(MaintenanceItem item,CancellationToken token)
    {
        using var process=new Process { StartInfo=MaintenanceCommand.StartInfo(item) };
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(item.Id switch
        {
            "windows-update"=>TimeSpan.FromSeconds(15),
            "sfc" or "optimize"=>TimeSpan.FromHours(2),
            _ when item.NeedsPower=>TimeSpan.FromHours(2),
            _=>TimeSpan.FromMinutes(1)
        });
        using var cbs=item.Id=="sfc" ? OpenLog() : null;
        bool started=false;
        try
        {
            token.ThrowIfCancellationRequested();
            if (!process.Start()) return new(item.Id,"Failed",null,"Windows 未啟動工具。");
            started=true;
            var output=Capture(process.StandardOutput);
            var errors=Capture(process.StandardError);
            await WaitForReceipt(process.WaitForExitAsync(limit.Token),output,errors,limit.Token).ConfigureAwait(false);
            int code=process.ExitCode;
            if (code!=0 || !string.IsNullOrWhiteSpace(errors.Result))
                return new(item.Id,item.Changes ? "Unknown" : "Failed",code,$"系統工具回傳錯誤（代碼 {code}）。請查看 Windows 事件記錄，勿直接重試。");
            if (item.Id=="sfc") return SfcVerdict(cbs);
            if (item.Id=="arp") return new(item.Id,"Completed",code,"netsh 已完成，ARP 對應可由網路活動重新建立。","netsh:0");
            return MaintenanceCommand.Parse(item.Id,output.Result.Trim());
        }
        catch (OperationCanceledException) when (!started && token.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            if (!started) return new(item.Id,"Failed",null,$"無法啟動系統工具（{ex.GetType().Name}）。");
            if (!item.Changes)
            {
                try
                {
                    if (!process.HasExited) process.Kill();
                    if (process.WaitForExit(2000) && token.IsCancellationRequested)
                        return new(item.Id,"Cancelled",null,"已停止診斷。");
                }
                catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException)
                {
                    return new(item.Id,"Unknown",null,"無法核對診斷程序，請查看工作管理員。");
                }
            }
            var reason=token.IsCancellationRequested ? "已停止等待" : limit.IsCancellationRequested ? "等待逾時" : $"無法讀取結果（{ex.GetType().Name}）";
            return new(item.Id,"Unknown",null,$"{reason}。程序 {process.Id} 可能仍在執行，請核對工作管理員與 Windows 記錄，勿重送。");
        }
    }
    private static FileStream? OpenLog()
    {
        try
        {
            var path=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),@"Logs\CBS\CBS.log");
            var file=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
            file.Seek(0,SeekOrigin.End);
            return file;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private static MaintenanceResult SfcVerdict(Stream? log)
    {
        if (log!=null && log.Length>log.Position)
        {
            using var reader=new StreamReader(log,Encoding.UTF8);
            bool complete=false,repair=false,batch=false;
            while (reader.ReadLine() is {} line)
            {
                if (!line.Contains("[SR]")) continue;
                if (line.Contains("Cannot repair member file") || line.Contains("Could not reproject corrupted file"))
                    return new("sfc","Failed",0,"有無法修復的檔案，請核對 CBS.log。","sfc:unrepaired");
                var match=Regex.Match(line,@"\[SR\] Repairing (\d+) components");
                if (match.Success) { batch=true; repair|=match.Groups[1].Value!="0"; complete=false; }
                if (line.Contains("[SR] Repair complete")) complete=true;
            }
            if (batch && complete) return new("sfc","Completed",0,
                repair ? "CBS 記錄顯示已修復檔案。" : "CBS 記錄顯示無需修復。",repair ? "sfc:repaired" : "sfc:clear");
        }
        return new("sfc","Unknown",0,"缺少本次完整 CBS 記錄，請查看 Windows\\Logs\\CBS\\CBS.log。");
    }
}
