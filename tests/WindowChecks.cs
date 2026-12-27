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
            void Save(string name)
            {
                window.UpdateLayout();
                var image = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96,96,PixelFormats.Pbgra32);
                image.Render(window);
                var png = new PngBitmapEncoder();
                png.Frames.Add(BitmapFrame.Create(image));
                using var f = File.Create(Path.Combine("artifacts", name+".png"));
                png.Save(f);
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
                    Click(Find<Button>("ClearSelected"));
                    Require(Find<TextBlock>("SelectedSize").Text=="0 B"
                        && Find<TextBlock>("SelectedCount").Text.StartsWith("已勾選 0 個檔案")
                        && preview.Items.Cast<CandidateRow>().All(item=>!item.Chosen),
                        "selection reset to exactly 0 B, 0 files, no checked rows");
                    Click(Find<Button>("NavHome"));
                    input.Text = folder;
                    Click(scan);
                    Click(Find<Button>("CancelScan"));
                    await Wait();
                    Require(Find<TextBlock>("NoticeText").Text.Contains("取消") && list.Items.Count==0,"cancel discards prior data");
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
                    ok=true;
                }
                catch (Exception e) { Console.WriteLine("UI failure: " + e.Message); }
                finally { window.Close(); }
            };
            app.Run(window);
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return ok;
    }
}
