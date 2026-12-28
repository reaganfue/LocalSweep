using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using LocalSweep;

internal static class SimulationWindowChecks
{
    private static Button InspectButton(DependencyObject parent)
    {
        Button? Find(DependencyObject node)
        {
            if (node is Button {Name:"Inspect"} b) return b;
            for (int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)
                if (Find(VisualTreeHelper.GetChild(node,i)) is Button found) return found;
            return null;
        }
        return Find(parent) ?? throw new InvalidDataException("No visible file details");
    }

    internal static async Task Run(Action<bool,string> require, Action<ButtonBase> click, Action<string,Window> save)
    {
        var root = Directory.CreateDirectory(Path.GetFullPath(Path.Combine("artifacts","simulation",
            Guid.NewGuid().ToString("N")))).FullName;
        var rules = Scanner.StandardRules().Where(r => r.Category is "Chrome 快取" or "使用者暫存" or "錯誤傾印")
            .Select(r => r with { Root = Directory.CreateDirectory(Path.Combine(root,r.Category)).FullName,
                Owners="", LockPath=null }).ToArray();
        var now = DateTime.UtcNow;
        string Sample(string category, string name, int size, int days)
        {
            var path = Path.Combine(rules.Single(r=>r.Category==category).Root,name);
            File.WriteAllBytes(path,new byte[size]);
            File.SetCreationTimeUtc(path,now.AddDays(-days-1));
            File.SetLastWriteTimeUtc(path,now.AddDays(-days));
            return path;
        }
        var cache = Sample("Chrome 快取","old.bin",100,100);
        var temp = Sample("使用者暫存","work.tmp",200,40);
        var dump = Sample("錯誤傾印","app.dmp",300,10);
        var changed = Sample("Chrome 快取","recent.bin",50,60);
        string[] Inventory() => Directory.GetFiles(root,"*",SearchOption.AllDirectories).Order().Select(path =>
            $"{path}|{File.GetCreationTimeUtc(path).Ticks}|{File.GetLastWriteTimeUtc(path).Ticks}|" +
            Convert.ToHexString(File.ReadAllBytes(path))).ToArray();
        var original = Inventory();
        var window = new MainWindow(new Scanner(rules,Path.Combine(root,"missing-engine.exe")),new TestBin());
        T Find<T>(string name) where T:FrameworkElement =>
            window.FindName(name) as T ?? throw new InvalidDataException($"Missing {name}");
        async Task Wait()
        {
            var panel = Find<FrameworkElement>("BusyPanel");
            for (int i=0;i<400 && panel.IsVisible;i++) await Task.Delay(25);
            require(!panel.IsVisible,"F5 operation settled");
            window.UpdateLayout();
        }
        try
        {
            window.Show();
            require(window.FindName("NavSimulation") is Button {IsVisible:true},"F5 simulation navigation available");
            Find<TextBox>("Target").Text=root;
            click(Find<Button>("StartScan"));
            await Wait();
            click(Find<Button>("NavPreview"));
            click(Find<Button>("SelectVisible"));
            Find<ComboBox>("Categories").SelectedItem="錯誤傾印";
            require(Find<ListBox>("PreviewList").Items.Count==1,"F5 three selections hidden by category");
            click(Find<Button>("GoReview"));
            click(Find<Button>("GoSimulation"));
            window.UpdateLayout();
            var page = Find<UserControl>("Simulation");
            T Control<T>(string name) where T:FrameworkElement =>
                page.FindName(name) as T ?? throw new InvalidDataException($"Missing Simulation.{name}");
            string Label(string name) => Control<TextBlock>(name).Text;
            var rows = Control<ListBox>("PlanRows");
            var filter = Control<ComboBox>("ResultFilter");
            var run = Control<Button>("RunSimulation");
            require(page.IsVisible && rows.Items.Count==4 && Label("SelectedBytes")=="650 B" &&
                Label("ConservativeBytes")=="100 B" && Label("StandardBytes")=="350 B" &&
                Label("DeepBytes")=="650 B" && Label("IncludedBytes")=="350 B","F5 strategies cover all selections");
            foreach (var (strategy,bytes) in new[]{("Conservative","100 B"),("Deep","650 B"),("Standard","350 B")})
            {
                click(Control<ButtonBase>(strategy));
                require(Label("IncludedBytes")==bytes && Label("RunStatus").Contains("預估"),"F5 estimate "+strategy);
                if (strategy=="Deep") require(Label("RunNote").Contains("建議保留"),"F5.2 diagnostics warning visible");
            }
            save("simulation",window);
            require(original.SequenceEqual(Inventory()),"F5 planning preserves files");
            File.SetLastWriteTimeUtc(changed,now.AddDays(-40));
            var edited = Inventory();
            click(run);
            click(Find<Button>("CancelScan"));
            await Wait();
            require(Label("RunStatus").Contains("取消") && run.IsEnabled && edited.SequenceEqual(Inventory()),
                "F5 cancel preserves files and allows retry");
            click(run);
            await Wait();
            require(Label("RunStatus").Contains("演練報告") && Label("IncludedBytes")=="300 B" &&
                Label("SkippedBytes")=="350 B" && Label("DeepBytes")=="600 B","F5 changed file blocked across strategies");
            require(page.FindName("PrepareCleanup") is Button { IsVisible:true, IsEnabled:true },
                "F6 confirm a verified standard selection has a cleanup entry");
            void CheckPaths(params string[] expected)
            {
                var paths = rows.Items.Cast<SimulationRow>().Select(row=>row.File.Path).Order();
                require(paths.SequenceEqual(expected.Order()),"F5 result filter "+filter.SelectedIndex);
            }
            filter.SelectedIndex=1;
            CheckPaths(cache,temp);
            filter.SelectedIndex=2;
            CheckPaths(dump,changed);
            filter.SelectedIndex=3;
            CheckPaths(changed);
            require(rows.Items[0] is SimulationRow {Reason:var why,Included:false} && why.Contains("已變更"),
                "F5.5 status wins over eligibility in report");
            filter.SelectedIndex=0;
            CheckPaths(cache,temp,dump,changed);
            save("simulationReport",window);
            var groups=Control<ListBox>("Groups");
            groups.SelectedIndex=0;
            CheckPaths(temp);
            var query=Control<TextBox>("Query");
            query.Text="NO_MATCH";
            require(rows.Items.Count==0 && Label("IncludedBytes")=="300 B","F5.5 filter changes only detail rows");
            click(Control<Button>("ResetFilters"));
            query.Text="OLD.BIN";
            CheckPaths(cache);
            rows.UpdateLayout();
            click(InspectButton(rows));
            window.UpdateLayout();
            var details=Control<DockPanel>("Details");
            require(details.IsVisible && details.DataContext is SimulationRow detail && detail.File.Path==cache &&
                detail.Details.Contains("100 位元組") && detail.Details.Split(detail.File.Rule.Reason).Length==2,
                "F5.5 show exact size and impact explanation once");
            save("simulationDetails",window);
            click(Control<Button>("Back"));
            click(Control<Button>("ResetFilters"));
            click(Control<Button>("Deep"));
            require(Label("IncludedBytes")=="600 B" && Label("RunNote").Contains("建議保留") &&
                Label("RunStatus").Contains("演練報告"),"F5.5 same report under deep policy");
            click(Control<Button>("Standard"));
            click(run);
            click(Find<Button>("CancelScan"));
            await Wait();
            require(Label("RunStatus").Contains("取消") && Label("RunStatus").Contains("演練報告") &&
                Label("IncludedBytes")=="300 B","F5.4 canceled rerun keeps last complete report");
            click(run);
            await Wait();
            require(Label("RunStatus").Contains("演練報告") && !Label("RunStatus").Contains("取消") &&
                Label("IncludedBytes")=="300 B","F5.5 fresh rerun replaces previous report");
            click(Control<Button>("ReviewAction"));
            require(Find<TextBlock>("MatchedSize").Text=="600 B" && Find<TextBlock>("ReviewSize").Text=="650 B",
                "F5.4 published observation visible in review without altering selection");
            click(Find<Button>("NavHome"));
            click(Find<Button>("NavSimulation"));
            require(Label("RunStatus").Contains("演練報告") && Label("IncludedBytes")=="300 B","F5 report survives navigation");
            window.Width=920;
            window.Height=620;
            await Task.Delay(100);
            save("simulationCompact",window);
            click(Find<Button>("NavPreview"));
            click(Find<Button>("ClearSelected"));
            click(Find<Button>("NavSimulation"));
            require(rows.Items.Count==0 && !run.IsEnabled && !Label("RunStatus").Contains("演練報告"),
                "F5 selection reset invalidates report");
            save("simulationEmpty",window);
            click(Control<Button>("ReviewAction"));
            click(Find<Button>("SelectVisible"));
            click(Find<Button>("NavSimulation"));
            click(run);
            window.Close();
            for (int i=0;i<200 && window.IsVisible;i++) await Task.Delay(20);
            require(!window.IsVisible,"F5.4 closing during run waits for cancellation");
            require(edited.SequenceEqual(Inventory()),"F5 retry and navigation preserve paths, bytes and timestamps");
        }
        finally { window.Close(); }
    }
}
