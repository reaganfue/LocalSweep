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
                var image = new RenderTargetBitmap((int)target.ActualWidth, (int)target.ActualHeight, 96,96,PixelFormats.Pbgra32);
                image.Render(target);
                var png = new PngBitmapEncoder();
                png.Frames.Add(BitmapFrame.Create(image));
                using var f = File.Create(Path.Combine("artifacts", name+".png"));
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
            window.Loaded += async (_,_) =>
            {
                try
                {
                    await Task.Delay(250);
                    var input = Find<TextBox>("Target");
                    var scan = Find<Button>("StartScan");
                    Save("overview");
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
                    Dialog(FirstDetail(),w=>Click((Button)w.FindName("ExcludeFolder")));
                    Require(categories.SelectedIndex==0 && preview.Items.Count==2 && Find<TextBlock>("SelectedSize").Text=="400 B",
                        "last item in category excluded, other rows retained");
                    Click(Find<Button>("NavHome"));
                    input.Text = folder;
                    Click(scan);
                    Click(Find<Button>("CancelScan"));
                    await Wait();
                    Require(Find<TextBlock>("NoticeText").Text.Contains("取消") && list.Items.Count==0,"cancel discards prior data");
                    Click(Find<Button>("NavPreview"));
                    Dialog(manage,w=>Require(((ListBox)w.FindName("Entries")).Items.Count==1,"cancellation retains exclusions"));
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
                    ok=true;
                }
                catch (Exception e) { Console.WriteLine("UI failure: " + e.Message); }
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
