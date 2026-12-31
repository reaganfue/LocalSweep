using LocalSweep;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

internal static class MaintenanceChecks
{
    internal static void Run(Action<string,bool> check)
    {
        var assembly = typeof(Viewport).Assembly;
        const BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic;
        var preview = assembly.GetType("LocalSweep.MaintenanceService")?.GetMethod("Preview",flags)?.Invoke(null,null);
        var ids = JsonSerializer.Serialize(preview);
        check("O16 預覽涵蓋診斷及可選擇的維護", new[] { "disk-health","dns","arp","startup","windows-update","sfc","dism","optimize" }
            .All(id=>ids.Contains('"' + id + '"')));
        check("O16 有可傳入唯讀模式的維護視窗", assembly.GetType("LocalSweep.MaintenanceWindow")?.GetConstructor([typeof(bool)]) != null);
        check("O16 由外層選存維護結果", typeof(MaintenanceWindow).GetProperty("CompletedResults",BindingFlags.Instance|BindingFlags.NonPublic)?.PropertyType==typeof(IReadOnlyList<MaintenanceResult>));
        var snapshot = assembly.GetType("LocalSweep.StatusSampler")?.GetMethod("SnapshotAsync",flags);
        var task = snapshot?.Invoke(null,[CancellationToken.None]) as Task;
        task?.GetAwaiter().GetResult();
        var data = JsonSerializer.Serialize(task?.GetType().GetProperty("Result")?.GetValue(task));
        check("S17 即時快照含健康與各類資料",new[] { "CpuPercent","TotalMemoryBytes","Drives","ReadBytesPerSecond","Power","Network","Processes","HealthScore" }
            .All(field=>data.Contains('"' + field + '"')));
        check("S17 有獨立即時視窗",assembly.GetType("LocalSweep.StatusWindow")?.GetConstructor([]) != null);
        VerifyMaintenance(check,(MaintenancePreview)preview!);
        VerifyStatus(check,((Task<StatusSnapshot>)task!).GetAwaiter().GetResult());
    }

