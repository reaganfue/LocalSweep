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
    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern bool DeviceIoControl(Microsoft.Win32.SafeHandles.SafeFileHandle file,uint command,
        IntPtr input,uint inputSize,IntPtr output,uint outputSize,out uint returned,IntPtr overlapped);
    private static async Task QuickChecks(Action<bool,string> require,Action<ButtonBase> click,Action<string,Window> save)
    {
        var root=Directory.CreateDirectory(Path.GetFullPath(Path.Combine("artifacts","execution",Guid.NewGuid().ToString("N")))).FullName;
        var rules=Scanner.StandardRules().Where(r=>r.Id is "user.dumps" or "chrome.cache" or "gpu.directx")
            .Select(r=>r with {Root=Directory.CreateDirectory(Path.Combine(root,r.Id=="user.dumps"?"CrashDumps":r.Id)).FullName,
                Owners="",LockPath=null}).ToArray();
        string Sample(string id,string name,int bytes,int age)
        {
            string path=Path.Combine(rules.Single(r=>r.Id==id).Root,name);
            using (var file=File.Open(path,FileMode.CreateNew))
            {
                // Keep the six synthetic dumps at their reported logical size without allocating 222 MiB on NTFS.
                const uint setSparse=0x900C4;
                if (bytes>1048576) DeviceIoControl(file.SafeFileHandle,setSparse,IntPtr.Zero,0,IntPtr.Zero,0,out _,IntPtr.Zero);
                file.SetLength(bytes);
            }
            var time=DateTime.UtcNow.AddDays(-age);
            File.SetCreationTimeUtc(path,time);
            File.SetLastWriteTimeUtc(path,time);
            return path;
        }
        var cache=Sample("chrome.cache","cached.bin",200,60);
        var recent=Sample("chrome.cache","younger.bin",100,9);
        var gpu=Sample("gpu.directx","shader.bin",300,90);
        var bin=new TestBin();
        var win=new MainWindow(new Scanner(rules,Path.Combine(root,"absent.exe")),bin);
        T Get<T>(string name,FrameworkElement? parent=null) where T:FrameworkElement =>
            (parent??win).FindName(name) as T ?? throw new InvalidDataException("Missing "+name);
        void Press(string name,FrameworkElement? parent=null)=>click(Get<Button>(name,parent));
        async Task Wait()
        {
            var busy=Get<FrameworkElement>("BusyPanel");
            for (int i=0;i<400 && busy.IsVisible;i++) await Task.Delay(25);
            require(!busy.IsVisible,"UX1 operation settled");
            win.UpdateLayout();
        }
        async Task Confirm(int selected,Action<Window> check,bool accept)
        {
            int before=bin.Calls.Count;
            Press("CleanSelected");
            require(Get<FrameworkElement>("BusyPanel").IsVisible && Get<ProgressBar>("BusyProgress").Maximum==2*selected,
                "UX1 starts two-pass read-only verification of all selected files");
            Window? dialog=null;
            for (int i=0;i<400 && dialog==null;i++)
            {
                await Task.Delay(25);
                dialog=win.OwnedWindows.Cast<Window>().SingleOrDefault(w=>w.IsVisible);
            }
            if (dialog==null) throw new InvalidDataException("UX1 missing confirmation");
            try
            {
                dialog.UpdateLayout();
                require(bin.Calls.Count==before && !Get<Button>("Accept",dialog).IsDefault &&
                    !Get<CheckBox>("Acknowledge",dialog).IsVisible && Get<CheckBox>("Acknowledge",dialog).IsChecked!=true,
                    "UX1 confirmation is explicit and no prechecked consent");
                check(dialog);
                Press(accept?"Accept":"Decline",dialog);
            }
            finally { if (dialog.IsVisible) dialog.Close(); }
            await Task.Delay(25);
            await Wait();
        }
        CandidateRow Row(string path)=>Get<ListBox>("PreviewList").Items.Cast<CandidateRow>().Single(r=>r.File.Path==path);
        WorkItem[] Items(Window dialog)=>Get<ListBox>("Files",dialog).Items.Cast<WorkItem>().ToArray();
        try
        {
            win.Show();
            win.Width=920;
            win.Height=620;
            Get<TextBox>("Target").Text=root;
            Press("StartScan");
            await Wait();
            Press("NavPreview");
            win.UpdateLayout();
            bool entry=win.FindName("CleanSelected") is Button {IsVisible:true,IsEnabled:false,Content:"清理所選"};
            Row(cache).Chosen=true;
            Press("GoReview");
            win.UpdateLayout();
            var workflow=Get<FrameworkElement>("Workflow");
            var top=Get<FrameworkElement>("ReviewPanel").TranslatePoint(new Point(),win).Y;
            var bottom=workflow.TranslatePoint(new Point(0,workflow.ActualHeight),win).Y;
            save("uxReview",win);
            require(entry && top>=bottom,$"UX1 preview cleanup entry and review below navigation (entry={entry}, review={top}, nav={bottom})");
            Press("BackToPreview");
            Press("CleanSelected");
            Press("CancelScan");
            await Wait();
            require(bin.Calls.Count==0 && win.OwnedWindows.Count==0 && Row(cache).Chosen,"UX1 cancel verification leaves selection intact");
            bool refreshed=false;
            await Confirm(1,dialog=>
            {
                refreshed=!Get<TextBlock>("NoticeText").Text.Contains("已取消演練");
                require(Items(dialog).Single().File.Path==cache && Get<Button>("Accept",dialog).Content.ToString()=="確認回收" &&
                    !Get<CheckBox>("ExtraConsent",dialog).IsVisible,"UX1 standard cache requires only the second click");
            },true);
            require(bin.Calls.Single().File.Path==cache,"UX1 ordinary cache receipt");
            Press("NavPreview");
            Row(recent).Chosen=true;
            File.SetLastWriteTimeUtc(recent,DateTime.UtcNow.AddDays(-1));
            Press("CleanSelected");
            await Wait();
            var simulated=Get<SimulationPage>("Simulation");
            var status=Get<TextBlock>("RunStatus",simulated).Text;
            require(refreshed && status.Contains("全部略過") && !status.Contains("保留上次") &&
                simulated.StrategyIndex==2 && !simulated.PrepareCleanup.IsEnabled && bin.Calls.Count==1,
                $"UX1 fresh result after cancellation, all skipped show current reasons ({refreshed}, {status})");
            File.SetLastWriteTimeUtc(recent,DateTime.UtcNow.AddDays(-9));
            var dumps=Enumerable.Range(1,6).Select(i=>Sample("user.dumps",$"application-{i}.dmp",38_891_684,10)).ToArray();
            Press("NavPreview");
            Press("StartScan");
            await Wait();
            foreach (var path in dumps) Row(path).Chosen=true;
            win.UpdateLayout();
            require(Get<TextBlock>("SelectedSize").Text=="222.54 MiB","UX1 six selected CrashDumps files");
            save("uxSelection",win);
            void Dumps(Window dialog)
            {
                var accept=Get<Button>("Accept",dialog);
                require(Items(dialog).Select(i=>i.File.Path).Order().SequenceEqual(dumps) &&
                    Items(dialog).All(i=>i.Detail.Contains("建議保留")) && Get<TextBlock>("Total",dialog).Text=="222.54 MiB" &&
                    Get<TextBlock>("Warning",dialog).Text.Contains("診斷") && Get<TextBlock>("Description",dialog).Text.Contains("7 天") &&
                    accept.IsEnabled && accept.Content.ToString()!.Contains("深度") && accept.Content.ToString()!.Contains("確認回收"),
                    "UX1 explicit deep approval with all six warnings, no other file");
            }
            await Confirm(6,Dumps,false);
            require(bin.Calls.Count==1 && dumps.All(p=>Row(p).Chosen),"UX1 decline retains checks and does not dispatch");
            Row(recent).Chosen=true;
            Row(gpu).Chosen=true;
            Row(cache).Chosen=true;
            File.SetLastWriteTimeUtc(cache,DateTime.UtcNow.AddDays(-41));
            Get<ComboBox>("Categories").SelectedItem="錯誤傾印";
            require(Get<ListBox>("PreviewList").Items.Count==6,"UX1 filter hides three selected files");
            await Confirm(9,dialog=>
            {
                var accept=Get<Button>("Accept",dialog);
                var extra=Get<CheckBox>("ExtraConsent",dialog);
                require(Items(dialog).Select(i=>i.File.Path).Order().SequenceEqual(dumps.Append(recent).Append(gpu).Order()) &&
                    Items(dialog).Single(i=>i.File.Path==recent).Detail.Contains("深度") &&
                    Get<TextBlock>("Description",dialog).Text.Contains("略過 1") &&
                    Get<ListBox>("SkippedFiles",dialog).Items.Count==1,"UX1 filtered selection, skipped change and deep additions");
                require(!accept.IsEnabled && extra.IsVisible && extra.IsChecked!=true,"UX1 special rule still gated");
                extra.IsChecked=true;
                require(accept.IsEnabled,"UX1 explicit extra consent unlocks confirmation");
                save("uxMixed",dialog);
            },false);
            Get<ComboBox>("Categories").SelectedIndex=0;
            Row(recent).Chosen=Row(gpu).Chosen=Row(cache).Chosen=false;
            await Confirm(6,dialog=>{Dumps(dialog);Row(dumps[0]).Chosen=false;},true);
            require(bin.Calls.Count==1,"UX1 selection changed during confirmation prevents dispatch");
            Row(dumps[0]).Chosen=true;
            await Confirm(6,dialog=>{Dumps(dialog);save("uxDumps",dialog);},true);
            require(bin.Calls.Skip(1).Select(i=>i.File.Path).Order().SequenceEqual(dumps) &&
                Get<TextBlock>("Amount",Get<UserControl>("History")).Text=="222.54 MiB" &&
                dumps.All(p=>new FileInfo(p).Length==38_891_684),"UX1 two clicks to six receipts, isolated originals intact");
        }
        finally { win.Close(); }
    }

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
        await QuickChecks(require,click,save);
    }
}
