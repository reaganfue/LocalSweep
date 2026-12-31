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
            Press("CancelFiles");
            await Wait();
            require(Read("FileStatus").Contains("取消") && large.Items.Count==0 && !Get<Button>("FindCopies").IsEnabled,
                "L10 immediate cancellation cannot publish");
            Enter("LargeMin","1");
            Press("ScanFiles");
            await Wait();
            require(large.IsVisible && large.Items.Count==4 && Read("FileStatus").Contains("5 MiB"),
                "L10 inclusive 1 MiB, exact recursive size");
            Check(Read("LargeStatus").Contains("4 MiB") && Read("LargeStatus").Contains("最大") &&
                Read("LargeStatus").Contains("可核對"),"UX1 large summary uses filtered bytes, largest and reviewable files");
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