    private static void VerifyMaintenance(Action<string,bool> check,MaintenancePreview preview)
    {
        var items=preview.Items;
        check("O16 distinct operation IDs and impact text",items.Select(x=>x.Id).Distinct().Count()==items.Count &&
            items.All(x=>x.Impact.Length>0 && x.Operation.Length>0));
        check("O16 read-only block includes all modifying operations",items.Where(x=>x.Changes)
            .All(x=>MaintenanceService.Restriction(x,false,true,true)!=null));
        var disk=items.Single(x=>x.Id=="optimize") with { Blocked=null,Volume="test" };
        check("O16 admin AC and volume identity all required",
            MaintenanceService.Restriction(disk,true,true,true)==null &&
            MaintenanceService.Restriction(disk,true,true,null)!=null &&
            MaintenanceService.Restriction(disk,true,true,false)!=null &&
            MaintenanceService.Restriction(disk,true,false,true)!=null &&
            MaintenanceService.Restriction(disk with {Volume=null},true,true,true)!=null);
        var extra=disk with { Id="retrim-Q" };
        foreach (var op in items.Where(x=>x.Id!="startup" && !x.NeedsPower).Append(disk).Append(extra))
        {
            var start=MaintenanceCommand.StartInfo(op);
            bool fixedArgs=op.Id switch
            {
                "sfc"=>Path.GetFileName(start.FileName)=="sfc.exe" && start.ArgumentList is ["/scannow"],
                "arp"=>Path.GetFileName(start.FileName)=="netsh.exe" && start.ArgumentList is ["interface","ip","delete","arpcache"],
                _=>Path.GetFileName(start.FileName)=="powershell.exe" &&
                    start.ArgumentList is ["-NoLogo","-NoProfile","-NonInteractive","-Command",_] &&
                    !start.ArgumentList[^1].Contains("RestoreHealth")
            };
            check("O16 fixed system command "+op.Id,!start.UseShellExecute && fixedArgs &&
                start.FileName.StartsWith(Environment.SystemDirectory+@"\",StringComparison.OrdinalIgnoreCase));
        }
        var trim=MaintenanceCommand.StartInfo(extra);
        check("O16 extra drive uses identity and SSD-only guards",trim.Environment["LS_DRIVE"]=="Q" &&
            trim.Environment["LS_TRIM"]=="yes" && trim.ArgumentList[^1].Contains("MediaType -ne 'SSD'") &&
            trim.ArgumentList[^1].Contains("-ReTrim"));
        bool rejected=false;
        try { MaintenanceCommand.StartInfo(disk with {Id="retrim-C;exit"}); }
        catch (InvalidOperationException) { rejected=true; }
        check("O16 untrusted command ID rejected",rejected);
        check("O16 process launcher cannot bypass service guard",
            !typeof(MaintenanceCommand).GetMethods(BindingFlags.Static|BindingFlags.NonPublic)
                .Any(m=>m.IsAssembly && m.ReturnType==typeof(Task<MaintenanceResult>)));
        check("O16 results for unfamiliar disk states are not marked healthy",
            MaintenanceCommand.Parse("disk-health","disk-health:1:0:0:0:1").State=="Unknown");
        check("O16 no confirmation and cancellation precede execution",
            MaintenanceService.RunAsync("disk-health",false,false,default).GetAwaiter().GetResult().State=="Blocked" &&
            MaintenanceService.RunAsync("disk-health",false,true,new CancellationToken(true)).GetAwaiter().GetResult().State=="Cancelled");
        using var timeout=new CancellationTokenSource();
        var stalled=new TaskCompletionSource();
        var pending=MaintenanceService.WaitForReceipt(Task.CompletedTask,stalled.Task,Task.CompletedTask,timeout.Token);
        timeout.Cancel();
        check("O16 timeout stops waiting even for uncooperative output",pending.IsCanceled);
        stalled.SetResult();
        check("O16 DNS readback can repopulate",MaintenanceCommand.Parse("dns","dns:2:4") is {State:"Completed",Evidence:"dns:2:4"});
        check("O16 reject inconsistent counts and empty responses",
            MaintenanceCommand.Parse("disk-health","disk-health:2:2:1:0:0").State=="Unknown" &&
            MaintenanceCommand.Parse("disk-health","disk-health:0:0:0:0:0").State=="Unknown" &&
            MaintenanceCommand.Parse("windows-update","windows-update:1:2").State=="Unknown" &&
            MaintenanceCommand.Parse("dism","dism:unknown").State=="Unknown" &&
            MaintenanceCommand.Parse("dns","").State=="Unknown");
        check("O16 distinguish disk warning and media refusal",
            MaintenanceCommand.Parse("disk-health","disk-health:2:1:1:0:0").Detail.Contains("警告 1") &&
            MaintenanceCommand.Parse("retrim-Q","blocked:media").State=="Blocked");
    }

    private static void VerifyStatus(Action<string,bool> check,StatusSnapshot snapshot)
    {
        check("S17 health normal and high load",StatusSampler.Score(20,50,30,0,0)==100 &&
            StatusSampler.Score(100,100,100,160*1048576,15*86400)==12);
        check("S17 missing counter never yields full marks",StatusSampler.Score(null,0,0,0,0)==null &&
            StatusSampler.Score(10,10,10,null,1)==null && StatusSampler.Score(10,10,double.NaN,0,0)==null);
        check("S17 rates preserve missing and reset values",StatusSampler.Rate(9,11,.5)==4 &&
            StatusSampler.Rate(100,1,1)==null && StatusSampler.Rate(null,1,1)==null && StatusSampler.Rate(1,1,0)==null);
        check("S17 real host snapshot bounds and unavailable warnings",
            snapshot.TotalMemoryBytes>0 && snapshot.MemoryPercent is >=0 and <=100 &&
            snapshot.CpuPercent is >=0 and <=100 && snapshot.Drives.Any(x=>x.System && x.TotalBytes>0) &&
            snapshot.Processes.Count>0 && snapshot.ProcessCount>=snapshot.Processes.Count &&
            (snapshot.ReadBytesPerSecond>=0 && snapshot.WriteBytesPerSecond>=0 || snapshot.Warnings.Any(w=>w.Contains("磁碟活動"))));
        check("S17 pre-cancelled snapshot",StatusSampler.SnapshotAsync(new CancellationToken(true)).IsCanceled);
    }

    internal static async Task RunWindows(Action<string,bool> check,Action<string,Window> save)
    {
        await StatusSettingsChecks.Run(check,save);
        var data=MaintenanceService.WindowPreview() with {Administrator=false,ExternalPower=true};
        await ParityMaintenanceChecks.Windows(data,check,save);
        await CheckChannel(data,check);
        var callsToUac=new List<string>();
        var outcome=new TaskCompletionSource<MaintenanceResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var general=new MaintenanceWindow(true,()=>data,(item,allowed,token)=>
        {
            callsToUac.Add(item.Id);
            return outcome.Task;
        });
        try
        {
            using var timer=new CancellationTokenSource(TimeSpan.FromSeconds(10));
            general.Show();
            while (general.Tasks.Items.Count==0) await Task.Delay(20,timer.Token);
            var dns=data.Items.Single(i=>i.Id=="dns");
            var disk=data.Items.Single(i=>i.Id=="optimize") with {Blocked=null,Volume=null};
            general.Tasks.SelectedItem=dns;
            check("UX admin: standard user can request this DNS task without restarting",
                general.Execute.IsEnabled && general.State.Text.Contains("管理員"));
            general.UpdateLayout();
            check("UX admin: visible shield and explicit action",
                general.Shield.IsVisible && general.ActionLabel.Text.Contains("管理員"));
            save("oneTask",general);
            general.Execute.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            general.Execute.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            check("UX admin: one request despite repeated input",callsToUac is ["dns"] && !general.Tasks.IsEnabled);
            outcome.SetResult(new("dns","Cancelled",null,"已取消授權，沒有執行。"));
            while (!general.Tasks.IsEnabled) await Task.Delay(10,timer.Token);
            check("UX admin: refusal stays on selection without retry",
                general.CompletedResults is [{State:"Cancelled"}] && ReferenceEquals(general.Tasks.SelectedItem,dns) &&
                general.Execute.IsEnabled && general.History.Text.Contains("取消授權") && callsToUac.Count==1);
            general.Tasks.SelectedItem=data.Items.Single(i=>i.Id=="dism");
            check("UX admin: advanced diagnostic offers only the selected elevation",
                general.Execute.IsEnabled && general.ActionLabel.Text.Contains("診斷") &&
                MaintenanceService.WindowRestriction((MaintenanceItem)general.Tasks.SelectedItem,false,data)!=null);
            var trim=disk with { Id="retrim-Q",Volume=@"\\?\Volume"+Guid.NewGuid().ToString("B")+@"\" };
            general.Tasks.ItemsSource=new[]{dns,disk,trim};
            general.Tasks.SelectedItem=trim;
            check("UX admin: elevation must retain power and disk requirements",
                general.Execute.IsEnabled && general.State.Text.Contains("外接電源") && general.State.Text.Contains("健康磁碟"));
            general.Tasks.SelectedItem=disk;
            check("UX admin: volume failure remains explicit and cannot trigger UAC",
                !general.Execute.IsEnabled && general.Restriction.Text.Contains("磁碟身分"));
        }
        finally { general.Close(); }
        using var source=new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var maintenance=new MaintenanceWindow(false) {Width=590,Height=445};
        try
        {
            maintenance.Show();
            var list=(ListBox)maintenance.FindName("Tasks");
            while (list.Items.Count==0) await Task.Delay(20,source.Token);
            list.SelectedItem=list.Items.Cast<MaintenanceItem>().Single(x=>x.Id=="dns");
            maintenance.UpdateLayout();
            check("O16 read-only mode disables DNS with explanation",
                !((Button)maintenance.FindName("Execute")).IsEnabled &&
                ((TextBlock)maintenance.FindName("Restriction")).Text.Contains("唯讀"));
            save("maintenance16",maintenance);
            list.SelectedItem=list.Items.Cast<MaintenanceItem>().Single(x=>x.Id=="delivery");
            maintenance.UpdateLayout();
            check("O16 read-only inventory hides the separate Settings handoff",
                maintenance.Execute.IsEnabled && !maintenance.Storage.IsVisible);
        }
        finally { maintenance.Close(); }

        var snapshot=await StatusSampler.SnapshotAsync(source.Token);
        var pending=new TaskCompletionSource<StatusSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls=new List<CancellationToken>();
        var status=new StatusWindow(token=>
        {
            calls.Add(token);
            return calls.Count==1 ? pending.Task : Task.FromResult(snapshot);
        }) {Width=590,Height=445};
        try
        {
            status.Show();
            while (calls.Count==0) await Task.Delay(20,source.Token);
            var pause=(Button)status.FindName("Pause");
            pause.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            check("S17 pause cancels sampling",calls[0].IsCancellationRequested);
            pause.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            pending.SetResult(snapshot with { Platform="STALE" });
            await status.Dispatcher.InvokeAsync(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            status.UpdateLayout();
            check("S17 late response discarded after resume",calls.Count>=2 &&
                ((TextBlock)status.FindName("SystemInfo")).Text.Contains(snapshot.Platform));
            save("status17",status);
        }
        finally { status.Close(); }
        check("S17 close stops active generation",calls.All(t=>t.IsCancellationRequested));
    }

    private static async Task CheckChannel(MaintenancePreview data,Action<string,bool> check)
    {
        var ticket=Guid.NewGuid();
        var disk=data.Items.Single(i=>i.Id=="optimize") with {Blocked=null,Volume=@"\\?\Volume"+Guid.NewGuid().ToString("B")+@"\"};
        var dns=data.Items.Single(i=>i.Id=="dns");
        var info=MaintenanceElevation.LaunchInfo(Path.Combine(AppContext.BaseDirectory,"LocalSweep.exe"),disk,ticket);
        var args=info.ArgumentList.ToArray();
        var request=MaintenanceElevation.Parse(args)!;
        check("UX admin: fixed self launch with one volume",info.UseShellExecute && info.Verb=="runas" &&
            info.WorkingDirectory==Environment.SystemDirectory && args.Length==5 && request.Volume==disk.Volume &&
            request.Id==disk.Id && request.Parent==Environment.ProcessId && request.Ticket==ticket);
        check("UX admin: invalid arguments rejected",MaintenanceElevation.Parse([..args,"extra"])==null &&
            new[]{"dns","startup","retrim-D;exit","retrim-d","unknown"}.All(id=>
                MaintenanceElevation.Parse([args[0],id,..args.Skip(2)])==null) &&
            !MaintenanceElevation.Supports(disk with { Volume="not a volume" }));
        var elevated=data with {Administrator=true,Items=[disk]};
        check("UX admin: child matches fresh rights, drive and power",MaintenanceElevation.Match(request,elevated)==disk &&
            MaintenanceElevation.Match(request,elevated with {Administrator=false})==null &&
            MaintenanceElevation.Match(request,elevated with {ExternalPower=false})==null &&
            MaintenanceElevation.Match(request with {Volume=null},elevated)==null &&
            MaintenanceElevation.Match(request,elevated with {Items=[disk with {Blocked="blocked"}]})==null);
        check("UX admin: read-only call never starts elevation",
            (await MaintenanceService.RunElevatedAsync(dns,false,default)).State=="Blocked");

        async Task<string> Exchange(bool accept,MaintenanceResult? result,bool wrongPeer=false)
        {
            using var timer=new CancellationTokenSource(TimeSpan.FromSeconds(4));
            using var host=MaintenanceElevation.Open(ticket);
            using var peer=MaintenanceElevation.Client(ticket);
            await Task.WhenAll(host.WaitForConnectionAsync(timer.Token),peer.ConnectAsync(timer.Token));
            var receipt=MaintenanceElevation.ReceiveAsync(host,wrongPeer ? -1 : Environment.ProcessId,"dns",timer.Token);
            if (!wrongPeer)
            {
                await peer.WriteAsync(new byte[]{accept ? (byte)1 : (byte)0},timer.Token);
                if (accept)
                {
                    var permit=new byte[1];
                    await peer.ReadExactlyAsync(permit,timer.Token);
                    if (permit[0]!=1) throw new InvalidDataException("Unexpected permit");
                }
                if (result!=null) await MaintenanceElevation.RespondAsync(peer,result,timer.Token);
                else peer.Close();
            }
            return (await receipt).State;
        }
        var success=MaintenanceCommand.Parse("dns","dns:4:0");
        using (var timer=new CancellationTokenSource(TimeSpan.FromSeconds(4)))
        using (var host=MaintenanceElevation.Open(ticket))
        using (var peer=MaintenanceElevation.Client(ticket))
        {
            await Task.WhenAll(host.WaitForConnectionAsync(timer.Token),peer.ConnectAsync(timer.Token));
            bool opened=false;
            Action<Window> onShown=dialog=>{ opened=dialog.IsVisible; host.Close(); };
            check("UX admin: closing the parent connection must dismiss the elevated prompt",
                !MaintenanceElevation.Ask(dns,peer,timer.Token,onShown) && opened && !timer.IsCancellationRequested);
        }
        check("UX admin: local pipe checks peer, consent and result",
            await Exchange(true,success)=="Completed" && await Exchange(false,success)=="Blocked" &&
            await Exchange(false,new("dns","Cancelled",null,"取消"))=="Cancelled" &&
            await Exchange(false,null,true)=="Blocked");
        check("UX admin: disconnected or inconsistent receipts never imply success",
            await Exchange(true,null)=="Unknown" && await Exchange(true,success with {Id="arp"})=="Unknown" &&
            await Exchange(true,success with {Evidence=""})=="Unknown");
    }
}
