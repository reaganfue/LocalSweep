using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using LocalSweep;
using Microsoft.Win32;

internal static class RemovalWindowChecks
{
    private static IEnumerable<T> Children<T>(DependencyObject parent) where T:DependencyObject
    {
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++)
        {
            var child=VisualTreeHelper.GetChild(parent,i);
            if(child is T match) yield return match;
            foreach(var nested in Children<T>(child)) yield return nested;
        }
    }

    private sealed class Clock:TimeProvider
    {
        internal DateTimeOffset Now=DateTimeOffset.Parse("2026-01-01T00:00:00Z");
        internal long Ticks;
        public override DateTimeOffset GetUtcNow()=>Now;
        public override long GetTimestamp()=>Ticks;
        public override long TimestampFrequency=>TimeSpan.TicksPerSecond;
    }

    private static void Click(Button button)=>button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,button));
    internal static async Task Run(Action<bool,string> check,Action<string,Window> save)
    {
        const string product="{423E2406-126A-484C-9DF2-51D3532F6989}";
        string name="Lenovo Vantage Service";
        var row=new AppEntry(RegistryHive.LocalMachine,RegistryView.Registry64,product,name,"Lenovo Group","1.0",WindowsInstaller:true);
        var app=new RemovalItem(name,"vendor",row.Source,row.Version,row.Publisher,
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),name),4096,"MSI")
            {Registration=row,Command="never-launch"};
        var blocked=new RemovalItem("Example Studio","example","測試","1.2","Example","",512,"EXE",
            "只有安靜解除安裝命令，請使用 Windows 設定。");
        var list=new RemovalCatalog([app,blocked]);
        var time=new Clock();
        var cache=new RemovalListCache(time);
        var ticket=cache.Invalidate();
        cache.Store(ticket,list);
        time.Now=time.Now.AddHours(24).AddTicks(-1);
        check(cache.Read()?.Catalog==list,"R1.4 cache valid before 24 hours");
        time.Now=time.Now.AddTicks(1);
        check(cache.Read()==null,"R1.4 expires at 24 hours despite recent use");
        cache.Store(cache.Invalidate(),list);
        time.Now=time.Now.AddTicks(-1);
        check(cache.Read()==null,"R1.4 clock rollback invalidates list");
        cache.Store(cache.Invalidate(),list);
        time.Ticks+=TimeSpan.FromHours(24).Ticks;
        check(cache.Read()==null,"R1.4 monotonic deadline protects against stalled clock");
        var newTicket=cache.Invalidate();
        check(cache.Store(ticket,list)==null && cache.Store(newTicket,new([app],1))==null &&
            cache.Store(newTicket,new([app],0,"missing"))==null && cache.Read()==null,
            "R1.4 stale scan and incomplete sources cannot populate cache");
        int reads=0,launches=0,settings=0;
        bool busy=false;
        var current=list;
        var flow=new RemovalFlow((_,_)=>{Interlocked.Increment(ref reads);return current;},
            _=>AppPresence.Present,(_,_)=>{launches++;return Task.FromResult(1618);}){InstallerBusy=()=>busy};
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(15));
        async Task<AdvancedAppsWindow> Open()
        {
            var window=new AdvancedAppsWindow(true,flow,null){ListCache=cache,LaunchSettings=()=>settings++};
            window.Show();
            while(!window.Scan.IsEnabled || window.Apps.Items.Count==0) await Task.Delay(15,timeout.Token);
            window.UpdateLayout();
            return window;
        }
        var first=await Open();
        first.Close();
        var view=await Open();
        try
        {
            var failures=new List<string>();
            void Expect(bool ok,string label)
            {
                if(ok) check(true,label);
                else {failures.Add(label);Console.WriteLine("FAIL UI "+label);}
            }
            Expect(reads==1 && !view.ExportApps.IsEnabled &&
                view.FindName("ListTime") is TextBlock {IsVisible:true} text && text.Text.Contains("快取"),
                "R1.4 second window reuses a labelled list without authorizing export");
            view.Apps.SelectedIndex=1;
            Expect(view.Details.Text.Contains("Windows 設定") && view.Settings.IsEnabled &&
                !view.Preview.IsEnabled,"R1.1 blocked item points to Windows and cannot be reviewed");
            view.Apps.SelectedIndex=0;
            Expect(view.Details.Text.Contains("充電上限"),"R1.1 OEM warning before selection");
            var pick=Children<Button>(view).Single(b=>b.Content as string=="勾選本頁可移除項目");
            Click(pick);
            Click(view.Preview);
            view.UpdateLayout();
            var plan=string.Join("\n",Children<TextBlock>(view.Plan).Select(t=>t.Text));
            Expect(plan.Contains("可能殘留") && plan.Contains(app.Path) && plan.Contains("充電上限") &&
                view.Plan.Items.Count==1 && !view.Accept.IsEnabled && launches==0,"R1.2 preview is advisory, no consent implied");
            save("removalBefore",view);
            check(!view.Settings.IsEnabled,"R1.4 cannot leave for Settings during confirmation");
            Click(view.Back);
            Click(view.Scan);
            while(!view.Scan.IsEnabled) await Task.Delay(10,timeout.Token);
            check(reads==2 && view.ExportApps.IsEnabled && view.ListTime.Text.Contains("已掃描") &&
                !view.Preview.IsEnabled,"R1.4 forced rescan replaces snapshot and clears selection");
            Click(view.Settings);
            check(settings==1 && cache.Read()==null && !view.ExportApps.IsEnabled && view.ListTime.Text.Contains("重新掃描"),
                "R1.4 Settings invalidates snapshot and export");
            check(failures.Count==0,"R1 preview and snapshot "+string.Join(", ",failures));
        }
        finally {view.Close();}

        // The dispatch scenarios never point the file identity reader at a real installation.
        var simulated=app with {Path=""};
        var next=simulated with {Id="second",Name="Aster",SizeBytes=2048,
            Registration=row with {Key="{E9D5E322-A9BE-4B5C-A98A-0A93CEF4C22E}",Name="Aster"}};
        list=new([simulated,next]);
        current=list;
        async Task Submit(string mode)
        {
            cache.Store(cache.Invalidate(),list);
            int before=reads;
            var dialog=await Open();
            try
            {
                check(reads==before && !dialog.ExportApps.IsEnabled,"R1.4 cached display only "+mode);
                Click(Children<Button>(dialog).Single(b=>b.Content as string=="勾選本頁可移除項目"));
                Click(dialog.Preview);
                dialog.Consent.IsChecked=true;
                check(dialog.Accept.IsEnabled,"R1.3 explicit consent "+mode);
                Click(dialog.Accept);
                if(busy)
                {
                    while(!dialog.Status.Text.Contains("忙碌")) await Task.Delay(10,timeout.Token);
                    dialog.UpdateLayout();
                    check(dialog.Cancel.IsVisible && dialog.Cancel.IsEnabled && !dialog.Settings.IsEnabled &&
                        dialog.Status.Text.Contains("尚未送出"),"R1.3 user can cancel busy MSI before submission");
                    save("installerWaiting",dialog);
                    Click(dialog.Cancel);
                }
                while(!dialog.Scan.IsEnabled) await Task.Delay(10,timeout.Token);
                var report=dialog.CompletedResults.First();
                check(dialog.CompletedResults.Count==2 && dialog.CompletedResults.Last().Contains("尚未執行") &&
                    dialog.Status.Text.Contains("未執行 1"),"R1.3 batch stops before second item "+mode);
                check(cache.Read()==null && !dialog.ExportApps.IsEnabled &&
                    (busy ? reads==before && launches==0 && flow.Pending.IsEmpty && report.Contains("未送出") :
                     mode=="changed" ? reads==before+1 && launches==0 && flow.Pending.IsEmpty && report.Contains("變更") :
                     reads==before+1 && launches==1 && flow.Pending.ContainsKey(product) && report.Contains("1618")),
                    "R1.3 fresh dispatch guard and result "+mode);
            }
            finally {dialog.Close();}
        }
        busy=true;
        await Submit("cancel");
        busy=false;
        current=new([app with {Version="2.0"}]);
        await Submit("changed");
        current=list;
        await Submit("1618");
        current=new([simulated,blocked]);
        var after=await Open();
        try
        {
            Click(Children<Button>(after).Single(b=>b.Content as string=="勾選本頁可移除項目"));
            check(!after.Preview.IsEnabled && after.Details.Text.Contains("不重送") && launches==1,
                "R1.3 pending MSI cannot be picked again");
        }
        finally {after.Close();}
    }
}
