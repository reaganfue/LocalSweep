using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Xml.Linq;
using LocalSweep;

internal static class GuiReportChecks
{
    internal static async Task Run(string sample,Action<string,bool> check,Action<string,Window> save)
    {
        // The WPF runner stops on the first failed assertion. Collect all independent entry gaps first.
        var missing=new List<string>();
        void Expect(string name,bool ok)
        {
            if(!ok) missing.Add(name);
        }
        // Replace only the interactive file chooser. Exercise the button, protected writer and JSON readback.
        object? captured=null;
        int serial=0;
        void Capture(Window _,object content)=>captured=content;
        JsonElement ReadBack(Button button,string? command=null)
        {
            if(!button.IsVisible || !button.IsEnabled) throw new InvalidDataException("Unavailable "+button.Name);
            captured=null;
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(captured==null) throw new InvalidDataException("No report from "+button.Name);
            var path=Path.Combine(sample,$"report-{++serial}.json");
            LocalArchive.Export(path,captured);
            var bytes=File.ReadAllBytes(path);
            if(serial==1)
            {
                bool rejected=false;
                try {LocalArchive.Export(path,new {replacement=true});}
                catch(IOException){rejected=true;}
                check("G1.2 existing JSON preserved",rejected && bytes.SequenceEqual(File.ReadAllBytes(path)));
            }
            var root=JsonSerializer.Deserialize<JsonElement>(bytes);
            if(command==null) return root;
            check("G1.2 "+command+" read-only envelope",root.EnumerateObject().Count()==4 &&
                root.GetProperty("command").GetString()==command && root.GetProperty("readOnly").GetBoolean() &&
                root.GetProperty("diagnostics").ValueKind==JsonValueKind.Null);
            return root.GetProperty("result");
        }
        void Refused(Button button)
        {
            captured=null;
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            check("G1.2 stale export refused "+button.Name,!button.IsEnabled && captured==null);
        }
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var store=new LocalArchive(Path.Combine(sample,"report-history"));
        var start=new DateTime(2025,1,1,0,0,0,DateTimeKind.Utc);
        for(int i=1;i<=201;i++) store.Record(new(start.AddMinutes(i),"event-"+i,sample,[]));
        var archive=new ArchiveWindow(store,[],false){SaveReport=Capture};
        try
        {
            archive.Show();
            while(!archive.Export.IsEnabled) await Task.Delay(15,timeout.Token);
            var latest=(OperationEvent[])await CommandRouter.Report(CommandRouter.Parse(["history"]),store,default);
            check("G1.2 history fixture includes session events newest first",
                latest.Length==20 && latest[0].Operation=="event-201" && latest[^1].Operation=="event-182");
            Expect("history default 20, actual "+archive.History.Items.Count,
                archive.History.Items.Cast<OperationEvent>().SequenceEqual(latest));
            check("G1.2 history default JSON matches visible events",
                JsonElement.DeepEquals(ReadBack(archive.Export),JsonSerializer.SerializeToElement(latest)));
            var limit=archive.FindName("HistoryLimit") as TextBox;
            Expect("history 1-200 input",limit is {IsVisible:true,IsEnabled:true,Text:"20"});
            if(limit!=null)
            {
                foreach(var invalid in new[]{"0","201","-1","1.5",""})
                {
                    limit.Text=invalid;
                    Expect("history refuses invalid limit "+invalid,!archive.Export.IsEnabled);
                }
                Refused(archive.Export);
                foreach(var count in new[]{"1","200"})
                {
                    limit.Text=count;
                    var expected=(OperationEvent[])await CommandRouter.Report(
                        CommandRouter.Parse(["history","--limit",count]),store,default);
                    Expect("history limit "+count,archive.Export.IsEnabled &&
                        archive.History.Items.Cast<OperationEvent>().SequenceEqual(expected));
                    check("G1.2 history JSON limit "+count,
                        JsonElement.DeepEquals(ReadBack(archive.Export),JsonSerializer.SerializeToElement(expected)));
                }
            }
            store.Record(new(start.AddDays(1),"later",sample,[]));
            archive.AllHistory.IsChecked=true;
            var all=ReadBack(archive.Export);
            check("G1.2 all keeps original snapshot",!archive.HistoryLimit.IsEnabled &&
                archive.History.Items.Count==201 && all.GetArrayLength()==201 &&
                all[0].GetProperty("Operation").GetString()=="event-201" &&
                all[200].GetProperty("Operation").GetString()=="event-1");
            archive.AllHistory.IsChecked=false;
            check("G1.2 restore limited view",archive.HistoryLimit.IsEnabled && archive.History.Items.Count==200);
            Expect("update export disabled before a query",
                archive.FindName("ExportUpdate") is Button {IsVisible:true,IsEnabled:false});
            Expect("remove instructions available without enabling removal",
                archive.FindName("ExportRemove") is Button {IsVisible:true,IsEnabled:true} && !archive.Remove.IsEnabled);
            var instructions=await CommandRouter.Report(CommandRouter.Parse(["remove"]),store,default);
            check("G1.2 only removal instructions",JsonElement.DeepEquals(
                ReadBack(archive.ExportRemove,"remove"),JsonSerializer.SerializeToElement(instructions)) &&
                !archive.CloseApp && !archive.Remove.IsEnabled);
            save("reportHistory",archive);
        }
        finally {archive.Close();}

        var folder=Directory.CreateDirectory(Path.Combine(sample,"history-details")).FullName;
        var events=new LocalArchive(folder);
        EventItem Item(string path,string status)=>new(path,10,status,"說明 "+path);
        var recycled=new OperationEvent(start.AddMinutes(4),"回收",@"C:\",[
            Item("done.tmp","已回收"),Item("handled.tmp","已回收 · 已處理"),Item("skip.tmp","已略過"),
            Item("failed.tmp","失敗"),Item("unknown.tmp","結果不明"),Item("pending.tmp","未執行"),
            Item("old.tmp","舊版狀態"),Item("other.tmp","已回收")]) {MovedBytes=30};
        LocalArchive.Export(Path.Combine(folder,"operation-saved.json"),recycled);
        File.WriteAllText(Path.Combine(folder,"operation-broken.json"),"{");
        var restored=new OperationEvent(start.AddMinutes(3),"復原",@"C:\",
            [Item("one","已復原"),Item("two","已復原"),Item("three","已復原"),Item("four","已略過"),Item("five","失敗")]);
        events.Record(restored);
        events.Record(new(start.AddMinutes(2),"系統維護","本機",[Item("disk","Completed")]));
        events.Record(new(start.AddMinutes(1),"回收",@"D:\",Enumerable.Range(1,500)
            .Select(i=>Item($"file-{i}",i is 1 or 250 or 500 ? "失敗" : "已回收")).ToArray()));
        events.Record(new(start,"回收",@"C:\",[Item("clean.tmp","已回收")]));
        var details=new ArchiveWindow(events,[],false){SaveReport=Capture};
        try
        {
            details.Show();
            while(!details.Export.IsEnabled) await Task.Delay(15,timeout.Token);
            var filter=details.FindName("ReviewOnly") as CheckBox;
            var summary=details.FindName("ResultSummary") as TextBlock;
            Expect("H1.1 unreadable record separate",details.HistoryCount.Text.Contains("5 次操作") &&
                details.HistoryCount.Text.Contains("515 項") && details.HistoryCount.Text.Contains("無法讀取 1 筆"));
            details.HistoryLimit.Text="2";
            Expect("H1.1 two events, thirteen items",details.HistoryCount.Text.Contains("2 次操作") &&
                details.HistoryCount.Text.Contains("13 項") && !details.HistoryCount.Text.Contains("無法讀取"));
            Expect("H1.2 recycle counts including legacy",summary is {IsVisible:true} &&
                new[]{"成功 3","略過 1","失敗 1","結果不明 1","未執行 1","未分類 1"}.All(summary.Text.Contains) &&
                details.Detail.Text.Contains("30 B") && details.Detail.Text.Contains("old.tmp"));
            Expect("H1.3 default full detail",filter is {IsVisible:true,IsEnabled:true,IsChecked:false});
            if(filter!=null && summary!=null)
            {
                filter.IsChecked=true;
                Expect("H1.3 only actionable rows and full counts",new[]{"failed.tmp","unknown.tmp","pending.tmp"}.All(details.Detail.Text.Contains) &&
                    !new[]{"done.tmp","handled.tmp","skip.tmp","old.tmp","other.tmp"}.Any(details.Detail.Text.Contains) &&
                    summary.Text.Contains("成功 3") && details.Detail.Text.Contains("說明 pending.tmp"));
                Expect("H1.3 complete scoped JSON while filtered",JsonElement.DeepEquals(ReadBack(details.Export),
                    JsonSerializer.SerializeToElement(new[]{recycled,restored})));
                details.History.SelectedIndex=1;
                Expect("H1.2 restore counts and reset",filter.IsChecked==false && summary.Text.Contains("成功 3") &&
                    summary.Text.Contains("略過 1") && summary.Text.Contains("失敗 1") && details.Detail.Text.Contains("舊紀錄未提供實測容量"));
                filter.IsChecked=true;
                Expect("H1.3 restore issues",details.Detail.Text.Contains("five") && !details.Detail.Text.Contains("one"));
                details.AllHistory.IsChecked=true;
                details.History.SelectedIndex=2;
                Expect("H1.2 unrelated event unclassified",!filter.IsVisible && !summary.IsVisible && details.Detail.Text.Contains("Completed"));
                details.History.SelectedIndex=3;
                filter.IsChecked=true;
                Expect("H1.3 three failures in 500",summary.Text.Contains("成功 497") && summary.Text.Contains("失敗 3") &&
                    details.Detail.Text.Split("說明 ").Length==4 && new[]{"file-1\n","file-250\n","file-500\n"}.All(details.Detail.Text.Contains));
                save("historyReview",details);
                filter.IsChecked=false;
                Expect("H1.3 return to 500 rows",details.Detail.Text.Split("說明 ").Length==501);
                details.History.SelectedIndex=4;
                filter.IsChecked=true;
                Expect("H1.3 no matches",details.Detail.Text.Contains("沒有需核對的項目") && !details.Detail.Text.Contains("clean.tmp"));
                details.History.SelectedIndex=5;
                Expect("H1.2 unreadable record retains source",!summary.IsVisible && !filter.IsVisible && details.Detail.Text.Contains("operation-broken.json"));
                details.AllHistory.IsChecked=false;
                details.HistoryLimit.Text="0";
                Expect("H1.1 invalid clears display",details.HistoryCount.Text=="" && !details.Export.IsEnabled && !filter.IsVisible &&
                    !summary.IsVisible && details.Detail.Text.Contains("請輸入"));
            }
            check("H1.1-3 history details"+(missing.Count==0 ? "" : " missing "+string.Join(" | ",missing)),missing.Count==0);
        }
        finally {details.Close();}

        int queries=0;
        var offer=new UpgradeOffer(new Version(1,0,2),"https://example.invalid/fixture.msi",new string('A',64),512);
        var updates=new ArchiveWindow(store,[],true)
        {
            SaveReport=Capture,
            CheckUpdates=_=>(++queries) switch
            {
                1=>Task.FromResult<UpgradeOffer?>(null),
                2=>Task.FromResult<UpgradeOffer?>(offer),
                _=>Task.FromException<UpgradeOffer?>(new IOException("offline"))
            }
        };
        try
        {
            updates.Show();
            Refused(updates.ExportUpdate);
            updates.Update.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var unchanged=ReadBack(updates.ExportUpdate,"update");
            check("G1.2 successful check can export no upgrade",queries==1 && !updates.Download.IsVisible &&
                unchanged.GetProperty("installed").GetString()==UpgradeClient.Current.ToString() &&
                unchanged.GetProperty("available").ValueKind==JsonValueKind.Null);
            updates.Update.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var found=ReadBack(updates.ExportUpdate,"update");
            check("G1.2 update digest available before download",queries==2 && updates.Download.IsVisible &&
                JsonElement.DeepEquals(found.GetProperty("available"),JsonSerializer.SerializeToElement(offer)));
            save("reportUpdate",updates);
            updates.Update.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            check("G1.2 failed query invalidates offer",queries==3 && updates.Update.IsEnabled &&
                !updates.Download.IsVisible && updates.Notice.Text.Contains("offline"));
            Refused(updates.ExportUpdate);
        }
        finally {updates.Close();}

        var catalog=new RemovalCatalog([
            new("Alpha","A","Fixture","1","Publisher","",15,"EXE") {Command="private-args"},
            new("Beta","B","Fixture","2","Publisher","",null,"AppX","blocked")]);
        var flow=new RemovalFlow((_,_)=>throw new IOException("fixture unavailable"),
            _=>throw new InvalidOperationException(),(_,_)=>throw new InvalidOperationException());
        var apps=new AdvancedAppsWindow(false,flow,catalog){SaveReport=Capture};
        try
        {
            apps.Show();
            apps.Query.Text="Alpha";
            check("G1.2 filtered fixture retains a second registration",apps.Apps.Items.Count==1 && catalog.Items.Length==2);
            var export=apps.FindName("ExportApps") as Button;
            Expect("uninstall full catalog export",export is {IsVisible:true,IsEnabled:true});
            var list=ReadBack(apps.ExportApps,"uninstall");
            check("G1.2 complete catalog with restrictions, no raw launch arguments",
                JsonElement.DeepEquals(list,JsonSerializer.SerializeToElement(catalog)) &&
                list.GetProperty("Items").GetArrayLength()==2 && !list.GetRawText().Contains("private-args"));
            save("reportApps",apps);
            apps.Scan.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            while(!apps.Scan.IsEnabled) await Task.Delay(15,timeout.Token);
            Expect("uninstall invalidates failed refresh",export is {IsEnabled:false} && apps.Apps.Items.Count==0);
            Refused(apps.ExportApps);
        }
        finally {apps.Close();}

        var preview=new MaintenancePreview(DateTimeOffset.UnixEpoch,false,true,125,1000,500,[],[],
            [new("dns","DNS","fixture","fixture",true,true)]);
        int reads=0;
        var maintenance=new MaintenanceWindow(true,
            ()=>++reads==1 ? preview : throw new IOException("fixture unavailable"),
            (_,_,_)=>throw new InvalidOperationException("unexpected elevation")){SaveReport=Capture};
        try
        {
            maintenance.Show();
            while(maintenance.Tasks.Items.Count==0) await Task.Delay(15,timeout.Token);
            var export=maintenance.FindName("ExportOptimize") as Button;
            Expect("optimize report available with single-task elevation",export is {IsVisible:true,IsEnabled:true} &&
                maintenance.Execute.IsEnabled && maintenance.Shield.IsVisible && reads==1);
            var plan=ReadBack(maintenance.ExportOptimize,"optimize");
            check("G1.2 one capture, restricted in CLI, GUI elevation remains available",
                reads==1 && plan.GetProperty("CapturedAt").GetDateTimeOffset()==preview.CapturedAt &&
                !plan.GetProperty("Administrator").GetBoolean() && plan.GetProperty("Items").GetArrayLength()==1 &&
                plan.GetProperty("Items")[0].GetProperty("Blocked").GetString()!.Contains("管理員") &&
                maintenance.Execute.IsEnabled && maintenance.Shield.IsVisible && preview.Items[0].Blocked==null &&
                maintenance.CompletedResults.Count==0);
            save("reportMaintenance",maintenance);
            maintenance.Refresh.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            while(!maintenance.Refresh.IsEnabled) await Task.Delay(15,timeout.Token);
            Expect("optimize invalidates failed refresh",export is {IsEnabled:false} && maintenance.Tasks.Items.Count==0);
            Refused(maintenance.ExportOptimize);
        }
        finally {maintenance.Close();}

        var buttons=XDocument.Load("src/MainWindow.xaml").Descendants()
            .Where(e=>e.Name.LocalName=="Button" && e.Attribute("Click")!=null)
            .SelectMany(e=>e.Attributes().Where(a=>a.Name.LocalName=="Name").Select(a=>a.Value)).ToHashSet();
        Expect("analyze volume list export",buttons.Contains("ExportVolumes"));
        Expect("analyze scan result export",buttons.Contains("ExportAnalysis"));
        check("G1.2 GUI reports"+(missing.Count==0 ? "" : " missing "+string.Join(" | ",missing)),missing.Count==0);

        Volume[] volumes=[new(@"Q:\","Fixture Q","one",10,5),new(@"R:\","Fixture R","two",100,40)];
        var disk=new Report(sample,123,2,"partial",
            [new(Path.Combine(sample,"sub"),123,true,"partial",123)],
            [new(Path.Combine(sample,"sub","big.txt"),112,false,"complete",123)]);
        int volumeReads=0,scans=0;
        bool fail=false;
        var main=new MainWindow(new Scanner([]),null,()=>{volumeReads++;return volumes;})
        {
            SaveReport=Capture,
            ReadScan=(path,_,_,quick)=>
            {
                if(path!=sample) throw new InvalidDataException("Unexpected analysis scope");
                scans++;
                return Task.FromResult(new Batch(quick || fail ? null : disk,new Preview([],0),fail ? "fixture" : null,null));
            }
        };
        try
        {
            main.Show();
            var drives=ReadBack(main.ExportVolumes,"analyze");
            check("G1.2 current volume list without re-reading",volumeReads==1 && main.Drives.Items.Count==2 &&
                JsonElement.DeepEquals(drives,JsonSerializer.SerializeToElement(volumes)));
            main.Target.Text=sample;
            main.NavAnalysis.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Refused(main.ExportAnalysis);
            main.StartScan.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            main.BySize.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            check("G1.2 both analysis views and partial status survive export",main.UsageList.Items.Count==1 &&
                JsonElement.DeepEquals(ReadBack(main.ExportAnalysis,"analyze"),JsonSerializer.SerializeToElement(disk)) &&
                scans==1);
            save("reportAnalysis",main);
            main.NavHome.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            main.QuickScan.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            main.NavAnalysis.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            check("G1.2 quick scan clears previous disk report",scans==2 && main.UsageList.Items.Count==0);
            Refused(main.ExportAnalysis);
            main.StartScan.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            check("G1.2 rescan restores export",main.ExportAnalysis.IsEnabled && scans==3);
            fail=true;
            main.StartScan.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            check("G1.2 failed analysis clears prior snapshot",scans==4 && main.UsageList.Items.Count==0);
            Refused(main.ExportAnalysis);
        }
        finally {main.Close();}
    }
}
