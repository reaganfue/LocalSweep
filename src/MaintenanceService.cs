using Microsoft.Win32;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;

namespace LocalSweep;

internal sealed record MaintenancePreview(DateTimeOffset CapturedAt,bool Administrator,bool? ExternalPower,
    long UptimeSeconds,long? TotalMemoryBytes,long? AvailableMemoryBytes,IReadOnlyList<StatusDrive> Drives,
    string[] Warnings,IReadOnlyList<MaintenanceItem> Items);

internal sealed record MaintenanceItem(string Id,string Name,string Impact,string Operation,
    bool Changes,bool Admin,bool NeedsPower=false,string? Volume=null,string? Blocked=null)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public bool CanBatch => MaintenanceBatch.Allows(Id);
    public string Section => OwnerCache.IsOwner(Id) ? "進階快取 · 僅能單項執行" :
        Changes ? "變更系統" : Admin ? "進階診斷" : "一般診斷";
    public string Requirements => string.Join(" · ",new[] { Changes ? "變更系統" : "診斷",Admin ? "需系統管理員" : "一般權限",
        NeedsPower ? "需外接電源及健康磁碟" : null }.Where(s=>s!=null));
}

internal sealed record MaintenanceResult(string Id,string State,int? ExitCode,string Detail,string? Evidence=null);

