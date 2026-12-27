using LocalSweep;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;

internal sealed class TestBin : IRecycleBin
{
    internal readonly List<WorkItem> Calls=[];
    internal Func<WorkItem,BinResult>? Handler;
    internal readonly Queue<long?> Space=[];
    public long? FreeSpace(string root) => Space.TryDequeue(out var value) ? value : 1024;
    public BinResult Apply(WorkItem item,CancellationToken token)
    {
        Calls.Add(item);
        return Handler?.Invoke(item) ?? (item.Restore==null
            ? new(Outcome.Recycled,"模擬回收",new([1],item.File.Path, new(1,1)))
            : new(Outcome.Restored,"模擬復原"));
    }
}

internal static class CleanupWindowChecks
{
    internal static async Task Run(Action<bool,string> require, Action<ButtonBase> click, Action<string,Window> save)
    {
        var root=Directory.CreateDirectory(Path.GetFullPath(Path.Combine("artifacts","execution",Guid.NewGuid().ToString("N")))).FullName;
        var rule=Scanner.StandardRules().Single(r=>r.Category=="使用者暫存") with {Root=root};
        var old=DateTime.UtcNow.AddDays(-45);
        foreach (var (name,length) in new[]{("work.tmp",300),("backup.temp",200),("trace.log",100)})
        {
            string path=Path.Combine(root,name);
            File.WriteAllBytes(path,new byte[length]);
            File.SetCreationTimeUtc(path,old);
            File.SetLastWriteTimeUtc(path,old);
        }
        string[] Inventory()=>Directory.GetFiles(root).Order().Select(p=>
            $"{p}|{File.GetCreationTimeUtc(p).Ticks}|{File.GetLastWriteTimeUtc(p).Ticks}|{Convert.ToHexString(File.ReadAllBytes(p))}").ToArray();
        var initial=Inventory();
        var bin=new TestBin();
        bool diagnosticVisible=false;
        var win=new MainWindow(new Scanner([rule],Path.Combine(root,"absent.exe")),bin);
        T Get<T>(string name,FrameworkElement? parent=null) where T:FrameworkElement =>
            (parent??win).FindName(name) as T ?? throw new InvalidDataException("Missing "+name);
        void Press(string name,FrameworkElement? parent=null)=>click(Get<Button>(name,parent));
        async Task Wait()
        {
            var busy=Get<FrameworkElement>("BusyPanel");
            for(int i=0;i<400 && busy.IsVisible;i++) await Task.Delay(25);
            require(!busy.IsVisible,"F6 operation settled");
            win.UpdateLayout();
        }
        void Confirm(string button,FrameworkElement parent,bool accept,int count)
        {
            Exception? failure=null;
            bool shown=false;
            var action=win.Dispatcher.InvokeAsync(()=>
            {
                var dialog=win.OwnedWindows.Cast<Window>().SingleOrDefault();
                try
                {
                    if (dialog==null) throw new InvalidDataException("Missing confirmation");
                    shown=true;
                    dialog.UpdateLayout();
                    require(Get<ListBox>("Files",dialog).Items.Count==count,"F6 confirm exact unfiltered count");
                    if (count==3) diagnosticVisible=Get<ListBox>("Files",dialog).Items.Cast<WorkItem>()
                        .Single(i=>i.Name=="trace.log").Detail.Contains("建議保留");
                    var yes=Get<Button>("Accept",dialog);
                    require(!yes.IsEnabled && !yes.IsDefault,"F6 confirmation starts unarmed");
                    Get<CheckBox>("Acknowledge",dialog).IsChecked=true;
                    save(count==3?"diagnostic6":button=="PrepareCleanup"?"confirm6":"restore6",dialog);
                    Press(accept?"Accept":"Decline",dialog);
                }
                catch (Exception ex) {failure=ex;}
                finally {if (dialog?.IsVisible==true) dialog.Close();}
            },DispatcherPriority.ContextIdle);
            Press(button,parent);
            if (!shown) action.Abort();
            if (failure!=null) throw failure;
            require(shown,"F6 modal required");
        }
        try
        {
            win.Show();
            win.Width=920;
            win.Height=620;
            Press("NavHistory");
            win.UpdateLayout();
            save("empty6",win);
            Press("NavHome");
            Get<TextBox>("Target").Text=root;
            Press("StartScan");
            await Wait();
            var page=Get<UserControl>("Simulation");
            async Task Prepare()
            {
                Press("NavPreview");
                Press("SelectVisible");
                Press("NavSimulation");
                require(Get<TextBlock>("SelectedBytes",page).Text=="600 B","F6 all selections reach the plan");
                require(Get<Button>("RunSimulation",page).IsEnabled,"F6 simulation enabled on entry");
                win.UpdateLayout();
                require(!Get<Button>("PrepareCleanup",page).IsEnabled,"F6 estimate alone cannot execute");
                Press("RunSimulation",page);
                await Wait();
                Get<TextBox>("Query",page).Text="work.tmp";
                require(Get<ListBox>("PlanRows",page).Items.Count==1,"F6 filter fixture");
            }
            await Prepare();
            Press("Deep",page);
            Confirm("PrepareCleanup",page,false,3);
            Press("Standard",page);
            Confirm("PrepareCleanup",page,false,2);
            require(bin.Calls.Count==0,"F6 refusal leaves bin untouched");
            bool half=false;
            bin.Handler=item=>
            {
                if (bin.Calls.Count==2) win.Dispatcher.Invoke(()=>
                {
                    half=Get<ProgressBar>("BusyProgress").Value==1 && Get<TextBlock>("BusyTime").Text.Contains("1 / 2");
                    win.UpdateLayout();
                    save("progress6",win);
                },DispatcherPriority.Background);
                return new(Outcome.Recycled,"模擬回收",new([1],item.File.Path,new(1,1)));
            };
            Confirm("PrepareCleanup",page,true,2);
            await Wait();
            require(half,"F6 visible progress after first receipt");
            var report=Get<UserControl>("History");
            var list=Get<ListBox>("Results",report);
            require(report.IsVisible && bin.Calls.Select(i=>i.Name).SequenceEqual(["work.tmp","backup.temp"])
                && list.Items.Count==2 && Get<TextBlock>("Amount",report).Text=="500 B"
                && Get<TextBlock>("Delta",report).Text=="0 B","F6 bin distinct from free space");
            save("report6",win);
            Press("NavHome");
            var other=Directory.CreateDirectory(Path.Combine(root,"other")).FullName;
            Get<TextBox>("Target").Text=other;
            Press("StartScan");
            await Wait();
            Press("NavHistory");
            list.SelectedIndex=0;
            bin.Space.Enqueue(2048);
            bin.Space.Enqueue(1536);
            bin.Handler=item=>
            {
                win.Dispatcher.Invoke(()=>Press("CancelScan"));
                return new(Outcome.Restored,"模擬復原");
            };
            Confirm("RestoreOne",report,true,1);
            await Wait();
            bool originalScope=Get<TextBox>("Target").Text==root;
            require(Get<TextBlock>("Scope",report).Text.EndsWith(root),"F6 report identifies original scope");
            require(Get<TextBlock>("Delta",report).Text=="−512 B","F6 negative free-space change");
            bin.Handler=null;
            bin.Space.Enqueue(1024);
            bin.Space.Enqueue(1280);
            require(bin.Calls.Count==3 && bin.Calls[2].Restore!=null && bin.Calls[2].Name=="work.tmp"
                && Get<TextBlock>("Amount",report).Text=="300 B","F6 selected receipt restored");
            Get<ComboBox>("Batches",report).SelectedIndex=1;
            Confirm("RestoreAll",report,true,1);
            await Wait();
            require(Get<TextBlock>("Delta",report).Text=="+256 B","F6 positive free-space change");
            require(bin.Calls.Count==4 && bin.Calls[3].Name=="backup.temp" && bin.Calls[3].Restore!=null,
                "F6 all only restores outstanding receipts");
            Get<ComboBox>("Batches",report).SelectedIndex=2;
            require(!Get<Button>("RestoreAll",report).IsEnabled,"F6 cannot replay restored receipts");
            await Prepare();
            bin.Handler=item=>
            {
                win.Dispatcher.Invoke(()=>Press("CancelScan"));
                return new(Outcome.Failed,"檔案使用中");
            };
            Confirm("PrepareCleanup",page,true,2);
            await Wait();
            require(bin.Calls.Count==5 && report.IsVisible && Get<TextBlock>("Summary",report).Text.Contains("失敗 1")
                && Get<TextBlock>("Summary",report).Text.Contains("未執行 1"),"F6 cancel button preserves failed result");
            Press("NavHome");
            Press("StartScan");
            await Wait();
            await Prepare();
            bin.Handler=item=>
            {
                win.Dispatcher.Invoke(()=>
                {
                    require(Get<ProgressBar>("BusyProgress").Maximum==2,"F6 progress denominator");
                    win.Close();
                });
                return new(Outcome.Recycled,"模擬回收",new([1],"bin",new(1,1)));
            };
            Confirm("PrepareCleanup",page,true,2);
            await Wait();
            require(bin.Calls.Count==6 && win.IsVisible && report.IsVisible &&
                Get<TextBlock>("Summary",report).Text.Contains("未執行 1") && Get<TextBlock>("Amount",report).Text=="300 B",
                "F6 close cancels after in-flight item and keeps report");
            save("cancel6",win);
            require(initial.SequenceEqual(Inventory()),"F6 isolation original names contents and timestamps unchanged");
            Console.WriteLine($"F6 diagnosticVisible={diagnosticVisible} originalScope={originalScope}");
            require(diagnosticVisible && originalScope,"F6 per-file diagnostic warning and original target after canceled restore");
        }
        finally { win.Close(); }
    }
}
