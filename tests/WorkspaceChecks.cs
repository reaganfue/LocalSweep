using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using LocalSweep;

internal static class WorkspaceChecks
{
    internal static async Task Run(MainWindow home,Scanner scanner,string cache,Action<bool,string> require,
        Action<ButtonBase> click,Action<string,Window> save)
    {
        var errors=new List<string>();
        void Check(bool value,string name)
        {
            Console.WriteLine((value ? "PASS " : "FAIL ")+name);
            if(!value) errors.Add(name);
        }
        string[] expected=["首頁總覽","智慧清理","空間分析","應用程式","系統維護","即時監控","紀錄與設定"];
        var entries=home.Navigation.Children.OfType<Button>().Select(AutomationProperties.GetName);
        Check(entries.SequenceEqual(expected),"UI21 seven work areas");
        Check(new[]{"QuickScan","FullScan","Health","RecentResult"}.All(n=>home.FindName(n) is FrameworkElement {IsVisible:true}),
            "UI21 dashboard health, scans and recent result");
        var model=new ReviewModel();
        model.Exclude(cache);
        var exclusions=new ExclusionsWindow(model);
        Check(exclusions.FindName("Snapshot") is TextBlock snapshot && snapshot.Text.Contains("記憶體") &&
            snapshot.Text.Contains("未儲存") && snapshot.Text.Contains("新增 1"),"E19 session exclusions and unsaved addition");
        exclusions.Close();
        var archive=new LocalArchive(Path.GetFullPath(Path.Combine("artifacts","workspace",Guid.NewGuid().ToString("N"))));
        archive.Configure(new(false,false,[],[cache]));
        var settings=new ArchiveWindow(archive,[Path.Combine(cache,"other")],false);
        Check(settings.FindName("Snapshot") is TextBlock saved && saved.Text.Contains("快照") &&
            saved.Text.Contains("新增 1") && saved.Text.Contains("移除 1"),"E19 snapshot add/remove counts");
        settings.Close();
        var reload=new LocalArchive(archive.Root);
        reload.Load();
        Check(reload.Compare([cache.ToUpperInvariant()]) is {Saved:true,Dirty:false},"E19 reload snapshot ignoring path case");
        reload.Configure(new(true,false,[],[]) {ExclusionSnapshot=true});
        reload.Load();
        Check(reload.Compare([]) is {Saved:true,Dirty:false,Count:0},"E19 an explicitly empty snapshot remains distinct from opting out");
        var fast=await scanner.ScanAsync(cache,default,false,true);
        Check(fast is {Disk:null,DiskError:null,Preview:{Deep:false,Items.Length:2}},"UI21 quick scan skips disk analysis");

        var file=new Candidate(Path.Combine(cache,"old.tmp"),300,DateTime.UtcNow,new Rule(cache,"快取","測試"));
        var receipt=new RecycleReceipt([1],"test",new(1,1));
        var report=new ExecutionReport(cache,new CleanupPolicy("測試",7,Impact.Confirm),false,
            [new(new(file),new(Outcome.Recycled,"測試",receipt))],DateTime.UtcNow,1024,512,false)
            {BeforeUtc=DateTime.UtcNow.AddSeconds(-4),AfterUtc=DateTime.UtcNow};
        var bin=new TestBin();
        var win=new MainWindow(scanner,bin);
        try
        {
            win.Show();
            click(win.NavHistory);
            var page=win.History;
            page.Publish(report);
            win.UpdateLayout();
            save("report21",win);
            var format=JsonSerializer.Serialize(OperationEvent.From(report));
            Check(format.Contains("\"MovedBytes\":300") && format.Contains("\"Before\":1024") &&
                format.Contains("\"After\":512") && format.Contains("\"Difference\":-512") && !format.Contains("Receipt"),
                "B21 archive keeps measured delta and moved size separately without receipts");
            reload.Record(OperationEvent.From(report));
            var loaded=new LocalArchive(archive.Root).History().Single();
            Check(loaded.Space==report.Space && loaded.MovedBytes==300 && loaded.Summary.Contains("−512 B") &&
                loaded.Summary.Contains("300 B") && !loaded.Summary.Contains("時間未知"),"B21 history stores drive, times and signed change");
            Check(page.FindName("Measurements") is TextBlock measures && measures.Text.Contains("1 KiB") &&
                measures.Text.Contains("512 B") && page.Delta.Text=="−512 B" && page.FindName("Remeasure") is Button,
                "B21 before after and remeasure");
            if(page.FindName("Remeasure") is Button again)
            {
                bin.Space.Enqueue(1280);
                click(again);
                for(int i=0;i<100 && !again.IsEnabled;i++) await Task.Delay(20);
                Check(page.FindName("Latest") is TextBlock later && later.Text.Contains("+256 B") &&
                    page.Delta.Text=="−512 B" && bin.Calls.Count==0,"B21 remeasure retains original result without a move");
                bin.Space.Enqueue(null);
                click(again);
                for(int i=0;i<100 && !again.IsEnabled;i++) await Task.Delay(20);
                Check(((TextBlock)page.FindName("Latest")).Text.Contains("未知"),"B21 unavailable repeat stays unknown");
            }
            page.Publish(report with {Before=null,Rows=[],Finished=DateTime.UtcNow});
            Check(page.Delta.Text.Contains("未知"),"B21 missing reading stays unknown");
            Check(page.FindName("Lifetime") is TextBlock duration && duration.Text.Contains("1 批") &&
                duration.Text.Contains("1 項") && duration.Text.Contains("關閉"),"E19 earlier batch counted when newest has no receipts");
            var second=new RecycleReceipt([2],"test2",new(2,2));
            page.Publish(report with {Rows=[new(new(file),new(Outcome.Recycled,"測試",second))],Finished=DateTime.UtcNow});
            Check(win.ExitWarning().Contains("2 批、2 項"),"E19 exit, upgrade and removal warning includes all batches");
            second.Consumed=true;
            receipt.Consumed=true;
            page.Batches.SelectedIndex=2;
            Check(page.FindName("Lifetime") is TextBlock consumed && !consumed.Text.Contains("1 批") &&
                !page.RestoreAll.IsEnabled && win.ExitWarning()=="","E19 consumed receipts excluded");
            if(win.FindName("QuickScan") is Button quick && win.FindName("FullScan") is Button full)
            {
                foreach(var action in new[]{quick,full})
                {
                    click(win.NavHome);
                    win.Target.Text=cache;
                    click(action);
                    for(int i=0;i<400 && win.BusyPanel.IsVisible;i++) await Task.Delay(25);
                    Check(win.PreviewPanel.IsVisible && win.PreviewList.Items.Count==2 && win.DeepMode.IsChecked==(action==full)
                        && bin.Calls.Count==0,"UI21 "+action.Name+" opens correct read-only preview");
                }
                click(win.NavHome);
                Check(((TextBlock)win.FindName("RecentResult")).Text.Contains("400 B"),"UI21 recent preview shown");
                win.Width=740;
                win.Height=495;
                win.UpdateLayout();
                Check(DpiChecks.Inside(win,quick) && DpiChecks.Inside(win,full),"UI21 small dashboard actions reachable");
                save("dashboard21",win);
            }
        }
        finally { win.Close(); }
        require(errors.Count==0,"E19 UI21 B21 "+string.Join(", ",errors));
    }
}
