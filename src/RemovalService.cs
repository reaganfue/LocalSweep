using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace LocalSweep;

internal sealed record RemovalResidue(string Path,string Name,Func<bool> StillValid);

// Only public properties are listed by the CLI. Raw registration values, captured
// file identities and dispatch arguments belong to this process and this scan.
internal sealed record RemovalItem(string Name,string Id,string Source,string Version,
    string Publisher,string Path,long? SizeBytes,string Type,string Restriction="")
{
    internal AppEntry? Registration { get; init; }
    internal string Command { get; init; }="";
    internal string QuietCommand { get; init; }="";
    internal string Icon { get; init; }="";
    internal bool UnclearLocation { get; init; }
    internal string OwnerParent { get; init; }="";
    internal bool Hidden { get; init; }
    internal RemovalExecutable? Uninstaller { get; init; }
    internal string Family { get; init; }="";
    internal bool Measured {get;init;}
    public string SizeSource=>Measured ? "Measured" : SizeBytes is >0 ? "Estimated" : "Unknown";
    public string SizeNote {get;init;}="";
    public string Size => SizeBytes is long n ? Units.Format(n) : "未知";
    public bool CanSelect => Restriction.Length==0;
    internal string Key => Type switch
    {
        "MSI" when Registration!=null=>Registration.Key,
        "Steam" when RemovalSteam.Id(Registration?.Key) is uint id=>"Steam:"+id,
        _=>Id
    };
    public string Method => !CanSelect ? "Windows 設定" : Type switch
    {
        "MSI"=>"Windows Installer · "+Registration?.Key,
        "Steam" when Uninstaller!=null=>$"交由 Steam 確認 · {Uninstaller.File.Path} {Uninstaller.Switch}（不處理遊戲資料夾）",
        "AppX"=>"從本帳戶移除套件 · "+Id,
        _=>Uninstaller==null ? "Windows 設定" : Uninstaller.File.Path+" "+Uninstaller.Switch
    };
    internal string Detail => $"{Name}　{Version}　{Publisher}\n{Source}　{Id}\n"+
        (Path.Length==0 ? "" : Path+"\n")+(CanSelect ? Method : Restriction);
}

