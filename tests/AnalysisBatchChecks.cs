using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using LocalSweep;

internal static class AnalysisBatchChecks
{
    private static IEnumerable<CheckBox> Boxes(DependencyObject node)
    {
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)
        {
            var child=VisualTreeHelper.GetChild(node,i);
            if(child is CheckBox box) yield return box;
            foreach(var inner in Boxes(child)) yield return inner;
        }
    }

    internal static async Task Run(MainWindow win,TestBin bin,Action<bool,string> check,
        Action<ButtonBase> click,Action<string,Window> save,Func<Task> wait)
    {
        var page=win.FilesView;
        var root=Directory.CreateDirectory(Path.GetFullPath(Path.Combine("artifacts","batch-"+Guid.NewGuid().ToString("N")))).FullName;
        var one=Directory.CreateDirectory(Path.Combine(root,"文件")).FullName;
        var two=Directory.CreateDirectory(Path.Combine(root,"相片")).FullName;
        Directory.CreateDirectory(Path.Combine(one,"空白"));
        string Seed(string parent,string name,int n)
        {
            var path=Path.Combine(parent,name);
            File.WriteAllBytes(path,new byte[n]);
            return path;
        }
        string a=Seed(root,"筆記.txt",11),b=Seed(root,"說明.txt",23),c=Seed(one,"資料.txt",42),d=Seed(two,"圖.txt",7);
        var scan=await FileInventory.ScanAsync(root,null,default);
        AnalysisBatch.Choice Choose(string path)
        {
            var row=scan.MapRows(Path.GetDirectoryName(path)!).Single(x=>x.Item.Path==path);
            return new(row.Item,row.Source);
        }
        var excluded=new Exclusions();
        excluded.Add(d);
        AnalysisBatch Review(params string[] paths)=>AnalysisBatch.Prepare(scan,paths.Select(Choose).ToArray(),
            0,excluded,new(StringComparer.OrdinalIgnoreCase),default);
        foreach(var paths in new[]{new[]{a,b,c,one,two,d},new[]{d,two,one,c,b,a}})
        {
            var r=Review(paths);
            check(r.Included.Length==3 && r.Included.Sum(p=>p.File.Size)==76 && r.Skipped.Length==3 &&
                r.Skipped.Count(s=>s.Reason.Contains("上層"))==2 && r.Skipped.Any(s=>s.Reason.Contains("排除")),
                "A3.2 two files plus a parent counted once, excluded parent never releases child");
        }
        var blocked=AnalysisBatch.Prepare(scan,[Choose(one),Choose(c),Choose(a)],0,excluded,
            new([a,c],StringComparer.OrdinalIgnoreCase),default);
        check(blocked.Included.Length==0 && blocked.Skipped.Length==3,"A3.2 duplicate, keeper and ancestors protected");
        var order=CleanupExecution.Reviewed(Review(a,b).Included);
        var stub=new TestBin();
        await order.RunAsync(stub,null,default);
        check(stub.Calls.Count==0,"A3.3 no dispatch without extra consent");
        order=CleanupExecution.Reviewed(Review(a,b).Included);
        order.ConfirmExtra();
        stub.Handler=_=>BinResult.Uncertain();
        var stopped=await order.RunAsync(stub,null,default);
        check(stub.Calls.Count==1 && stopped.Rows.Last().Result.State==Outcome.NotStarted,"A3.3 unknown stops batch");
        var change=CleanupExecution.Reviewed(Review(one).Included);
        change.ConfirmExtra();
        var stamp=Directory.GetLastWriteTimeUtc(one);
        Directory.CreateDirectory(Path.Combine(one,"後來新增"));
        Directory.SetLastWriteTimeUtc(one,stamp);
        await change.RunAsync(stub,null,default);
        check(stub.Calls.Count==1 && Review(one,c).Included.Length==0,"A3.3 new empty descendant with unchanged folder time blocks validation and execution");

        var opened=new List<string>();
        var shown=new List<string[]>();
        page.FileActions=new(start=>opened.Add(start.FileName),shown.Add);
        page.FileRoot.Text=root;
        page.LargeMin.Text="0";
        click(page.ScanFiles);
        await wait();
        page.LargeList.SelectedItems.Add(page.LargeList.Items.Cast<IndexedFile>().Single(f=>f.Path==a));
        page.LargeList.SelectedItems.Add(page.LargeList.Items.Cast<IndexedFile>().Single(f=>f.Path==b));
        check(page.ReviewBatch.IsVisible && page.ReviewBatch.IsEnabled && !page.ReviewSelected.IsEnabled,
            "A3.1 ordinary multi-review requires a distinct action");
        click(page.MapTab);
        void Mark(string path)
        {
            var item=page.MapList.Items.Cast<Treemap.Entry>().Single(e=>e.Item.Path==path);
            page.MapList.ScrollIntoView(item);
            win.UpdateLayout();
            var box=Boxes(page.MapList).Single(b=>b.DataContext==item);
            check(box.IsChecked==false,"A3.1 no default checks");
            box.IsChecked=true;
            click(box);
        }
        Mark(one);
        Mark(two);
        save("analysisBatch",win);
        click(page.OpenFiles);
        await wait();
        click(page.RevealFiles);
        await wait();
        check(opened.SequenceEqual([one,two]) && shown.Single().SequenceEqual([one,two]),"A3.1 two folders open and reveal via injected shell");
        click(page.MapCanvas.Children.OfType<Button>().Single(btn=>btn.Tag is Usage u && u.Path==one));
        Mark(c);
        int calls=bin.Calls.Count;
        click(page.ReviewBatch);
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while(!win.OwnedWindows.OfType<ConfirmWindow>().Any()) await Task.Delay(25,timeout.Token);
        var dialog=win.OwnedWindows.OfType<ConfirmWindow>().Single();
        try
        {
            dialog.Skipped.IsExpanded=true;
            save("analysisConfirmation",dialog);
            check(dialog.Files.Items.Count==2 && dialog.SkippedFiles.Items.Count==1 && dialog.Total.Text=="49 B" &&
                dialog.Description.Text.Contains("隱藏 2") && !dialog.Accept.IsEnabled && dialog.ExtraConsent.IsVisible,
                "A3.2 cross-folder count, bytes, hidden rows, skips and extra confirmation");
        }
        finally
        {
            // A raised Click event alone does not execute the WPF IsCancel command.
            var peer=new System.Windows.Automation.Peers.ButtonAutomationPeer(dialog.Decline);
            ((System.Windows.Automation.Provider.IInvokeProvider)peer).Invoke();
        }
        // Allow the nested ShowDialog loop to unwind before starting another operation.
        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ContextIdle);
        check(page.CanStart?.Invoke()==true && win.OwnedWindows.Count==0,"A3.3 modal returns control to the main window");
        await wait();
        check(bin.Calls.Count==calls && File.Exists(c) && page.ReviewBatch.IsEnabled,"A3.3 declining retains checks and files");
        click(page.MapBack);
        win.UpdateLayout();
        check(Boxes(page.MapList).Any(x=>x.IsChecked==true),"A3.1 check marks persist after returning to parent");
        page.DirectorySort.SelectedIndex=2;
        check(!page.ReviewBatch.IsEnabled && !page.OpenFiles.IsEnabled && !page.RevealFiles.IsEnabled &&
            await page.PrepareBatchAsync(new())==null,"A3.2 pending directory reorder blocks premature handoff");
        page.DirectorySearch.Text="文件";
        while(page.MapList.Items.Count!=1 || !page.ReviewBatch.IsEnabled) await Task.Delay(15,timeout.Token);
        var filtered=await page.PrepareBatchAsync(new());
        check(filtered is {Hidden:2,Included.Length:2,Skipped.Length:1},
            "A3.2 published filter distinguishes hidden parent and nested child");
        click(page.ClearDirectoryQuery);
        check(page.ReviewBatch.IsEnabled,"A3.2 reset restores immediate actions");
        page.Activate(root,excluded);
        await wait();
        check(!page.RevealFiles.IsEnabled && !page.OpenFiles.IsEnabled,
            "A3.1 folder containing an excluded path cannot be sent to the shell");
        var merged=await page.PrepareBatchAsync(new Exclusions());
        check(merged?.Included.Length==1 && merged.Skipped.Any(s=>s.File.Path==two && s.Reason.Contains("排除")),
            "A3.2 merged exclusions from the active analysis and the main window");
        page.Activate(root,new());
        await wait();
        click(page.ClearMarked);
        check(!page.ReviewBatch.IsEnabled && !page.OpenFiles.IsEnabled,"A3.1 clear all levels");
        click(page.LargeTab);

        // A separate fake adapter keeps the original read-only regression window untouched.
        var receiver=new TestBin();
        var main=new MainWindow(new Scanner(),receiver,()=>[]);
        try
        {
            main.Show();
            click(main.NavFiles);
            main.UpdateLayout();
            var files=main.FilesView;
            files.FileRoot.Text=root;
            files.LargeMin.Text="0";
            main.UpdateLayout();
            click(files.ScanFiles);
            while(files.IsReading || files.LargeList.Items.Count!=4) await Task.Delay(20,timeout.Token);
            foreach(var f in files.LargeList.Items.Cast<IndexedFile>().Where(x=>x.Path==a || x.Path==b))
                files.LargeList.SelectedItems.Add(f);
            click(files.ReviewBatch);
            while(!main.OwnedWindows.OfType<ConfirmWindow>().Any()) await Task.Delay(20,timeout.Token);
            var approve=main.OwnedWindows.OfType<ConfirmWindow>().Single();
            try
            {
                check(approve.ExtraText.Text.Contains("2 個檔案") && !approve.ExtraText.Text.Contains("資料夾") &&
                    !approve.Description.Text.Contains("資料夾"),
                    "A3.3 file-only consent never implies directory removal");
                approve.Acknowledge.IsChecked=true;
                check(!approve.Accept.IsEnabled && receiver.Calls.Count==0,"A3.3 consent alone never dispatches");
                approve.ExtraConsent.IsChecked=true;
                click(approve.Accept);
            }
            finally { if(approve.IsVisible) approve.Close(); }
            while(main.History.Current==null) await Task.Delay(20,timeout.Token);
            check(receiver.Calls.Count==2 && receiver.Calls.All(i=>i.Confirmed && i.Proof!=null) &&
                receiver.Calls.Select(i=>i.File.Path).Order().SequenceEqual(new[]{a,b}.Order()) &&
                files.LargeList.Items.Count==0 && main.History.Current.Rows.Count()==2 && File.Exists(a) && File.Exists(b),
                "A3.3 confirmed two-file batch reaches fake receiver and history, old results invalidated");
            save("analysisBatchResult",main);
        }
        finally {main.Close();}
    }
}
