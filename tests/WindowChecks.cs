using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LocalSweep;

internal static class WindowChecks
{
    private static IEnumerable<T> Visuals<T>(DependencyObject parent) where T:DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent,i);
            if (child is T match) yield return match;
            foreach (var nested in Visuals<T>(child)) yield return nested;
        }
    }
    internal static bool Run(string folder, Scanner scanner, string root, string cache)
    {
        var id=Environment.GetEnvironmentVariable("LOCALSWEEP_SHOT_ID");
        string output="artifacts";
        if (!string.IsNullOrEmpty(id))
        {
            if (id.Any(c=>!char.IsAsciiLetterOrDigit(c) && c is not ('_' or '-')))
                throw new InvalidDataException("Invalid LOCALSWEEP_SHOT_ID.");
            output=Path.Combine(output,id);
            if ((Directory.CreateDirectory(output).Attributes & FileAttributes.ReparsePoint)!=0)
                throw new InvalidDataException("Screenshot folder cannot be a link.");
        }
        bool ok = false;
        var thread = new Thread(() =>
        {
            var app = new Application();
            var ctor = typeof(MainWindow).GetConstructor([typeof(Scanner)]);
            var window = ctor == null ? new MainWindow() : (MainWindow)ctor.Invoke([scanner]);
            T Find<T>(string name) where T : FrameworkElement =>
                window.FindName(name) as T ?? throw new InvalidDataException($"Missing {name}");
            void Require(bool condition, string label)
            {
                if (!condition) throw new InvalidDataException(label);
                Console.WriteLine("PASS UI " + label);
            }
            void Click(ButtonBase button)
            {
                Require(button.IsEnabled && button.IsVisible, button.Name + " available");
                button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent,button));
            }
            void Save(string name, Window? target=null)
            {
                target ??= window;
                target.UpdateLayout();
                var client=target is MainWindow ? (FrameworkElement)target.Content : target;
                var dpi=VisualTreeHelper.GetDpi(target);
                var image = new RenderTargetBitmap((int)Math.Ceiling(client.ActualWidth*client.LayoutTransform.Value.M11*dpi.DpiScaleX),
                    (int)Math.Ceiling(client.ActualHeight*client.LayoutTransform.Value.M22*dpi.DpiScaleY),
                    dpi.PixelsPerInchX,dpi.PixelsPerInchY,PixelFormats.Pbgra32);
                image.Render(target);
                var png = new PngBitmapEncoder();
                png.Frames.Add(BitmapFrame.Create(image));
                using var f = File.Create(Path.Combine(output, name+".png"));
                png.Save(f);
            }
            void Dialog(Button opener, Action<Window> inspect)
            {
                Exception? error = null;
                bool inspected = false;
                var pending = window.Dispatcher.InvokeAsync(() =>
                {
                    var child = app.Windows.Cast<Window>().SingleOrDefault(w=>w.IsVisible && w!=window);
                    try
                    {
                        if (child==null) throw new InvalidDataException("dialog not shown");
                        inspect(child);
                        inspected = true;
                    }
                    catch(Exception ex) { error = ex; }
                    finally { if (child?.IsVisible==true) child.Close(); }
                },System.Windows.Threading.DispatcherPriority.ContextIdle);
                Click(opener);
                if (!inspected) { pending.Abort(); throw error ?? new InvalidDataException("dialog action missing"); }
            }
            async Task Wait()
            {
                for(int i=0;i<400 && Find<FrameworkElement>("BusyPanel").IsVisible;i++) await Task.Delay(25);
                Require(!Find<FrameworkElement>("BusyPanel").IsVisible,"scan settled");
                await Task.Delay(120);
            }
            async Task CompareDialog(Button opener, Action<Window> inspect)
            {
                Click(opener);
                Window? dialog=null;
                for (int i=0;i<400 && dialog==null;i++)
                {
                    await Task.Delay(25);
                    dialog=window.OwnedWindows.Cast<Window>().SingleOrDefault(w=>w.IsVisible);
                }
                if (dialog==null) throw new InvalidDataException("comparison dialog unavailable");
                try { dialog.UpdateLayout(); inspect(dialog); }
                finally { if (dialog.IsVisible) dialog.Close(); }
                await Wait();
            }
            window.Loaded += async (_,_) =>
            {
                try
                {
                    var missing=new List<string>();
                    foreach(var name in new[]{"DeepMode","NavApps","NavFiles"})
                        if (window.FindName(name) is not FrameworkElement { IsVisible:true }) missing.Add(name);
                    Require(missing.Count==0,"D8 A9 L10 visible entries"+
                        (missing.Count>0 ? ", missing "+string.Join(",",missing) : ""));
                    if (Environment.GetCommandLineArgs().Contains("--project-ui-only"))
                    {
                        await ProjectGroupChecks.Window(Require,Save);
                        ok=true;
                        return;
                    }
                    if (Environment.GetCommandLineArgs().Contains("--sizes-ui-only"))
                    {
                        await InstallationSizeChecks.Window(Require,Save);
                        ok=true;
                        return;
                    }
                    if (Environment.GetCommandLineArgs().Contains("--removal-ui-only"))
                    {
                        await RemovalWindowChecks.Run(Require,Save);
                        ok=true;
                        return;
                    }
                    if (Environment.GetCommandLineArgs().Contains("--diagnosis-ui-only"))
                    {
                        await DiagnosisChecks.Window(Require,Save);
                        ok=true;
                        return;
                    }
                    if (Environment.GetCommandLineArgs().Contains("--packages-only"))
                    {
                        await PackageCacheChecks.Run(Require,Save);
                        ok=true;
                        return;
                    }
                    if (Environment.GetCommandLineArgs().Contains("--ai-ui-only"))
                    {
                        await AiReleaseWindowChecks.Run(Require,Save);
                        ok=true;
                        return;
                    }
                    if (Environment.GetCommandLineArgs().Contains("--retained-only"))
                    {
                        await RetainedRuleChecks.Run(Require,Save);
                        ok=true;
                        return;
                    }
                    if (Environment.GetCommandLineArgs().Contains("--patterns-only"))
                    {
                        await ExclusionPatternChecks.Run(Require,Save);
                        ok=true;
                        return;
                    }
                    if (Environment.GetCommandLineArgs().Contains("--status-only"))
                    {
                        await StatusSettingsChecks.Run((name,result)=>Require(result,name),Save);
                        ok=true;
                        return;
                    }
                    if (Environment.GetCommandLineArgs().Contains("--projects-only"))
                    {
                        await DefaultProjectChecks.Run(Require,Save);
                        ok=true;
                        return;
                    }
                    if (Environment.GetCommandLineArgs().Contains("--reports-only"))
                    {
                        await Phase18Checks.Windows((name,result)=>Require(result,name),Save);
                        ok=true;
                        return;
                    }
                    if (Environment.GetCommandLineArgs().Contains("--elevation-only"))
                    {
                        await SystemCleanupElevationChecks.Windows((name,result)=>Require(result,name),Save);
                        ok=true;
                        return;
                    }
                    if (Environment.GetCommandLineArgs().Contains("--files-only"))
                    {
                        await FilesWindowChecks.Run(Require,Click,Save);
                        ok=true;
                        return;
                    }
                    if (Environment.GetCommandLineArgs().Contains("--maintenance-only"))
                    {
                        MaintenanceChecks.Run((name,result)=>Require(result,name));
                        await MaintenanceChecks.RunWindows((name,result)=>Require(result,name),Save);
                        ok=true;
                        return;
                    }
                    if (Environment.GetCommandLineArgs().Contains("--features-only"))
                    {
                        await DeepWindowChecks.Run(Require,Click,Save);
                        await FilesWindowChecks.Run(Require,Click,Save);
                        await AppsChecks.Window(Require,Click,Save);
                        ok=true;
                        return;
                    }
                    if (Environment.GetCommandLineArgs().Contains("--rules-only"))
                    {
                        await CategoryWindowChecks.Run(Require,Click,Save);
                        ok=true;
                        return;
                    }
                    if (Environment.GetCommandLineArgs().Contains("--execution-only"))
                    {
                        await CleanupWindowChecks.Run(Require,Click,Save);
                        ok=true;
                        return;
                    }
                    await WorkspaceChecks.Run(window,scanner,cache,Require,Click,Save);
                    if (Environment.GetCommandLineArgs().Contains("--workspace-only"))
                    {
                        ok=true;
                        return;
                    }
                    await Task.Delay(250);
                    var input = Find<TextBox>("Target");
                    var scan = Find<Button>("StartScan");
                    Save("overview");
                    Require(window.FindName("CompareScan") is Button {IsEnabled:false},"F4.2 no comparison without a scan");
                    input.Text = root;
                    Click(scan);
                    await Wait();
                    var list = Find<ListBox>("UsageList");
                    Require(list.IsVisible && list.Items.Count==2 && list.Items[0] is Usage {Size:300, Share:"75%"}, "400 B Unicode folder");
                    Save("analysis");
                    var first = (ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(0);
                    var title = Visuals<TextBlock>(first).Single(t=>t.Text=="子目錄");
                    var glyph=title.ContentStart.GetCharacterRect(System.Windows.Documents.LogicalDirection.Forward);
                    Require(Math.Abs(title.TranslatePoint(new Point(0,glyph.Y+glyph.Height/2),first).Y - first.ActualHeight/2) < 2,
                        "row centered");
                    Require(input.ToolTip?.ToString()==root,"full target available");
                    Click(Visuals<Button>(first).First(button => button.Name=="Descend"));
                    await Wait();
                    Require(list.Items is [{ } ] && list.Items[0] is Usage {Name:"old.tmp"},"drill through actual button");
                    Click(Find<Button>("Up"));
                    await Wait();
                    Require(list.Items.Count==2,"parent rescan");
                    Click(Find<Button>("NavHome"));
                    var refresh = Visuals<Button>(window).Single(b => b.ToolTip?.ToString()=="更新磁碟容量");
                    Click(refresh);
                    Require(input.Text==root && list.Items.Count==2,"drive refresh preserves folder and analysis");
                    var drives = Find<ListBox>("Drives");
                    drives.SelectedIndex=0;
                    Require(input.Text==((Volume)drives.Items[0]).Root && list.Items.Count==0,
                        "explicit drive selection targets its root and clears old data");
                    input.Text = cache;
                    Click(scan);
                    await Wait();
                    Click(Find<Button>("NavPreview"));
                    var preview = Find<ListBox>("PreviewList");
                    Require(window.FindName("CategoryTree") is TreeView {IsVisible:true},"F7.6 expandable preview categories");
                    Require(preview.IsVisible && preview.Items.Count==2, "two candidates");
                    preview.UpdateLayout();
                    var check=Visuals<CheckBox>(preview).First();
                    check.IsChecked=true;
                    Require(Find<TextBlock>("SelectedSize").Text=="300 B","single checkbox");
                    check.IsChecked=false;
                    Click(Find<Button>("SelectVisible"));
                    await Task.Delay(100);
                    Require(Find<TextBlock>("SelectedSize").Text=="400 B", "400 B selected");
                    Save("preview");
                    Require(Visuals<Button>(preview).Any(b=>b.Name=="ShowDetails")
                        && window.FindName("ManageExclusions") is Button { IsVisible:true },"detail and exclusion actions");
                    Button FirstDetail()
                    {
                        window.UpdateLayout();
                        return Visuals<Button>(preview).First(b=>b.Name=="ShowDetails");
                    }
                    var manage = Find<Button>("ManageExclusions");
                    string expectedPath = Path.Combine(cache,"sub","old.tmp");
                    Dialog(FirstDetail(), w =>
                    {
                        var labels = Visuals<TextBlock>(w).Select(t=>t.Text).ToArray();
                        Require(w.FindName("FullPath") is TextBox { IsReadOnly:true } path && path.Text==expectedPath
                            && labels.Contains(File.GetCreationTime(expectedPath).ToString("yyyy/MM/dd HH:mm:ss"))
                            && labels.Contains(File.GetLastWriteTime(expectedPath).ToString("yyyy/MM/dd HH:mm:ss"))
                            && labels.Contains("測試暫存") && labels.Any(s=>s.Contains("300 位元組")), "detail same row snapshot");
                        Save("detail",w);
                    });
                    Require(Find<TextBlock>("SelectedSize").Text=="400 B","viewing details leaves selection intact");
                    Dialog(FirstDetail(), w=>Click((Button)w.FindName("ExcludeFile")));
                    Require(preview.Items.Count==1 && Find<TextBlock>("SelectedSize").Text=="100 B","exclude one file");
                    Click(Find<Button>("NavAnalysis"));
                    Require(Find<TextBlock>("TotalSize").Text=="490 B" && Find<TextBlock>("CandidateSize").Text=="100 B",
                        "disk size unaffected by exclusion");
                    Click(Find<Button>("NavPreview"));
                    Dialog(FirstDetail(), w=>Click((Button)w.FindName("ExcludeFolder")));
                    Require(preview.Items.Count==0 && Find<TextBlock>("SelectedSize").Text=="0 B"
                        && Find<TextBlock>("PreviewEmpty").Text.Contains("排除"),"parent hides all");
                    Click(scan);
                    await Wait();
                    Require(preview.Items.Count==0 && manage.IsEnabled,"exclusions apply on rescan");
                    Dialog(manage, w=>
                    {
                        // Simulate a second invocation routed to the owner while the dialog is active.
                        var closeExtra = window.Dispatcher.InvokeAsync(() =>
                        {
                            foreach (Window other in window.OwnedWindows.Cast<Window>().Where(item=>item!=w).ToArray())
                                other.Close();
                        },System.Windows.Threading.DispatcherPriority.ContextIdle);
                        manage.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent,manage));
                        Require(closeExtra.Abort(),"only one exclusion dialog can open at once");
                        var entries = (ListBox)w.FindName("Entries");
                        var manual = (TextBox)w.FindName("PathInput");
                        var add = (Button)w.FindName("AddPath");
                        Require(entries.Items.Count==2 && entries.Items.Contains(expectedPath) && entries.Items.Contains(cache),"session entries");
                        manual.Text="relative";
                        Click(add);
                        Require(entries.Items.Count==2 && ((TextBlock)w.FindName("Feedback")).Text.Contains("完整"), "invalid entry feedback");
                        manual.Text=root;
                        Click(add);
                        Require(entries.Items.Count==3 && entries.Items.Contains(root),"custom entry");
                        Save("exclusions",w);
                        foreach (var entry in new[]{cache, expectedPath, root})
                        {
                            entries.SelectedItem=entry;
                            Click((Button)w.FindName("RestorePath"));
                        }
                        Require(entries.Items.Count==0,"all paths restored");
                    });
                    Require(preview.Items.Count==2 && Find<TextBlock>("SelectedSize").Text=="0 B","restore without rescan or auto-check");
                    window.Width=920; window.Height=620;
                    await Task.Delay(100);
                    Save("previewCompact");
                    window.Width=740; window.Height=495;
                    await Task.Delay(150);
                    var client=(FrameworkElement)window.Content;
                    Require(window.ActualWidth<=742 && window.ActualHeight<=497 &&
                        client.LayoutTransform.Value.M11 is >0 and <1 &&
                        Visuals<Button>(window).Where(b=>b.IsVisible && b.IsEnabled).All(b=>
                        {
                            var end=b.TranslatePoint(new Point(b.ActualWidth,b.ActualHeight),window);
                            return end.X<=window.ActualWidth+1 && end.Y<=window.ActualHeight+1;
                        }),"F12 small work area keeps active controls inside the window");
                    Save("previewSmall");
                    var originalDpi=(int)Math.Round(VisualTreeHelper.GetDpi(window).PixelsPerInchX);
                    DpiChecks.Resize(window,144,740,495,Require);
                    await Task.Delay(100);
                    Require(DpiChecks.Inside(window,Find<Button>("SelectVisible")),"F12 scaled selection hit test");
                    Click(Find<Button>("SelectVisible"));
                    Require(Find<TextBlock>("SelectedSize").Text=="400 B","F12 selection works at 150 percent");
                    Save("preview144");
                    Click(Find<Button>("ClearSelected"));
                    DpiChecks.Resize(window,originalDpi,920,620,Require);
                    await Task.Delay(100);
                    Click(Find<Button>("SelectVisible"));
                    Click(Find<Button>("ClearSelected"));
                    Require(Find<TextBlock>("SelectedSize").Text=="0 B"
                        && Find<TextBlock>("SelectedCount").Text.StartsWith("已勾選 0 個檔案")
                        && preview.Items.Cast<CandidateRow>().All(item=>!item.Chosen),
                        "selection reset to exactly 0 B, 0 files, no checked rows");
                    input.Text=folder;
                    Click(scan);
                    await Wait();
                    var categories = Find<ComboBox>("Categories");
                    Require(categories.Items.Count==3 && preview.Items.Count==3,"two categories plus all");
                    Click(Find<Button>("SelectVisible"));
                    categories.SelectedItem="另一分類";
                    Require(preview.Items.Count==1 && Find<TextBlock>("SelectedSize").Text=="407 B","filter keeps other selection");
                    Require(window.FindName("NavReview") is Button { IsVisible:true },"review page available from filtered preview");
                    Click(Find<Button>("GoReview"));
                    var selected = Find<ListBox>("ReviewList");
                    var search = Find<TextBox>("ReviewSearch");
                    var group = Find<ComboBox>("ReviewCategory");
                    var status = Find<ComboBox>("ReviewState");
                    var order = Find<ComboBox>("ReviewSort");
                    var verify = Find<Button>("VerifyAll");
                    var matched = Find<TextBlock>("MatchedSize");
                    var total = Find<TextBlock>("ReviewSize");
                    var attention = Find<TextBlock>("AttentionSize");
                    Require(selected.IsVisible && selected.Items.Count==3 && total.Text=="407 B" &&
                        matched.Text=="—" && attention.Text=="—","all categories selected, no verification yet");
                    Require(group.Items.Count==3 && group.Items[2].ToString()!.Contains("7 B"),"category totals");
                    search.Text="SUB";
                    Require(selected.Items.Count==1 && Find<TextBlock>("ReviewSubtotal").Text.Contains("300 B")
                        && total.Text=="407 B","path filter keeps global size");
                    group.SelectedIndex=2;
                    Require(selected.Items.Count==0 && verify.IsEnabled && Find<TextBlock>("ReviewEmpty").Text.Contains("篩選"),
                        "empty intersection keeps verification enabled");
                    Click(verify);
                    Click(Find<Button>("CancelScan"));
                    await Wait();
                    Require(total.Text=="407 B" && matched.Text=="—" && Find<TextBlock>("ReviewStatus").Text.Contains("取消"),
                        "cancel returns to pending review");
                    Click(verify);
                    await Wait();
                    Require(matched.Text=="407 B" && attention.Text=="0 B" && selected.Items.Count==0,
                        "retry includes all hidden selections");
                    search.Text="";
                    Require(selected.Items.Count==1 && Find<TextBlock>("ReviewSubtotal").Text.Contains("7 B"),
                        "category filter subtotal");
                    Click(Find<Button>("ResetFilters"));
                    order.SelectedIndex=1;
                    selected.UpdateLayout();
                    Require(selected.Items.Count==3 && Visuals<TextBlock>(selected).Any(t=>t.Text=="資料相符")
                        && matched.Text=="407 B","status appears after verification");
                    Require(selected.Items[0] is ReviewEntry {Row.File.Size:7},
                        "size ordering");
                    status.SelectedIndex=2;
                    Require(selected.Items.Count==0 && matched.Text=="407 B","status filter does not invalidate results");
                    Click(Find<Button>("ResetFilters"));
                    await Task.Delay(100);
                    Save("reviewCompact");
                    window.Width=1140; window.Height=784;
                    await Task.Delay(120);
                    Save("review");
                    Require(Visuals<TextBlock>(selected).Any(t=>t.Text.EndsWith(@"Temp\sub") && t.ActualWidth>0),
                        "distinguish parent directories for duplicate names");
                    Dialog(Visuals<Button>(selected).First(b=>b.Name=="ReviewDetails"),w=>
                        Require(Visuals<TextBlock>(w).Any(t=>t.IsVisible && t.Text.Contains("資料相符")),
                            "review status visible without hovering"));
                    Click(Visuals<Button>(selected).First(b=>b.Name=="UnselectItem"));
                    Require(total.Text=="107 B" && matched.Text=="—" && selected.Items.Count==2,
                        "remove one selection invalidates verification");
                    Click(Find<Button>("NavPreview"));
                    Require(Find<TextBlock>("SelectedSize").Text=="107 B","preview sees review edits");
                    categories.SelectedIndex=0;
                    Click(Find<Button>("SelectVisible"));
                    categories.SelectedItem="另一分類";
                    Dialog(FirstDetail(),w=>Click((Button)w.FindName("ExcludeFolder")));
                    Require(categories.SelectedIndex==0 && preview.Items.Count==2 && Find<TextBlock>("SelectedSize").Text=="400 B",
                        "last item in category excluded, other rows retained");
                    Click(Find<Button>("NavReview"));
                    Require(total.Text=="400 B" && selected.Items.Count==2,"review sees preview exclusion");
                    Click(verify);
                    await Wait();
                    selected.UpdateLayout();
                    Dialog(Visuals<Button>(selected).First(b=>b.Name=="ReviewDetails"),w=>Click((Button)w.FindName("ExcludeFile")));
                    Require(total.Text=="100 B" && matched.Text=="—" && selected.Items.Count==1,"review details exclusion");
                    Dialog(Find<Button>("ReviewExclusions"),w=>
                    {
                        ((ListBox)w.FindName("Entries")).SelectedItem=expectedPath;
                        Click((Button)w.FindName("RestorePath"));
                    });
                    Require(total.Text=="100 B" && selected.Items.Count==1,"restored item stays unchecked on review");
                    await CompareDialog(Find<Button>("CompareReview"),w=>
                    {
                        Require(((TextBlock)w.FindName("NextSize")).Text=="400 B" &&
                            ((TextBlock)w.FindName("KeepSize")).Text=="100 B","F4.2 real analyzer and folder exclusion");
                        Click((Button)w.FindName("KeepMatches"));
                    });
                    Require(total.Text=="100 B" && selected.Items.Count==1,"F4.3 exclusions and one original selection survive");
                    Click(Find<Button>("NavHome"));
                    input.Text = folder;
                    Click(scan);
                    Click(Find<Button>("CancelScan"));
                    await Wait();
                    Require(Find<TextBlock>("NoticeText").Text.Contains("取消") && list.Items.Count==0,"cancel discards prior data");
                    Click(Find<Button>("NavPreview"));
                    Dialog(manage,w=>Require(((ListBox)w.FindName("Entries")).Items.Count==1,"cancellation retains exclusions"));
                    Click(Find<Button>("NavReview"));
                    Require(selected.Items.Count==0 && !verify.IsEnabled && total.Text=="0 B" && matched.Text=="—",
                        "new scan clears review without claiming success");
                    Click(Find<Button>("NavHome"));
                    input.Text = Path.Combine(folder,"missing");
                    Click(scan);
                    await Wait();
                    Require(Find<TextBlock>("NoticeText").Text.Contains("找不到") && list.Items.Count==0,"invalid path rejected");
                    window.Width=960; window.Height=660;
                    input.Text = root;
                    Click(scan);
                    await Wait();
                    Require(list.IsVisible && list.Items.Count==2, "recover and rescan");
                    Save("compact");
                    app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                    window.Close();
                    window = new MainWindow(scanner);
                    window.Show();
                    Click(Find<Button>("NavPreview"));
                    Dialog(Find<Button>("ManageExclusions"),w=>Require(((ListBox)w.FindName("Entries")).Items.Count==0,
                        "new window starts with empty exclusion list"));
                    // Isolated test source. Simulate an external edit only to this freshly created fixture.
                    window.Close();
                    string changeRoot = Directory.CreateDirectory(Path.GetFullPath(Path.Combine("artifacts","changes",
                        Guid.NewGuid().ToString("N"),"快取"))).FullName;
                    string changed = Path.Combine(changeRoot,"changed.tmp");
                    string stable = Path.Combine(changeRoot,"stable.tmp");
                    foreach(var path in new[]{changed,stable})
                    {
                        File.WriteAllBytes(path,new byte[path==changed ? 300 : 100]);
                        File.SetCreationTimeUtc(path,DateTime.UtcNow.AddDays(-14));
                        File.SetLastWriteTimeUtc(path,DateTime.UtcNow.AddDays(-9));
                    }
                    window = new MainWindow(new Scanner([new Rule(changeRoot,"測試暫存","這是測試用快取。",[".tmp"])],
                        Path.Combine(changeRoot,"unavailable-engine.exe")));
                    window.Show();
                    Find<TextBox>("Target").Text=changeRoot;
                    Click(Find<Button>("StartScan"));
                    await Wait();
                    Click(Find<Button>("NavPreview"));
                    Click(Find<Button>("SelectVisible"));
                    Click(Find<Button>("GoReview"));
                    File.SetLastWriteTimeUtc(changed,DateTime.UtcNow.AddDays(-1));
                    string[] Fixture() => Directory.GetFiles(changeRoot).Order().Select(path=>
                        $"{path}|{File.GetCreationTimeUtc(path).Ticks}|{File.GetLastWriteTimeUtc(path).Ticks}|" +
                        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path)))).ToArray();
                    var original = Fixture();
                    Click(Find<Button>("VerifyAll"));
                    await Wait();
                    Require(Find<TextBlock>("ReviewSize").Text=="400 B" && Find<TextBlock>("MatchedSize").Text=="100 B"
                        && Find<TextBlock>("AttentionSize").Text=="300 B","real edit detected even without disk analysis");
                    Save("reviewMixed");
                    Find<ComboBox>("ReviewState").SelectedIndex=2;
                    var flagged=Find<ListBox>("ReviewList");
                    Require(flagged.Items.Count==1 && flagged.Items[0] is ReviewEntry {Row.Name:"changed.tmp",State:FileState.Changed},
                        "changed filter returns only changed path");
                    Require(original.SequenceEqual(Fixture()),"recheck leaves external edit and unchanged file intact");
                    flagged.UpdateLayout();
                    Dialog(Visuals<Button>(flagged).First(b=>b.Name=="ReviewDetails"),w=>
                    {
                        w.UpdateLayout();
                        var labels=Visuals<TextBlock>(w).Select(t=>t.Text).ToArray();
                        Require(labels.Contains("本次核對") && labels.Contains("不符合") &&
                            labels.Contains(File.GetLastWriteTime(changed).ToString("yyyy/MM/dd HH:mm:ss")),
                            "F4.1 updated timestamp and eligibility in details");
                        Save("changeDetails",w);
                    });
                    var rescan=Find<Button>("CompareReview");
                    Require(rescan.IsVisible && rescan.IsEnabled,"F4.2 comparison available on review");
                    // Added after the original scan and only inside the isolated, freshly generated fixture.
                    foreach (var name in new[]{"cache.tmp","export.tmp"})
                    {
                        var extra=Path.Combine(changeRoot,name);
                        File.WriteAllBytes(extra,new byte[name=="cache.tmp" ? 50 : 30]);
                        File.SetCreationTimeUtc(extra,DateTime.UtcNow.AddDays(-11));
                        File.SetLastWriteTimeUtc(extra,DateTime.UtcNow.AddDays(-10));
                    }
                    var beforeCompare=Fixture();
                    Click(rescan);
                    Click(Find<Button>("CancelScan"));
                    await Wait();
                    Require(Find<TextBlock>("ReviewSize").Text=="400 B" && Find<TextBlock>("MatchedSize").Text=="100 B"
                        && Find<TextBlock>("ReviewStatus").Text.Contains("取消"),"F4.4 cancel scan preserves verified selection");
                    await CompareDialog(rescan,w=>
                    {
                        var diff=(ListBox)w.FindName("Differences");
                        Require(diff.Items.Count==4 && ((TextBlock)w.FindName("PreviousSize")).Text=="400 B" &&
                            ((TextBlock)w.FindName("NextSize")).Text=="180 B" && ((TextBlock)w.FindName("KeepSize")).Text=="100 B",
                            "F4.2 all candidates despite active filter and failed disk report");
                        Require(Visuals<TextBlock>(w).Any(t=>t.Text=="不再符合") &&
                            Visuals<TextBlock>(w).Any(t=>t.Text=="新增候選"),"F4.2 distinguish recent from added");
                        Require(w.FindName("Breakdown") is TextBlock {IsVisible:true} breakdown &&
                            breakdown.Text.Contains("80 B") && breakdown.Text.Contains("300 B"),"F4.2 show added and removed candidate bytes directly");
                        Save("comparison",w);
                        ((CheckBox)w.FindName("ChosenOnly")).IsChecked=true;
                        Require(diff.Items.Count==2,"F4.2 filter original selections");
                        ((ComboBox)w.FindName("ChangeFilter")).SelectedIndex=1;
                        Require(diff.Items.Count==0,"F4.2 added cannot be an old selection");
                        ((ComboBox)w.FindName("ChangeFilter")).SelectedIndex=0;
                        w.Width=w.MinWidth;
                        w.Height=w.MinHeight;
                        w.UpdateLayout();
                        Save("comparisonCompact",w);
                        Click((Button)w.FindName("CancelComparison"));
                    });
                    Require(Find<TextBlock>("ReviewSize").Text=="400 B" && flagged.Items.Count==1 &&
                            Find<TextBlock>("MatchedSize").Text=="100 B","F4.4 dismiss preserves original filters and results");
                    await CompareDialog(rescan,w=>Click((Button)w.FindName("KeepMatches")));
                    Require(Find<TextBlock>("ReviewSize").Text=="100 B" && Find<TextBlock>("MatchedSize").Text=="—" &&
                        flagged.Items is [ReviewEntry {Row.Name:"stable.tmp",State:FileState.Pending}],
                        "F4.3 keep only unchanged and reset filters and verification");
                    Click(Find<Button>("NavPreview"));
                    Require(Find<ListBox>("PreviewList").Items.Count==3 && Find<TextBlock>("SelectedSize").Text=="100 B",
                        "F4.3 preview sees replacement and preserved check");
                    Save("preview4");
                    await CompareDialog(Find<Button>("CompareScan"),w=>Click((Button)w.FindName("SelectAgain")));
                    Require(Find<TextBlock>("SelectedSize").Text=="0 B" && Find<ListBox>("PreviewList").Items.Count==3,
                        "F4.3 starting over clears checks without losing candidates");
                    Require(beforeCompare.SequenceEqual(Fixture()),"F4.4 rescan keeps all four files names contents and timestamps");
                    await CompareDialog(Find<Button>("CompareScan"),w=>
                    {
                        Require(!((Button)w.FindName("KeepMatches")).IsEnabled &&
                            ((Button)w.FindName("SelectAgain")).IsEnabled,"F4.3 can compare even with no selection");
                        Click((Button)w.FindName("CancelComparison"));
                    });
                    Click(Find<Button>("SelectVisible"));
                    Click(Find<Button>("GoReview"));
                    await CompareDialog(rescan,w=>
                    {
                        // Simulate an edit by another program during the confirmation dialog.
                        File.SetLastWriteTimeUtc(stable,DateTime.UtcNow.AddDays(-2));
                        Click((Button)w.FindName("KeepMatches"));
                    });
                    Require(Find<TextBlock>("ReviewSize").Text=="80 B" &&
                        Find<TextBlock>("ReviewStatus").Text.Contains("未保留"),"F4.3 edit while waiting prevents stale restore");
                    Click(Find<Button>("VerifyAll"));
                    window.Close();
                    for(int i=0;i<200 && window.IsVisible;i++) await Task.Delay(20);
                    Require(!window.IsVisible,"close during verification cancels and exits");
                    window=new MainWindow(scanner);
                    window.Show();
                    Find<TextBox>("Target").Text=cache;
                    Click(Find<Button>("StartScan"));
                    await Wait();
                    Click(Find<Button>("CompareScan"));
                    window.Close();
                    for(int i=0;i<200 && window.IsVisible;i++) await Task.Delay(20);
                    Require(!window.IsVisible,"F4.4 close during comparison cancels and exits");
                    var none=new Preview([],0);
                    var state=new ReviewModel();
                    state.Reset(none);
                    var partial=ScanComparison.Compare(state.Capture(cache,none),new Preview([],1) { ReadErrors=1 },default);
                    var warning=new ComparisonWindow(partial,false);
                    warning.Show();
                    warning.UpdateLayout();
                    Require(!((Button)warning.FindName("KeepMatches")).IsEnabled &&
                        !((Button)warning.FindName("SelectAgain")).IsEnabled &&
                        ((TextBlock)warning.FindName("Coverage")).Text.Contains("讀取失敗 1"),
                        "F4.4 incomplete scan disables both apply buttons and explains why");
                    warning.Close();
                    var fixture=new Candidate(stable,100,File.GetLastWriteTimeUtc(stable),new Rule(changeRoot,"測試暫存","時間"))
                        { Created=File.GetCreationTimeUtc(stable) };
                    var one=new Preview([fixture],0);
                    state.Reset(one);
                    var tick=new Preview([fixture with {Modified=fixture.Modified.AddTicks(1)}],0);
                    var precision=new ComparisonWindow(ScanComparison.Compare(state.Capture(changeRoot,one),tick,default),false);
                    precision.Show();
                    precision.UpdateLayout();
                    var fields=Visuals<TextBlock>(precision).Select(t=>t.Text).ToArray();
                    Require(fields.Contains(fixture.Modified.ToLocalTime().ToString("yyyy/MM/dd HH:mm:ss.fffffff zzz")) &&
                        fields.Contains(tick.Items[0].Modified.ToLocalTime().ToString("yyyy/MM/dd HH:mm:ss.fffffff zzz")),
                        "F4.1 subsecond difference visible in both columns");
                    var boundary=new DateTime(2024,6,12,12,0,1,DateTimeKind.Utc);
                    var beforeSecond=fixture with {Modified=boundary.AddTicks(-1)};
                    var onSecond=fixture with {Modified=boundary};
                    var table=(AttributeTable)precision.FindName("Values");
                    foreach (var (left,right) in new[]{(beforeSecond,onSecond),(onSecond,beforeSecond)})
                    {
                        table.ShowValues(left,right,true,"");
                        precision.UpdateLayout();
                        var values=Visuals<TextBlock>(table).Select(t=>t.Text).ToArray();
                        Require(values.Contains(left.Modified.ToLocalTime().ToString("yyyy/MM/dd HH:mm:ss.fffffff zzz")) &&
                            values.Contains(right.Modified.ToLocalTime().ToString("yyyy/MM/dd HH:mm:ss.fffffff zzz")),
                            "F4.1 single tick across second boundary "+(left==beforeSecond ? "forward" : "backward"));
                    }
                    precision.Close();
                    await SimulationWindowChecks.Run(Require,Click,Save);
                    await CleanupWindowChecks.Run(Require,Click,Save);
                    await CategoryWindowChecks.Run(Require,Click,Save);
                    await DeepWindowChecks.Run(Require,Click,Save);
                    await FilesWindowChecks.Run(Require,Click,Save);
                    await MaintenanceChecks.RunWindows((name,result)=>Require(result,name),Save);
                    await Phase18Checks.Windows((name,result)=>Require(result,name),Save);
                    await DefaultProjectChecks.Run(Require,Save);
                    await ExclusionPatternChecks.Run(Require,Save);
                    await RetainedRuleChecks.Run(Require,Save);
                    await ProjectGroupChecks.Window(Require,Save);
                    await InstallationSizeChecks.Window(Require,Save);
                    await RemovalWindowChecks.Run(Require,Save);
                    await DiagnosisChecks.Window(Require,Save);
                    await AiReleaseWindowChecks.Run(Require,Save);
                    await PackageCacheChecks.Run(Require,Save);
                    await SystemCleanupElevationChecks.Windows((name,result)=>Require(result,name),Save);
                    await AppsChecks.Window(Require,Click,Save);
                    ok=true;
                }
                catch (Exception e) { Console.WriteLine("UI failure: " + e); }
                finally { window.Close(); app.Shutdown(); }
            };
            app.Run(window);
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return ok;
    }
}
