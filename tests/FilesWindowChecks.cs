using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using LocalSweep;

internal static class FilesWindowChecks
{
    private static IEnumerable<T> Visuals<T>(DependencyObject parent) where T:FrameworkElement
    {
        for (int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++)
        {
            var child=VisualTreeHelper.GetChild(parent,i);
            if (child is T item) yield return item;
            foreach (var nested in Visuals<T>(child)) yield return nested;
        }
    }

    internal static async Task Run(Action<bool,string> require,Action<ButtonBase> click,Action<string,Window> save)
    {
        var bin=new TestBin();
        var win=new MainWindow(new Scanner(),bin);
        var failures=new List<string>();
        void Check(bool ok,string label)
        {
            Console.WriteLine((ok ? "PASS " : "FAIL ")+label);
            if(!ok) failures.Add(label);
        }
        try
        {
            win.Show();
            var page=win.FindName("FilesView") as UserControl ?? throw new InvalidDataException("L10 missing FilesView");
            T Get<T>(string name) where T:FrameworkElement =>
                page.FindName(name) as T ?? throw new InvalidDataException("L10 missing "+name);
            void Press(string name)
            {
                click(Get<Button>(name));
                win.UpdateLayout();
            }
            void Enter(string name,string text)
            {
                Get<TextBox>(name).Text=text;
                win.UpdateLayout();
            }
            string Read(string name)=>Get<TextBlock>(name).Text;
            async Task Wait()
            {
                var input=Get<TextBox>("FileRoot");
                for (int i=0;i<400 && !input.IsEnabled;i++) await Task.Delay(25);
                require(input.IsEnabled,"L10 operation settled");
                await WaitForFilter();
            }
            async Task WaitForFilter()
            {
                for (int i=0;i<400 && Read("LargeStatus").Contains("正在篩選");i++) await Task.Delay(25);
                require(!Read("LargeStatus").Contains("正在篩選"),"PERF filter settled");
                win.UpdateLayout();
            }
            string root=Directory.CreateDirectory(Path.GetFullPath(Path.Combine("artifacts","files-ui",
                Guid.NewGuid().ToString("N")))).FullName;
            string empty=Directory.CreateDirectory(Path.Combine(root,"Empty")).FullName;
            const int mib=1<<20;
            string Seed(string name,int size,byte value)
            {
                string path=Path.Combine(root,name);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                var content=new byte[size];
                if (size>0) content[^1]=value;
                File.WriteAllBytes(path,content);
                return path;
            }
            string first=Seed("Archive.bin",mib,1);
            string second=Seed(@"相片\Copy.bin",mib,1);
            string third=Seed(@"相片\原圖\Image.bin",mib,1);
            string other=Seed(@"影片\Trailer.bin",mib,2);
            Seed(@"文件\Draft.bin",mib/2,3);
            Seed(@"音樂\Demo.bin",mib/2,3);
            Seed("Zero.txt",0,0);
            string[] Snapshot()=>Directory.GetFiles(root,"*",SearchOption.AllDirectories).Order().Select(path=>
                $"{path}|{File.GetCreationTimeUtc(path).Ticks}|{File.GetLastWriteTimeUtc(path).Ticks}|"+
                Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path)))).ToArray();
            var before=Snapshot();
            var target=(TextBox)win.FindName("Target");
            target.Text=root;
            click((Button)win.FindName("NavFiles"));
            win.UpdateLayout();
            var large=Get<ListBox>("LargeList");
            var groups=Get<ListBox>("GroupList");
            var copies=Get<ListBox>("CopyList");
            Check(large.SelectionMode==SelectionMode.Extended && copies.SelectionMode==SelectionMode.Extended,
                "analyze.open both result lists support Ctrl and Shift multiselection");
            Check(page.FindName("OpenFiles") is Button { IsVisible:true, IsEnabled:false } &&
                page.FindName("RevealFiles") is Button { IsVisible:true, IsEnabled:false },
                "analyze.open no selection leaves both explicit actions visible but disabled");
            Check(page.FindName("PreviewFile") is Button { IsVisible:true, IsEnabled:false },
                "analyze.preview no selection cannot trigger a text preview");
            require(page.IsVisible && Get<TextBox>("FileRoot").Text==root && large.Items.Count==0 &&
                !Get<Button>("FindCopies").IsEnabled,"L10 initial suggestion only, no implicit analysis");
            Press("ScanFiles");
            require(page.FindName("LiveList") is ListBox {IsVisible:true} &&
                page.FindName("DirectorySort") is ComboBox {IsEnabled:true,IsVisible:true},
                "A2.01 scanning opens a sortable current-layer preview");
            Press("CancelFiles");
            await Wait();
            require(Read("FileStatus").Contains("取消") && large.Items.Count==0 && !Get<Button>("FindCopies").IsEnabled,
                "L10 immediate cancellation cannot publish");
            Enter("LargeMin","1");
            Press("ScanFiles");
            await Wait();
            require(large.IsVisible && large.Items.Count==4 && Read("FileStatus").Contains("5 MiB"),
                "L10 inclusive 1 MiB, exact recursive size");
            require(Read("ActionStatus").Contains("開啟或定位 20") && Read("ActionStatus").Contains("核對回收 128"),
                "A3.1 the empty-selection hint distinguishes the two batch limits");
            Check(Read("LargeStatus").Contains("4 MiB") && Read("LargeStatus").Contains("最大") &&
                Read("LargeStatus").Contains("可核對"),"UX1 large summary uses filtered bytes, largest and reviewable files");
            require(page.FindName("OverviewTab") is Button {IsVisible:true,IsEnabled:true} &&
                page.FindName("OverviewSummary") is TextBlock {IsVisible:true} summary &&
                summary.Text.Contains("其他") && summary.Text.Contains("5 MiB"),
                "A1.01 scan automatically shows main source and access to overview");
            Press("OverviewTab");
            require(Get<ListBox>("OverviewList").Items.Count==1 && !Get<Button>("ReviewSelected").IsVisible &&
                !Get<Button>("OpenFiles").IsVisible && !Get<Button>("PreviewFile").IsVisible,
                "A1.04 overview has one source and no file operation");
            Press("LargeTab");
            Enter("PathQuery","Archive");
            Enter("PathQuery","Trailer");
            Enter("PathQuery",@"相片\原圖");
            require(large.Items.Count==0 && Read("LargeStatus").Contains("正在篩選"),
                "PERF typing yields to UI before publishing results");
            await WaitForFilter();
            var row=Visuals<TextBlock>(large).Select(t=>t.Text).ToArray();
            require(large.Items.Count==1 && row.Contains(third) && row.Contains("1 MiB") &&
                row.Any(s=>s.Contains(File.GetLastWriteTime(third).ToString("yyyy/MM/dd HH:mm:ss"))),
                "L10 full path search, size and local time visible");
            Enter("PathQuery","");
            Enter("LargeMin","-1");
            require(large.Items.Count==0 && Read("LargeStatus").Contains("整數"),"L10 invalid minimum clears stale results");
            Enter("LargeMin","0");
            await WaitForFilter();
            require(large.Items.Count==7,"L10 zero threshold includes empty files");
            Enter("PathQuery","Trailer");
            click((Button)win.FindName("NavHome"));
            click((Button)win.FindName("NavFiles"));
            await WaitForFilter();
            require(large.Items.Count==1 && Visuals<TextBlock>(large).Any(t=>t.Text==other),
                "PERF returning resumes the newest filter only");
            Enter("PathQuery","");
            await WaitForFilter();
            require(large.Items.Count==7,"PERF clearing a filter returns all seven rows");
            save("large10",win);
            Enter("PathQuery","Trailer");
            Press("DupeTab");
            Press("FindCopies");
            Press("CancelFiles");
            for (int i=0;i<400 && !Get<TextBox>("FileRoot").IsEnabled;i++) await Task.Delay(25);
            Press("LargeTab");
            await win.Dispatcher.InvokeAsync(win.UpdateLayout,System.Windows.Threading.DispatcherPriority.ContextIdle);
            for (int i=0;i<100 && Read("LargeStatus").Contains("正在篩選");i++) await Task.Delay(25);
            require(large.Items.Count==1 && ((IndexedFile)large.Items[0]).Path==other &&
                !Read("LargeStatus").Contains("正在篩選"),"PERF canceling duplicate scan preserves pending path filter");
            Enter("PathQuery","");
            await WaitForFilter();
            Press("DupeTab");
            Enter("DupeMin","1");
            require(groups.Items.Count==0 && Read("DupeNote").Contains("讀取"),"F10 no comparison until explicit action");
            Press("FindCopies");
            Press("CancelFiles");
            await Wait();
            require(groups.Items.Count==0 && Read("DupeStatus").Contains("取消") && large.Items.Count==7,
                "F10 cancellation publishes no partial comparison and keeps the index");
            Press("FindCopies");
            await Wait();
            var paths=Visuals<TextBlock>(copies).Select(t=>t.Text).ToHashSet();
            require(groups.Items.Count==1 && copies.Items.Count==3 && paths.Contains(first) && paths.Contains(second) &&
                paths.Contains(third) && !paths.Contains(other) && Read("DupeStatus").Contains("2 MiB"),
                "F10 exact copies and redundant bytes, distinct last byte rejected");
            Enter("DupeMin","999999999999999");
            require(!Get<Button>("FindCopies").IsEnabled && groups.Items.Count==0 && copies.Items.Count==0,
                "F10 threshold overflow rejected, old comparison invalidated");
            Press("LargeTab");
            large.SelectedItem=large.Items.Cast<IndexedFile>().Single(f=>f.Path==third);
            require(((FilesPage)page).ReviewedTarget==null && !Get<Button>("ReviewSelected").IsEnabled,
                "D19 threshold edit cannot release a known duplicate through large files");
            Press("DupeTab");
            Enter("DupeMin","0");
            Press("FindCopies");
            await Wait();
            require(groups.Items.Count==2 && Read("DupeStatus").Contains("2.5 MiB"),"F10 lower threshold includes other group");
            var firstGroup=groups.SelectedItem;
            copies.SelectedIndex=0;
            require(!Get<Button>("ReviewSelected").IsEnabled,"D19 no review before keeper is chosen");
            Press("KeepCopy");
            require(!Get<Button>("ReviewSelected").IsEnabled,"D19 cannot review the keeper");
            copies.SelectedIndex=1;
            require(Get<Button>("ReviewSelected").IsEnabled,"D19 another copy can be reviewed");
            groups.SelectedIndex=1;
            copies.SelectedIndex=0;
            require(firstGroup!=groups.SelectedItem && copies.Items.Count==2 && !Get<Button>("ReviewSelected").IsEnabled,
                "D19 each group has its own choice");
            groups.SelectedIndex=0;
            copies.SelectedIndex=1;
            require(Get<Button>("ReviewSelected").IsEnabled,"D19 group retains its own keeper");
            Enter("PreferFolder",Path.GetDirectoryName(third)!);
            Press("PreferCopies");
            copies.SelectedItem=copies.Items.Cast<IndexedFile>().Single(f=>f.Path==third);
            require(!Get<Button>("ReviewSelected").IsEnabled && Read("Keeper").Contains(third),
                "D19 prefer the only matching file in a folder");
            var filesPage=(FilesPage)page;
            require(filesPage.ReviewedTarget==null,"D19 keeper cannot be dispatched programmatically");
            copies.SelectedItem=copies.Items.Cast<IndexedFile>().Single(f=>f.Path==first);
            require(filesPage.ReviewedTarget is { } pair && pair.Path==first && pair.Reason.Contains(third),
                "D19 review contains both paths");
            require(filesPage.TryReviewedPath(first,out var actual) && actual?.Reason.Contains(third)==true &&
                filesPage.TryReviewedPath(third,out var protectedCopy) && protectedCopy==null &&
                filesPage.TryReviewedPath(Path.GetDirectoryName(third)!,out var parentTarget) && parentTarget==null &&
                !filesPage.TryReviewedPath(other,out _),
                "D19 cross-page review protects the keeper and its parent without blocking unrelated files");
            Press("LargeTab");
            large.SelectedItem=large.Items.Cast<IndexedFile>().Single(f=>f.Path==third);
            require(filesPage.ReviewedTarget==null && !Get<Button>("ReviewSelected").IsEnabled,
                "D19 large-file tab cannot bypass the keeper");
            Enter("PathQuery",first);
            await WaitForFilter();
            large.SelectedIndex=0;
            require(large.Items.Count==1 && filesPage.ReviewedTarget?.Path==first &&
                Get<Button>("ReviewSelected").IsEnabled && Read("LargeStatus").Contains("已知重複檔 1 個") &&
                !Read("LargeStatus").Contains("請至重複檔案核對"),
                "UX1 filtered duplicate remains reviewable here once its keeper is chosen");
            Enter("PathQuery","");
            await WaitForFilter();
            Press("DupeTab");
            save("duplicates10",win);
            groups.SelectedIndex=1;
            win.UpdateLayout();
            require(copies.Items.Count==2 && Visuals<TextBlock>(copies).Any(t=>t.Text.EndsWith("Draft.bin")),
                "F10 selecting second group updates paths");

            Press("MapTab");
            var map=Get<Canvas>("MapCanvas");
            var list=Get<ListBox>("MapList");
            Button Tile(string path)=>map.Children.OfType<Button>().Single(t=>t.Tag is Usage u && u.Path==path);
            string photos=Path.Combine(root,"相片");
            double Area(Button tile)=>tile.Width*tile.Height;
            require(map.IsVisible && list.Items.Count==7 && map.Children.Count==5 &&
                Math.Abs(Area(Tile(photos))/Area(Tile(first))-2)<.001 &&
                Math.Abs(map.Children.OfType<Button>().Sum(Area)/(map.ActualWidth*map.ActualHeight)-1)<.001,
                "V10 sibling tiles proportional, zero-sized entries in list only");
            save("map10",win);
            require(Visuals<CheckBox>(list).Any() && page.FindName("ReviewBatch") is Button { IsVisible:true,IsEnabled:false },
                "A3.1 map has unselected file and folder checkboxes and a distinct review action");
            click(Tile(first));
            win.UpdateLayout();
            require(Read("MapPath")==root && list.SelectedItem!=null && !Get<Button>("MapBack").IsEnabled,
                "V10 direct file inspects in place");
            click(Tile(photos));
            win.UpdateLayout();
            require(Read("MapPath")==photos && list.Items.Count==2 && map.Children.Count==2 &&
                map.Children.OfType<Button>().All(t=>t.Tag is Usage {Size:mib}),
                "V10 drill includes direct file and nested folder exactly once");
            win.Width=win.MinWidth;
            win.Height=win.MinHeight;
            win.UpdateLayout();
            require(map.ActualHeight>0 && list.ActualHeight>0 && Get<Button>("MapBack").IsVisible,
                "V10 compact layout keeps map, list and back action");
            save("mapCompact10",win);
            Press("MapBack");
            require(Read("MapPath")==root && list.Items.Count==7,"V10 back to snapshot root");
            Press("LargeTab");
            Enter("PathQuery","Archive");
            Enter("FileRoot",empty);
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ContextIdle);
            require(large.Items.Count==0 && Read("LargeStatus").Contains("掃描後"),
                "PERF root change discards even a queued search");
            Press("MapTab");
            require(list.Items.Count==0 && map.Children.Count==0 && groups.Items.Count==0 && large.Items.Count==0,
                "L10 F10 V10 a changed path invalidates every pane");
            Press("ScanFiles");
            await Wait();
            require(Read("FileStatus").Contains("0 B") && Get<TextBlock>("MapEmpty").IsVisible &&
                !Get<Button>("FindCopies").IsEnabled,"V10 readable empty folder has no misleading tiles");
            Enter("FileRoot","relative");
            Press("ScanFiles");
            await Wait();
            require(Read("FileStatus").Contains("本機") && !Get<Button>("FindCopies").IsEnabled,
                "L10 invalid root explains how to recover");
            Enter("FileRoot",root);
            Press("ScanFiles");
            click((Button)win.FindName("NavHome"));
            Check(filesPage.IsReading && !Get<Button>("CancelFiles").IsVisible &&
                win.FilesNavLabel.Text.Contains("掃描") && !win.AppsView.Confirm.IsEnabled &&
                !win.NavMaintenance.IsEnabled,"UX1 background scan is visible and blocks write actions");
            await Wait();
            Check(!page.IsVisible && !filesPage.IsReading && win.AppsView.Confirm.IsEnabled &&
                win.NavMaintenance.IsEnabled,"UX1 completion leaves navigation alone and releases write actions");
            click((Button)win.FindName("NavFiles"));
            win.UpdateLayout();
            Check(Read("FileStatus").Contains("5 MiB") && map.Children.Count==5 &&
                target.Text==root && bin.Calls.Count==0 && before.SequenceEqual(Snapshot()),
                "UX1 navigation retains scan, analysis keeps main target and files intact");
            Press("LargeTab");
            Enter("PathQuery","");
            Press("Protection");
            var roots=Get<ComboBox>("NoReadRoots");
            roots.Text=photos;
            Press("Protect");
            try
            {
                Press("ScanFiles");
                await Wait();
                require(ProtectedPaths.NoRead(third) && large.Items.Count==5 && filesPage.ReviewedTarget==null,
                    "C19 no-read folder UI applies to the new inventory");
                roots.SelectedItem=photos;
                Press("Unprotect");
                require(large.Items.Count==0 && !ProtectedPaths.NoRead(third),
                    "C19 lifting a manual block invalidates all stale rows");
            }
            finally { ProtectedPaths.RemoveNoRead(photos); }
            await DuplicateGuardChecks.Threshold(photos,third,second,(name,ok)=>require(ok,name));

            var keeperA=Seed(@"Batch\Keep\a.bin",128,1);
            var keeperB=Seed(@"Batch\Keep\b.bin",64,2);
            var copyA=Seed(@"Batch\CopyA.bin",128,1);
            var copyB=Seed(@"Batch\CopyB.bin",64,2);
            var excluded=Seed(@"Batch\Excluded.bin",64,2);
            Seed(@"Batch\Display.vhdx",16,2);
            var batch=Path.Combine(root,"Batch");
            Enter("FileRoot",batch);
            Press("DupeTab");
            Enter("DupeMin","0");
            bool earlyUnlock=false;
            void CheckUnlock(object sender,DependencyPropertyChangedEventArgs args)
            {
                if((bool)args.NewValue && groups.Items.Count!=2) earlyUnlock=true;
            }
            filesPage.FileRoot.IsEnabledChanged+=CheckUnlock;
            Press("ScanFiles");
            click(win.NavHome);
            await Wait();
            filesPage.FileRoot.IsEnabledChanged-=CheckUnlock;
            Check(!earlyUnlock && !page.IsVisible && groups.Items.Count==2 && Read("DupeStatus").Contains("256 B"),
                "UX1 one duplicate scan continues through byte comparison without an unlock or navigation");
            Check(Read("DupeStatus").Contains("僅盤點 1"),"UX1 duplicate summary counts metadata-only exclusions");
            click(win.NavFiles);
            win.UpdateLayout();
            bool phaseCanceled=false;
            void CancelCompare(string phase)
            {
                if(!phase.Contains("比對")) return;
                phaseCanceled=filesPage.IsReading && !win.NavMaintenance.IsEnabled;
                Press("CancelFiles");
            }
            filesPage.ActivityChanged+=CancelCompare;
            Press("ScanFiles");
            await Wait();
            filesPage.ActivityChanged-=CancelCompare;
            Check(phaseCanceled && groups.Items.Count==0 && Read("DupeStatus").Contains("取消") && large.Items.Count==6,
                "UX1 explicit cancellation at phase boundary retains only the finished inventory");
            // Independently exercise the existing inventory and comparison entry points.
            Press("LargeTab");
            Press("ScanFiles");
            await Wait();
            Check(Read("LargeStatus").Contains("可核對 5") && Read("LargeStatus").Contains("略過 1"),
                "UX1 inventory-only models and disks are excluded from reviewable count");
            Press("DupeTab");
            Press("FindCopies");
            await Wait();
            if(groups.Items.Count==2)
            {
                click(win.NavPreview);
                var add=win.Dispatcher.InvokeAsync(()=>
                {
                    var dialog=win.OwnedWindows.OfType<ExclusionsWindow>().Single();
                    try {dialog.PathInput.Text=excluded;click(dialog.AddPath);}
                    finally {dialog.Close();}
                },System.Windows.Threading.DispatcherPriority.ContextIdle);
                click(win.ManageExclusions);
                await add;
                click(win.NavFiles);
                win.UpdateLayout();
                Enter("PreferFolder",batch);
                Press("PreferCopies");
                Check(filesPage.ReviewedCopies.Length==0 && !filesPage.ReviewCopies.IsEnabled,
                    "UX1 ambiguous preference never picks a keeper automatically");
                Enter("PreferFolder",Path.GetDirectoryName(keeperA)!);
                Press("PreferCopies");
                Check(Read("DupeStatus").Contains("2 組") && Read("DupeStatus").Contains("256 B"),
                    "UX1 folder preference keeps duplicate totals visible");
                Check(filesPage.TryReviewedPath(keeperA,out var keep) && keep==null &&
                    filesPage.TryReviewedPath(batch,out var ancestor) && ancestor==null &&
                    filesPage.TryReviewedPath(excluded,out var blocked) && blocked==null,
                    "UX1 keepers, ancestors and user exclusions remain protected");
                Check(page.FindName("ReviewCopies") is Button {IsEnabled:true,IsVisible:true},
                    "UX1 multiple copies can enter review together");
                if(page.FindName("ReviewCopies") is Button {IsEnabled:true} review)
                {
                    var inspect=win.Dispatcher.InvokeAsync(async ()=>
                    {
                        var dialog=win.OwnedWindows.OfType<ExtendedWindow>().Single();
                        try
                        {
                            for(int i=0;i<400 && !dialog.CloseAction.IsEnabled;i++) await Task.Delay(25);
                            dialog.UpdateLayout();
                            var shown=new List<string>();
                            foreach(var item in dialog.Results.Items)
                            {
                                dialog.Results.SelectedItem=item;
                                shown.Add(dialog.Detail.Text.Split('\n')[0]);
                            }
                            Check(shown.Order().SequenceEqual(new[]{copyA,copyB}.Order()) && !dialog.Review.IsEnabled,
                                "UX1 review receives two unselected copies, no excluded files or keepers");
                            save("batchPreview",dialog);
                        }
                        finally {dialog.Close();}
                    },System.Windows.Threading.DispatcherPriority.ContextIdle);
                    click(review);
                    await await inspect;
                }
                Check(filesPage.TryReviewedPath(copyA,out var a) && a?.VerifyPair!=null &&
                    a.VerifyPair(copyA,default) && !a.VerifyPair(copyB,default),
                    "UX1 proof bound to one matching copy");
                filesPage.TryReviewedPath(copyB,out var b);
                if(a!=null && b!=null)
                {
                    var proofA=ScopeProof.Capture(a,new(),default);
                    var proofB=ScopeProof.Capture(b,new(),default);
                    File.AppendAllText(keeperA,"edited");
                    Check(!proofA.At(copyA,true) && proofB.At(copyB,true) && File.Exists(keeperB) && bin.Calls.Count==0,
                        "UX1 changed keeper invalidates exactly its own proof, no recycling");
                }
                else Check(false,"UX1 two independent copy proofs");
                save("batchCopies",win);
                Press("FindCopies");
                click(win.NavPreview);
                await Wait();
                Check(groups.Items.Count==1 && !page.IsVisible,"UX1 explicit comparison retains surviving group in background");
                click(win.NavFiles);
                win.UpdateLayout();
            }
            else Check(false,"UX1 multi-group review requires duplicate scan results");
            var many=Seed(@"Many\Keep\original.bin",8,12);
            for(int i=0;i<130;i++) Seed($@"Many\copy{i:D3}.bin",8,12);
            Enter("FileRoot",Path.Combine(root,"Many"));
            Press("ScanFiles");
            await Wait();
            Enter("PreferFolder",Path.GetDirectoryName(many)!);
            Press("PreferCopies");
            var batchItems=filesPage.ReviewedCopies;
            Check(batchItems.Length==128 && batchItems.All(t=>t.Path!=many && t.VerifyPair!=null) &&
                Read("BatchStatus").Contains("略過 2") && Read("BatchStatus").Contains("128"),
                "UX1 review caps 130 copies at 128 and reports skipped copies");
            Enter("DupeMin","1");
            Check(!filesPage.ReviewCopies.IsEnabled && filesPage.ReviewedCopies.Length==0 &&
                filesPage.TryReviewedPath(many,out var held) && held==null,
                "UX1 changed threshold invalidates all approvals while keeping protection");
            Press("ScanFiles");
            Enter("FileRoot",empty);
            await Wait();
            Check(groups.Items.Count==0 && large.Items.Count==0 && !Read("FileStatus").Contains("取消") &&
                !Read("FileStatus").Contains("已掃描"),"UX1 invalidated request cannot publish progress or cancellation");
            await AnalysisFileActionsChecks.Run(win,Check,click,save,Wait);
            await AnalysisBatchChecks.Run(win,bin,require,click,save,Wait);
            if(Get<Button>("Protect").IsVisible) Press("Protection");
            var user=Path.Combine(root,"Synthetic");
            var downloads=Path.Combine(user,"Moved");
            filesPage.OverviewRoots=new RuleRoots(Path.Combine(user,@"AppData\Local"),Path.Combine(user,@"AppData\Roaming"),
                user,Path.Combine(user,"Windows"),Path.Combine(user,"ProgramData")){DownloadsPath=()=>downloads};
            Seed(@"Synthetic\AppData\Local\Docker\wsl\data\ext4.vhdx",8192,1);
            Seed(@"Synthetic\AppData\Local\app.bin",2048,2);
            var download=Seed(@"Synthetic\Moved\old.zip",3072,3);
            File.SetCreationTimeUtc(download,DateTime.UtcNow.AddDays(-91));
            File.SetLastWriteTimeUtc(download,DateTime.UtcNow.AddDays(-91));
            Seed(@"Synthetic\models\local.gguf",1024,4);
            Seed(@"Synthetic\other.txt",1024,5);
            Seed(@"Synthetic\OneDrive\skip.txt",10,6);
            Enter("FileRoot",user);
            Press("ScanFiles");
            click(win.NavHome);
            await Wait();
            click(win.NavFiles);
            win.UpdateLayout();
            require(Read("OverviewSummary").Contains("Docker") && Read("FileStatus").Contains("部分結果"),
                "A1.07 background scan keeps partial and largest source "+Read("FileStatus")+" "+Read("OverviewSummary"));
            Press("OverviewTab");
            var sources=Get<ListBox>("OverviewList");
            var details=Get<ListBox>("OverviewFiles");
            require(sources.Items.Count==5 && sources.Items.Cast<OverviewSource>().Sum(x=>x.Bytes)==15360 &&
                Read("OverviewNote").Contains("略過") && Read("OverviewNote").Contains("15 KiB"),
                "A1.01 five sources and exact partial amount, no sync item");
            save("spaceOverviewCompact",win);
            win.Width=1160;
            win.Height=810;
            win.UpdateLayout();
            save("spaceOverview",win);
            Button InspectSource(SpaceKind kind)
            {
                var item=sources.Items.Cast<OverviewSource>().Single(s=>s.Kind==kind);
                sources.ScrollIntoView(item);
                win.UpdateLayout();
                return Visuals<Button>(sources).Single(b=>b.DataContext==item);
            }
            require(!InspectSource(SpaceKind.Disk).IsEnabled && !InspectSource(SpaceKind.Model).IsEnabled &&
                filesPage.ReviewedTarget==null && filesPage.ReviewedCopies.Length==0,
                "A1.04 disks and models cannot enter review or details");
            click(InspectSource(SpaceKind.Download));
            for(int i=0;i<200 && details.Items.Count==0;i++) await Task.Delay(15);
            win.UpdateLayout();
            require(details.IsVisible && details.Items.Count==1 && ((IndexedFile)details.Items[0]).Path==download &&
                Read("OverviewDetailNote").Contains("3 KiB") && bin.Calls.Count==0,
                "A1.08 mouse opens matching read-only download details");
            save("spaceDetails",win);
            var newlyExcluded=new Exclusions();
            newlyExcluded.Add(download);
            filesPage.Activate(user,newlyExcluded);
            win.UpdateLayout();
            require(!details.IsVisible && details.Items.Count==0,"A1.05 changing exclusions clears old details");
            click(InspectSource(SpaceKind.Download));
            for(int i=0;i<200 && !Read("OverviewDetailNote").Contains("隱藏");i++) await Task.Delay(15);
            require(details.Items.Count==0 && Read("OverviewDetailNote").Contains("隱藏"),
                "A1.05 excluded download not shown after reentry");
            Press("OverviewBack");
            var originalLoad=filesPage.LoadDetails;
            var delayed=new TaskCompletionSource<IndexedFile[]>();
            filesPage.Activate(user,new Exclusions());
            IndexedFile[] pendingRows=[];
            filesPage.LoadDetails=(source,excluded,token)=>
            {
                pendingRows=source.Details(excluded,token);
                return delayed.Task;
            };
            click(InspectSource(SpaceKind.Download));
            filesPage.Activate(user,newlyExcluded);
            filesPage.LoadDetails=originalLoad;
            click(InspectSource(SpaceKind.Download));
            for(int i=0;i<200 && !Read("OverviewDetailNote").Contains("隱藏");i++) await Task.Delay(15);
            require(pendingRows.Length==1 && Read("OverviewDetailNote").Contains("隱藏"),
                "A1.05 newer excluded result completes before stale detail");
            delayed.SetResult(pendingRows);
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
            require(details.Items.Count==0 && Read("OverviewDetailNote").Contains("隱藏"),
                "A1.05 late detail cannot overwrite newer exclusions");
            Press("OverviewBack");
            Press("OverviewMap");
            require(Read("MapPath")==user && Read("MapTotal")=="15 KiB","A1.08 overview opens the whole map");
            Press("OverviewTab");
            var hidden=Path.Combine(user,"Hidden");
            Seed(@"Synthetic\Hidden\OneDrive\only.txt",1,0);
            Enter("FileRoot",hidden);
            Press("ScanFiles");
            await Wait();
            require(sources.Items.Count==0 && Read("OverviewNote").Contains("無法確認") &&
                !Read("OverviewNote").Contains("0 B"),"A1.06 skipped-only root not shown as empty");
            Enter("FileRoot",empty);
            Press("ScanFiles");
            await Wait();
            require(sources.Items.Count==0 && Read("OverviewNote").Contains("0 B"),
                "A1.06 readable empty shows zero");
            Press("ScanFiles");
            Press("CancelFiles");
            await Wait();
            require(sources.Items.Count==0 && !Get<TextBlock>("OverviewSummary").IsVisible &&
                Read("FileStatus").Contains("取消"),"A1.07 cancel invalidates overview");
            // Hold enumeration after a known prefix: the UI must display real rows before completion.
            var liveRoot=Path.Combine(root,"Live");
            var childA=Seed(@"Live\Alpha\A.txt",5,1);
            Seed(@"Live\beta\B.txt",19,2);
            var topFile=Seed(@"Live\solo.txt",11,3);
            Seed(@"Live\missing\denied.txt",51,4);
            Seed(@"Live\OneDrive\cloud.txt",42,5);
            Seed(@"Live\Alpha\deep\data.txt",7,6);
            Seed(@"Live\Zero.txt",0,0);
            using var firstLayer=new ManualResetEventSlim();
            using var advance=new ManualResetEventSlim();
            using var reached=new ManualResetEventSlim();
            using var resume=new ManualResetEventSlim();
            IEnumerable<FileSystemInfo> Paced(DirectoryInfo dir)
            {
                if(dir.Name=="missing") throw new UnauthorizedAccessException();
                foreach(var entry in dir.EnumerateFileSystemInfos().OrderBy(x=>x.Name=="OneDrive")
                    .ThenBy(x=>x.Name,StringComparer.Ordinal))
                    yield return entry;
                if(dir.FullName==liveRoot)
                {
                    firstLayer.Set();
                    if(!advance.Wait(TimeSpan.FromSeconds(15))) throw new TimeoutException("Root wait timed out");
                }
                if(dir.Name=="deep")
                {
                    reached.Set();
                    if(!resume.Wait(TimeSpan.FromSeconds(15))) throw new TimeoutException("Preview wait timed out");
                }
            }
            async Task Expect(Func<bool> condition,string label)
            {
                for(int i=0;i<250 && !condition();i++) await Task.Delay(20);
                win.UpdateLayout();
                require(condition(),label);
            }
            var live=Get<ListBox>("LiveList");
            var sort=Get<ComboBox>("DirectorySort");
            var only=Get<CheckBox>("OnlyFolders");
            var query=Get<TextBox>("DirectorySearch");
            string[] LiveNames()=>live.Items.Cast<Usage>().Select(x=>x.Name).ToArray();
            string[] MapNames()=>list.Items.Cast<Treemap.Entry>().Select(x=>x.Item.Name).ToArray();
            filesPage.ReadDirectory=Paced;
            Enter("FileRoot",liveRoot);
            Press("ScanFiles");
            try
            {
                await Expect(()=>firstLayer.IsSet && LiveNames().Contains("solo.txt") &&
                    !LiveNames().Contains("missing") && Read("LiveStatus").Contains("11 B"),
                    "A2.01 first update shows known bytes before reading subfolders");
                click(win.NavHome);
                click(win.NavFiles);
                await Expect(()=>Read("LiveStatus").Contains("略過 1") && Read("LiveStatus").Contains("讀取失敗 0"),
                    "A2.01 last skip visible on return before enumeration resumes");
                advance.Set();
                await Expect(()=>reached.IsSet && live.IsVisible && live.Items.Count==5 &&
                    Read("LiveStatus").Contains("讀取失敗 1"),"A2.01 live progress shows failure during a held scan");
                require(LiveNames().Take(3).SequenceEqual(["beta","Alpha","solo.txt"]) &&
                    live.Items.Cast<Usage>().Single(x=>x.Name=="Alpha").Size==12 &&
                    live.Items.Cast<Usage>().Single(x=>x.Name=="missing").Status=="unavailable" &&
                    !LiveNames().Contains("OneDrive") && !filesPage.ReviewSelected.IsVisible &&
                    !filesPage.OpenFiles.IsVisible && filesPage.ReviewedTarget==null && bin.Calls.Count==0,
                    "A2.05 no double count, unavailable folder distinct, no actions or cloud rows");
                require(Read("FileStatus").Contains("正在掃描") && !Read("FileStatus").Contains("讀取失敗") &&
                    Read("LiveStatus").Contains("42 B") && Read("LiveStatus").Contains("略過 1"),
                    "A2.01 scan progress has a single consistent count source");
                save("liveResults",win);
                click(win.NavHome);
                require(filesPage.IsReading && !live.IsVisible,"A2.04 leaving keeps live scan active");
                click(win.NavFiles);
                win.UpdateLayout();
                require(live.IsVisible && sort.IsEnabled && query.IsEnabled && only.IsEnabled,
                    "A2.04 returning restores live controls");
                sort.SelectedIndex=2;
                await Expect(()=>LiveNames().FirstOrDefault()=="Alpha","A2.02 name sort during scan");
                Check(LiveNames().SequenceEqual(["Alpha","beta","missing","solo.txt","Zero.txt"]),
                    "A2.02 sort every available name even if its size is unknown");
                var readPreview=filesPage.ReadPreview;
                var oldFrame=new TaskCompletionSource<DirectoryPreview.Frame?>();
                DirectoryPreview.Frame? waiting=null;
                filesPage.ReadPreview=(source,filter,version,token)=>
                {
                    waiting=source.Snapshot(filter,version,token);
                    return oldFrame.Task;
                };
                query.Text="solo";
                await Expect(()=>waiting?.Rows is [{Name:"solo.txt"}],"A2.04 old query paused before publication");
                filesPage.ReadPreview=readPreview;
                only.IsChecked=true;
                query.Text="BETA";
                oldFrame.SetResult(waiting);
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
                require(!LiveNames().Contains("solo.txt"),"A2.04 stale frame discarded on query change");
                query.Text="solo";
                query.Text="BETA";
                query.Text="alp";
                await Expect(()=>LiveNames().SequenceEqual(["Alpha"]),"A2.03 latest live query wins");
                await Task.Delay(320);
                require(LiveNames().SequenceEqual(["Alpha"]),"A2.04 delayed tick cannot restore old results");
                query.Text="not-found";
                await Expect(()=>live.Items.Count==0 && Read("LiveStatus").Contains("沒有符合"),
                    "A2.03 explicit no match while scanning");
                query.Text="";
                sort.SelectedIndex=1;
                await Expect(()=>LiveNames().SequenceEqual(["Alpha","beta","missing"]),
                    "A2.02 ascending folders with unknown size last");
            }
            finally { advance.Set(); resume.Set(); }
            await Wait();
            require(Get<DockPanel>("MapPane").IsVisible,"A2.03 active live query leads to filtered map");
            Press("MapTab");
            await Expect(()=>MapNames().SequenceEqual(["Alpha","beta","missing"]) &&
                Read("MapTotal")=="42 B","A2.03 same filter on final full-scope map");
            require(!live.IsVisible && live.Items.Count==0 && map.Children.Count==3 &&
                Read("FileStatus").Contains("讀取失敗 1"),"A2.01 completed scan clears preview and keeps error count");
            save("directoryFilter",win);
            win.Width=win.MinWidth;
            win.Height=win.MinHeight;
            win.UpdateLayout();
            require(query.ActualWidth>0 && only.IsVisible && list.ActualHeight>0 && sort.IsVisible,
                "A2.03 narrow window keeps controls and list");
            save("directoryCompact",win);
            win.Width=1160;
            win.Height=810;
            win.UpdateLayout();
            click(Tile(topFile));
            win.UpdateLayout();
            require(list.SelectedItem is Treemap.Entry chosen && chosen.Item.Path==topFile &&
                only.IsChecked==false && query.Text=="","A2.03 locate clears filter and selects hidden file");
            query.Text="solo";
            query.Text="alpha";
            query.Text="beta";
            await Expect(()=>MapNames().SequenceEqual(["beta"]),"A2.03 name filter on completed layer");
            click(Tile(Path.GetDirectoryName(childA)!));
            win.UpdateLayout();
            require(query.Text=="" && Read("MapPath")==Path.GetDirectoryName(childA) &&
                MapNames().Order().SequenceEqual(new[]{"A.txt","deep"}.Order()),"A2.03 drill resets filter");
            Press("MapBack");
            query.Text="none";
            await Expect(()=>list.Items.Count==0 && Read("MapHint").Contains("沒有符合"),
                "A2.03 completed no match explains recovery");
            Press("ClearDirectoryQuery");
            require(list.Items.Count==5 && map.Children.Count==3,"A2.03 clear restores rows without rescanning");
            Check(MapNames().SequenceEqual(["beta","Alpha","solo.txt","Zero.txt","missing"]),
                "A2.02 completed default size sort keeps unknown below zero");
            sort.SelectedIndex=2;
            await Expect(()=>MapNames().FirstOrDefault()=="Alpha","A2.02 finished layer responds to name sort");
            Check(MapNames().SequenceEqual(["Alpha","beta","missing","solo.txt","Zero.txt"]),
                "A2.02 final layer name ordering matches live layer");
            reached.Reset();
            resume.Reset();
            Press("OverviewTab");
            Press("ScanFiles");
            try
            {
                await Expect(()=>reached.IsSet && live.IsVisible && live.Items.Count>0,"A2.01 preview from overview");
                query.Text="Alpha";
                Press("CancelFiles");
                require(!query.IsEnabled && live.Items.Count==0,"A2.04 cancel locks query before blocked read returns");
            }
            finally { resume.Set(); }
            await Wait();
            await Task.Delay(320);
            require(!live.IsVisible && live.Items.Count==0 && list.Items.Count==0 && sources.Items.Count==0 &&
                Read("FileStatus").Contains("取消"),"A2.04 cancellation rejects pending query and progress");
            foreach(string tab in new[]{"MapTab","DupeTab"})
            {
                Press(tab);
                Press("ScanFiles");
                require(live.IsVisible && sort.IsVisible && !filesPage.ReviewCopies.IsVisible,
                    "A2.01 shared preview from "+tab);
                Press("CancelFiles");
                await Wait();
            }
            // Isolate the large list from disk I/O. The real scan is held, only the frame provider changes.
            var originalPreview=filesPage.ReadPreview;
            var simulated=new DirectoryPreview();
            for(int i=0;i<50000;i++) simulated.AddFile(-1,$@"C:\Example\row{i:D5}",i);
            simulated.Coverage(-1,false,"partial",3,2);
            reached.Reset();
            resume.Reset();
            filesPage.ReadPreview=(_,filter,previous,token)=>originalPreview(simulated,filter,previous,token);
            Press("LargeTab");
            Press("ScanFiles");
            try
            {
                await Expect(()=>reached.IsSet && live.Items.Count==100 && Read("LiveStatus").Contains("讀取失敗 2"),
                    "A2.01 synthetic 50000-row frame bounded to 100 with failure count");
                click(win.NavHome);
                simulated.AddFile(-1,@"C:\Example\new.bin",100000);
                await Expect(()=>LiveNames().FirstOrDefault()=="new.bin","A2.04 off-page frame advances");
                click(win.NavFiles);
                win.UpdateLayout();
                require(filesPage.IsReading && live.IsVisible && LiveNames()[0]=="new.bin" &&
                    Read("LiveStatus").Contains("略過 3"),"A2.04 return shows newest large preview and skipped count");
                query.Text="row00000";
                await Expect(()=>LiveNames().SequenceEqual(["row00000"]),"A2.03 live search reaches beyond cap");
                Press("CancelFiles");
            }
            finally
            {
                resume.Set();
                filesPage.ReadPreview=originalPreview;
                filesPage.ReadDirectory=null;
            }
            await Wait();
            require(!live.IsVisible && live.Items.Count==0,"A2.04 synthetic preview cleared after cancel");
            Press("LargeTab");
            Enter("FileRoot",root);
            Press("ScanFiles");
            click(win.NavHome);
            win.Close();
            await Wait();
            Check(!filesPage.IsReading && groups.Items.Count==0 && large.Items.Count==0 && bin.Calls.Count==0,
                "UX1 closing from another page cancels analysis and prevents late publication");
            require(failures.Count==0,"UX1 analysis and batch review "+string.Join(", ",failures));
        }
        finally { win.Close(); }
    }
}
