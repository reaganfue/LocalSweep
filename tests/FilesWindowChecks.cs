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
            click((Button)win.FindName("NavFiles"));
            await Wait();
            require(Read("FileStatus").Contains("取消") && map.Children.Count==0 &&
                target.Text==root && bin.Calls.Count==0 && before.SequenceEqual(Snapshot()),
                "L10 navigation cancels work, analysis keeps main target and files intact");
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
        }
        finally { win.Close(); }
    }
}