internal sealed class RemovalCatalog
{
    [System.Text.Json.Serialization.JsonIgnore]
    public RemovalItem[] Items { get; }
    [System.Text.Json.Serialization.JsonPropertyName("Items")]
    public RemovalItem[] ReportItems => display==null ? Items : Search("",0).Select(Display).ToArray();
    private readonly Dictionary<RemovalItem,RemovalItem>? display;
    internal string? SizeScope {get;}
    internal RemovalItem Display(RemovalItem item)=>display?.GetValueOrDefault(item) ?? item;
    internal RemovalCatalog(RemovalCatalog source,Dictionary<RemovalItem,RemovalItem> display,string? scope)
    {
        Items=source.Items;
        All=source.All;
        Errors=source.Errors;
        AppxError=source.AppxError;
        sharedSteamIds=source.sharedSteamIds;
        this.display=display;
        SizeScope=scope;
    }
    public int Errors { get; }
    public string? AppxError { get; }
    internal RemovalItem[] All { get; }
    private readonly HashSet<uint> sharedSteamIds=[];
    internal RemovalCatalog(RemovalItem[] records,int errors=0,string? appxError=null)
    {
        All=records;
        Errors=errors;
        AppxError=appxError;
        // A large game library should parse each registration only once.
        if (records.Any(item=>item.Type=="Steam" && item.CanSelect))
        {
            var seen=new HashSet<uint>();
            foreach (var row in records)
                foreach (uint id in RemovalSteam.Claims(row).Distinct())
                    if (!seen.Add(id)) sharedSteamIds.Add(id);
        }
        Items=records.Where(item=>!item.Hidden).Select(item=>item.CanSelect ?
            item with {Restriction=Restriction(item)} : item).OrderByDescending(item=>item.SizeBytes)
            .ThenBy(item=>item.Name,StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    private static bool Equal(string a,string b) => string.Equals(a,b,StringComparison.OrdinalIgnoreCase);
    // Compare accepted command forms using the same grammar as the interactive
    // uninstaller. A quiet registration can veto a match, never supply a launch target.
    private static bool SameCommand(RemovalItem item,string candidate)
    {
        if (item.Command.Length==0 || candidate.Length==0) return false;
        if (Equal(item.Command,candidate)) return true;
        if (item.Path.Length==0 || !candidate.Contains(item.Path,StringComparison.OrdinalIgnoreCase)) return false;
        return RemovalExecutable.Parse(item.Command,item.Path) is { } expected &&
            RemovalExecutable.Parse(candidate,item.Path) is { } claimed &&
            Equal(expected.File,claimed.File) && Equal(expected.Switch,claimed.Switch);
    }

    private static bool Conflicts(RemovalItem item,RemovalItem other)
    {
        if (Equal(item.Id,other.Id)) return true;
        if (item.Type=="AppX") return item.Family.Length>0 && Equal(item.Family,other.Family);
        if (item.Type=="MSI" && Guid.TryParse(item.Registration?.Key,out var code))
            return Guid.TryParse(other.Registration?.Key,out var otherCode) && code==otherCode;
        return item.Type=="EXE" && other.Registration!=null &&
            (SameCommand(item,other.Command) || SameCommand(item,other.QuietCommand) ||
             item.Path.Length>0 && Equal(item.Path,other.Path));
    }

    private string Restriction(RemovalItem item)
    {
        if (item.Type=="AppX" ? AppxError!=null : Errors!=0) return "安裝清單讀取不完整";
        if (item.Type=="Steam" && RemovalSteam.Id(item.Registration?.Key) is uint id && sharedSteamIds.Contains(id))
            return "有重複的 Steam AppID，請到 Steam 核對";
        if (All.Count(other=>Conflicts(item,other))!=1) return "有重複或共用登錄";
        return "";
    }

    internal bool Current(RemovalItem item) => item.CanSelect && Restriction(item)=="" &&
        Items.Count(x=>x==item)==1;
    internal bool Absent(RemovalItem item) =>
        (item.Type=="AppX" ? AppxError==null : Errors==0) &&
        (item.Type!="Steam" || RemovalSteam.Id(item.Registration?.Key) is uint id &&
            !All.Any(other=>RemovalSteam.Claims(other).Contains(id))) &&
        !All.Any(other=>Conflicts(item,other) || Equal(item.Name,other.Name));

    internal RemovalItem[] Search(string query,int order)
    {
        var words=query.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
        var rows=Items.Where(row=>words.All(word=>new[]{row.Name,row.Publisher,row.Version,row.Id,row.Type}
            .Any(value=>value.Contains(word,StringComparison.OrdinalIgnoreCase))));
        return order switch
        {
            1=>rows.OrderBy(x=>x.Name,StringComparer.CurrentCultureIgnoreCase).ToArray(),
            2=>rows.OrderBy(x=>x.Publisher,StringComparer.CurrentCultureIgnoreCase).ThenBy(x=>x.Name).ToArray(),
            3=>rows.OrderByDescending(x=>x.Registration?.Installed,StringComparer.Ordinal).ToArray(),
            _=>display==null ? rows.ToArray() : rows.OrderByDescending(x=>Display(x).SizeBytes)
                .ThenBy(x=>x.Name,StringComparer.CurrentCultureIgnoreCase).ToArray()
        };
    }
}

internal sealed record RemovalResult(bool Removed,string Message,RemovalResidue? Residue=null);

internal sealed record RemovalFlow(Func<bool,CancellationToken,RemovalCatalog> Read,
    Func<RemovalItem,AppPresence> Product,Func<ProcessStartInfo,CancellationToken,Task<int>> Launch)
{
    internal static readonly System.Collections.Concurrent.ConcurrentDictionary<string,byte> Session=new(StringComparer.OrdinalIgnoreCase);
    internal System.Collections.Concurrent.ConcurrentDictionary<string,byte> Pending { get; init; }=new(StringComparer.OrdinalIgnoreCase);
    internal Action<ProcessStartInfo,CancellationToken>? SendSteam { get; init; }
    internal Func<CancellationToken,RemovalCatalog>? ReadSteam { get; init; }
    internal TimeProvider Clock { get; init; }=TimeProvider.System;
    internal Func<bool?> InstallerBusy { get; init; }=static ()=>false;
    internal Action<string>? InstallerProgress { get; init; }
    internal static RemovalFlow Windows() => new(RemovalWindows.Read,RemovalWindows.Product,RemovalWindows.RunAsync)
        {Pending=Session,SendSteam=RemovalSteam.Send,ReadSteam=RemovalWindows.ReadSteam,InstallerBusy=InstallerGate.WindowsBusy};

    private bool Missing(RemovalCatalog after,RemovalItem item) => after.Absent(item) &&
        (item.Type!="MSI" || Product(item)==AppPresence.Missing);

    internal async Task<RemovalResult> RunAsync(RemovalCatalog original,RemovalItem item,
        bool confirmed,CancellationToken token)
    {
        if (!confirmed || token.IsCancellationRequested) return new(false,"未送出");
        bool sent=false;
        try
        {
            const string alreadySent="先前已送出，請先至 Windows 核對。本次工作階段不重送。";
            if (!original.Current(item)) return new(false,"清單不符或來源不唯一，未送出");
            Guid id=default;
            if (item.Type=="MSI")
            {
                if (item.Registration is not {Hive:RegistryHive.LocalMachine,WindowsInstaller:true} reg ||
                    !Guid.TryParseExact(reg.Key,"B",out id) || id==Guid.Empty)
                    return new(false,"無法確認 MSI 身分，未送出。請使用 Windows 設定。");
                if (Pending.ContainsKey(item.Key)) return new(false,alreadySent);
                var blocked=await InstallerGate.WaitAsync(InstallerBusy,Clock,InstallerProgress,token).ConfigureAwait(false);
                if (blocked!=null) return new(false,blocked);
                token.ThrowIfCancellationRequested();
            }
            var current=Read(item.Type=="AppX" || original.AppxError==null && RemovalFolder.Allowed(item),token);
            if (!current.Current(item)) return new(false,"安裝資訊已變更，未送出。請重新掃描。");
            ProcessStartInfo start;
            if (item.Type=="MSI" && Product(item)==AppPresence.Present)
            {
                start=new(Path.Combine(Environment.SystemDirectory,"msiexec.exe")) {UseShellExecute=false};
                start.ArgumentList.Add("/x");
                start.ArgumentList.Add(id.ToString("B").ToUpperInvariant());
            }
            else if (item is {Type:"Steam",Uninstaller:{ } client} && SendSteam!=null && ReadSteam!=null &&
                RemovalSteam.Parse(item)==(client.File.Path,client.Switch))
            {
                start=new(client.File.Path){UseShellExecute=false,WorkingDirectory=Environment.SystemDirectory};
                start.ArgumentList.Add(client.Switch);
            }
            else if (item is {Type:"EXE",Uninstaller:{ } exe} && RemovalExecutable.Verify(item)==exe)
            {
                start=new(exe.File.Path){UseShellExecute=false,WorkingDirectory=Environment.SystemDirectory};
                if (exe.Switch.Length!=0) start.ArgumentList.Add(exe.Switch);
            }
            else if (item is {Type:"AppX",Registration:null} && RemovalPackages.Valid(item))
                start=RemovalPackages.Remove(item);
            else return new(false,"無法確認解除安裝身分，未送出。請使用 Windows 設定。");

            var folder=RemovalFolder.Capture(original,current,item);
            token.ThrowIfCancellationRequested();
            Task<int>? running=null;
            // Hold the same file through CreateProcess, releasing it before the
            // vendor needs to clean up its own uninstaller.
            using (var file=item.Uninstaller is { } action ? FileIdentity.OpenIndexed(action.File) : null)
            {
                if (file!=null && !item.Uninstaller!.Matches(file))
                    return new(false,"原廠解除程式已變更，未送出");
                if (item.Type=="MSI")
                {
                    bool? busy=InstallerGate.Probe(InstallerBusy);
                    if (busy!=false) return new(false,busy==true ? InstallerGate.Busy : InstallerGate.Unknown);
                }
                token.ThrowIfCancellationRequested();
                if (!Pending.TryAdd(item.Key,0)) return new(false,alreadySent);
                if (token.IsCancellationRequested)
                {
                    Pending.TryRemove(item.Key,out _);
                    return new(false,"已停止，未送出");
                }
                sent=true;
                if (item.Type=="Steam") SendSteam!(start,token);
                else running=Launch(start,token);
            }
            if (item.Type=="Steam")
            {
                var result=await RemovalSteam.WaitAsync(item,ReadSteam!,Clock,token).ConfigureAwait(false);
                if (result.Removed) Pending.TryRemove(item.Key,out _);
                return result;
            }
            int exit=await running!.WaitAsync(TimeSpan.FromMinutes(30),token).ConfigureAwait(false);
            if (item.Type=="MSI" && exit==1618)
                return new(false,"已送出，但 Windows Installer 忙碌（1618）。已停止批次，請至 Windows 核對。本次工作階段不重送。");
            if(exit==1602) Pending.TryRemove(item.Key,out _);
            if (exit!=0) return new(false,exit==1602 ? "已取消解除安裝" :
                $"結束碼 {exit}，未確認完成，請檢查 Windows 設定");
            token.ThrowIfCancellationRequested();
            var after=Read(item.Type=="AppX" || folder!=null,token);
            token.ThrowIfCancellationRequested();
            if (!Missing(after,item)) return new(false,"回讀仍存在或狀態不明，請檢查 Windows 設定");
            Pending.TryRemove(item.Key,out _);
            if (folder==null || !folder.Safe(after,token)) return new(true,"已回讀確認移除，無可交接的殘留");
            bool Check()
            {
                try
                {
                    var latest=Read(true,default);
                    return Missing(latest,item) && folder.Safe(latest,default);
                }
                catch (Exception) { return false; }
            }
            return new(true,"已回讀確認移除，殘留可另行檢視",new(folder.Path,item.Name,Check));
        }
        catch (OperationCanceledException) when (!sent) { return new(false,"已停止，未送出"); }
        catch (Exception ex)
        {
            return new(false,sent ? $"已停止等待或失去回覆（{ex.GetType().Name}），可能仍在執行，請勿重送" :
                $"核對失敗（{ex.GetType().Name}），未送出");
        }
    }
}

internal static class RemovalService
{
    internal static Task<RemovalCatalog> ListAsync(CancellationToken token,Exclusions? excluded=null) =>
        Task.Run(()=>InstallationSizes.Apply(RemovalWindows.Read(true,token),excluded,token),token);

    internal static async Task<bool> RemoveGuestMsiAsync(string code,string version,bool confirmed,
        Func<ProcessStartInfo,Task> run,CancellationToken token)
    {
        if (!confirmed || token.IsCancellationRequested || !Guid.TryParseExact(code,"B",out var id) ||
            id==Guid.Empty || string.IsNullOrWhiteSpace(version)) return false;
        var flow=RemovalFlow.Windows() with {Launch=async (start,ct)=>
        {
            ct.ThrowIfCancellationRequested();
            await run(start).ConfigureAwait(false);
            return 0;
        }};
        try
        {
            var original=flow.Read(false,token);
            var matches=original.Items.Where(item=>item is {Type:"MSI",Name:"LocalSweep",Publisher:"LocalSweep",
                Registration:{View:RegistryView.Registry64,Hive:RegistryHive.LocalMachine} reg} &&
                item.Version==version && reg.Key.Equals(code,StringComparison.OrdinalIgnoreCase)).ToArray();
            return matches is [var selected] &&
                (await flow.RunAsync(original,selected,true,token).ConfigureAwait(false)).Removed;
        }
        catch (OperationCanceledException) { return false; }
    }
}