internal static partial class MaintenanceService
{
    private static int busy;
    private static volatile bool unresolved;

    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]
    private static extern bool GetVolumeNameForVolumeMountPoint(string root,StringBuilder volume,uint length);

    private static string? Identity(string root)
    {
        var name=new StringBuilder(80);
        return GetVolumeNameForVolumeMountPoint(root,name,(uint)name.Capacity) ? name.ToString() : null;
    }

    private static bool Admin()
    {
        using var identity=WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    internal static MaintenancePreview Preview() => Report(WindowPreview());

    // Derive CLI restrictions from the same raw sample. The window may still request elevation per item.
    internal static MaintenancePreview Report(MaintenancePreview data) => data with
    {
        Items=data.Items.Select(item=>item with
        {
            Blocked=Restriction(item,true,data.Administrator,data.ExternalPower)
        }).ToArray()
    };

    internal static MaintenancePreview WindowPreview()
    {
        var warnings=new HashSet<string>();
        var drives=StatusSampler.Drives(warnings,CancellationToken.None);
        var memory=StatusCounters.Memory();
        bool admin=Admin();
        bool? power=StatusCounters.Power().Online;
        var items=new List<MaintenanceItem>
        {
            new("disk-health","磁碟健康","檢查所有實體磁碟。若有警告或異常，請先備份。","Get-PhysicalDisk",false,false),
            new("startup","啟動項目","統計本機與使用者 Run 登錄及個人啟動資料夾。可能含停用項目，不讀取或啟動指令。","Run 與 Startup 計數",false,false),
            new("windows-update","Windows Update","只查本機更新目錄，資料可能過時。不連線下載或安裝。","Microsoft.Update.Session · Offline",false,false),
            new("delivery","傳遞最佳化快取","盤點已下載或正在分享、未釘選的快取，不會移除檔案。若要清除已完成項目，請選「進階快取」。","MSFT_DeliveryOptimizationFile · 本機盤點",false,false),
            new("dism","DISM 映像健康","只檢查映像損毀標記。若可修復，請先備份並另行安排修復。","Repair-WindowsImage -Online -CheckHealth",false,true),
            new("dns","重新整理 DNS","清空本機名稱解析快取。下次查詢可能較慢，使用中的程式可能立即重建快取。","Clear-DnsClientCache",true,true),
            new("arp","清除 ARP 快取","清除 IPv4 位址對應，可能短暫影響連線。遠端操作請先確認有替代連線。","netsh interface ip delete arpcache",true,true)
        };
        var primary=drives.FirstOrDefault(d=>d.System);
        string system=Path.GetPathRoot(Environment.SystemDirectory)!;
        items.Add(new("optimize",$"最佳化系統磁碟 {system}","Windows 依媒體選擇最佳化方式，期間磁碟活動會增加。健康或電源不明時略過。",
            $"Optimize-Volume {system[0]}",true,true,true,primary==null ? null : Identity(system)));
        foreach (var drive in drives.Where(d=>!d.System && d.Root.Length==3 && d.Root[0] is >= 'A' and <= 'Z'))
        {
            var letter=drive.Root[0];
            items.Add(new($"retrim-{letter}",$"重新 TRIM · {drive.Root}",
                "執行前檢查分割區、磁碟及媒體。只處理健康的固定 NTFS / ReFS SSD，不對其他磁碟重組。",
                $"Optimize-Volume {letter} -ReTrim",true,true,true,Identity(drive.Root),
                drive.Format is "NTFS" or "ReFS" ? null : "無法確認為 NTFS 或 ReFS。"));
        }
        items.Add(new("sfc","SFC 系統檔案檢查","掃描並自動修復受保護的 Windows 檔案，可能耗時數十分鐘。請先儲存工作，完成後查看 CBS 記錄。",
            "sfc.exe /scannow",true,true));
        return new(DateTimeOffset.Now,admin,power,Environment.TickCount64/1000,memory.Total,memory.Available,
            drives,warnings.ToArray(),items.ToArray());
    }

    internal static string? WindowRestriction(MaintenanceItem item,bool allowChanges,MaintenancePreview data)
    {
        if (Restriction(item,allowChanges,true,data.ExternalPower) is {} reason) return reason;
        if (!item.Admin || data.Administrator) return null;
        if (!allowChanges) return "唯讀模式無法要求系統管理員權限。";
        return MaintenanceElevation.Supports(item) ? null : "無法確認這個項目或磁碟身分，請重新整理。";
    }

    internal static async Task<MaintenanceResult> RunElevatedAsync(MaintenanceItem item,bool allowChanges,
        CancellationToken token)
    {
        if (!allowChanges || !MaintenanceElevation.Supports(item))
            return new(item.Id,"Blocked",null,"這個項目無法要求系統管理員權限。");
        if (Interlocked.CompareExchange(ref busy,1,0)!=0)
            return new(item.Id,"Blocked",null,"尚有執行中的工作。");
        try
        {
            if (Restriction(item,allowChanges,true,StatusCounters.Power().Online) is {} reason)
                return new(item.Id,"Blocked",null,reason);
            var result=await MaintenanceElevation.RequestAsync(item,token).ConfigureAwait(false);
            if (item.Changes && result.State=="Unknown") unresolved=true;
            return result;
        }
        finally { Interlocked.Exchange(ref busy,0); }
    }

    internal static string? Restriction(MaintenanceItem item,bool allowChanges,bool admin,bool? power)
    {
        if (item.Changes && !allowChanges) return "目前為唯讀模式，僅可執行診斷。";
        if (item.Blocked!=null) return item.Blocked;
        if (item.Changes && unresolved) return "先前操作結果不明，本次程式已停用後續變更。請先核對 Windows 紀錄。";
        if (item.Admin && !admin) return "請以系統管理員身分啟動後再檢查。";
        if (item.NeedsPower && power!=true) return "未確認外接電源，請接妥後重新整理。";
        if (item.NeedsPower && item.Volume==null) return "無法確認磁碟身分。";
        return null;
    }

    internal static Task<MaintenanceResult> RunAsync(string id,bool allowChanges,bool confirmed,CancellationToken token) =>
        RunSelectedAsync(id,null,allowChanges,confirmed,token);

    internal static async Task<MaintenanceResult> RunSelectedAsync(string id,string? expectedVolume,bool allowChanges,
        bool confirmed,CancellationToken token)
    {
        MaintenanceResult Block(string reason) => new(id,"Blocked",null,reason);
        if (!confirmed) return Block("未確認，沒有執行。");
        if (Interlocked.CompareExchange(ref busy,1,0)!=0) return Block("尚有執行中的工作。");
        try
        {
            token.ThrowIfCancellationRequested();
            var now=await Task.Run(Preview,token).ConfigureAwait(false);
            var item=now.Items.SingleOrDefault(x=>x.Id==id);
            if (item==null) return Block("不在本次允許的清單內。");
            if (Restriction(item,allowChanges,now.Administrator,now.ExternalPower) is {} reason) return Block(reason);
            if (item.NeedsPower && expectedVolume!=item.Volume) return Block("磁碟身分未確認或已改變，請重新整理。");
            token.ThrowIfCancellationRequested();
            if (id=="startup") return Startup(token);
            var result=await RunCommandAsync(item,token).ConfigureAwait(false);
            if (item.Changes && result.State=="Unknown") unresolved=true;
            return result;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return new(id,"Cancelled",null,"已取消，沒有送出變更。");
        }
        catch (Exception ex)
        {
            return Block($"無法完成前置檢查（{ex.GetType().Name}），未送出操作。");
        }
        finally { Interlocked.Exchange(ref busy,0); }
    }

    private static MaintenanceResult Startup(CancellationToken token)
    {
        int count=0;
        foreach (var (hive,view) in new[] {
            (RegistryHive.CurrentUser,RegistryView.Default),
            (RegistryHive.LocalMachine,RegistryView.Registry64),
            (RegistryHive.LocalMachine,RegistryView.Registry32) })
        {
            token.ThrowIfCancellationRequested();
            using var key=RegistryKey.OpenBaseKey(hive,view);
            using var run=key.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Run",false);
            count+=run?.ValueCount ?? 0;
        }
        var folder=Environment.GetFolderPath(Environment.SpecialFolder.Startup,Environment.SpecialFolderOption.DoNotVerify);
        if (string.IsNullOrEmpty(folder) || new Uri(folder).IsUnc)
            return new("startup","Unknown",null,"無法確認本機啟動資料夾。");
        int files;
        try { files=Directory.EnumerateFiles(folder).Count(); }
        catch (DirectoryNotFoundException) { files=0; }
        token.ThrowIfCancellationRequested();
        return new("startup","Completed",0,$"Run 登錄 {count} 項，個人啟動資料夾 {files} 個檔案。包含可能已停用的項目。",$"startup:{count}:{files}");
    }
}
