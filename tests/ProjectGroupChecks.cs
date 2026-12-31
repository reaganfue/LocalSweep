using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using LocalSweep;

internal static class ProjectGroupChecks
{
    private sealed class Fixture
    {
        internal readonly string Root,Small,Large,Held,Missing;
        internal readonly Exclusions Excluded=new();
        internal string[] Roots=>[Root,Large,Small,Root];
        internal Fixture(string basePath)
        {
            Root=Directory.CreateDirectory(Path.Combine(basePath,"workspace")).FullName;
            string Project(string name)
            {
                var dir=Directory.CreateDirectory(Path.Combine(Root,name)).FullName;
                File.WriteAllText(Path.Combine(dir,"package.json"),"{}");
                return dir;
            }
            Small=Project(@"east\client");
            Large=Project(@"west\client");
            Held=Project("archived");
            Missing=Path.Combine(basePath,"unavailable");
            File.WriteAllBytes(Path.Combine(Small,"build.log"),new byte[37]);
            File.WriteAllBytes(Path.Combine(Large,"build.log"),new byte[80]);
            File.WriteAllBytes(Path.Combine(Large,"trace.log"),new byte[42]);
            var ignore=Path.Combine(Large,"ignore.log");
            File.WriteAllBytes(ignore,new byte[500]);
            if(Excluded.Add(ignore)!=null) throw new InvalidOperationException();
            foreach(string path in new[]{Large,Held})
            {
                var output=Directory.CreateDirectory(Path.Combine(path,".next")).FullName;
                File.WriteAllText(Path.Combine(output,"BUILD_ID"),"id");
                File.WriteAllBytes(Path.Combine(output,"private.pdf"),new byte[777]);
            }
            Directory.CreateDirectory(Path.Combine(Root,@"one\two\three\four\five"));
        }
    }

    internal static async Task Run(string basePath,Action<string,bool> check)
    {
        var f=new Fixture(Path.Combine(basePath,"groups"));
        var store=new LocalArchive(Path.Combine(basePath,"groupOptions"));
        store.Configure(new Preferences(false,false,[],f.Excluded.Entries));
        string? coverage=null;
        async Task<JsonElement[]> Read(string[] roots)
        {
            var result=await CommandRouter.Report(CommandRouter.Parse(["purge"]),store,default,()=>roots,reportCoverage:summary=>coverage=summary);
            return JsonSerializer.SerializeToElement(result).EnumerateArray().ToArray();
        }
        var rows=await Read(f.Roots);
        check("PGR1.1 CLI keeps existing fields, ignores repeated roots and exclusions",
            rows.Length==5 && rows.Select(x=>x.GetProperty("Path").GetString()).Distinct().Count()==5 &&
            rows.All(x=>x.TryGetProperty("Hold",out _) && !x.GetProperty("Path").GetString()!.EndsWith("ignore.log")));
        check("PGR1.1 groups by full path, descending eligible subtotal and unknown last",
            rows.All(x=>x.TryGetProperty("Project",out _)) && rows.Select(x=>x.GetProperty("Project").GetString())
                .SequenceEqual([f.Large,f.Large,f.Large,f.Small,f.Held]) &&
            rows.Select(x=>x.GetProperty("ProjectBytes").Deserialize<long?>()).SequenceEqual([122L,122L,122L,37L,null]) &&
            rows.Select(x=>x.GetProperty("SizeBytes").Deserialize<long?>()).SequenceEqual([80L,42L,null,37L,null]) &&
            rows[0].GetProperty("EligibleCount").GetInt32()==2 && rows[0].GetProperty("HeldCount").GetInt32()==1);
        bool partial=false;
        try { partial=(await Read([f.Missing,..f.Roots.Reverse()])).SequenceEqualByPath(rows); }
        catch(IOException) {}
        check("PGR1.1 one inaccessible root does not erase successful siblings",partial);
        var envelope=JsonSerializer.SerializeToElement(CommandRouter.Envelope("purge",rows,coverage:coverage));
        check("PGR1.1 CLI identifies omitted root without exposing its path",coverage!=null &&
            coverage.Contains("位置 #1") && coverage.Contains("深度") && !coverage.Contains(f.Missing) &&
            envelope.GetProperty("coverage").GetString()==coverage && envelope.GetProperty("result").GetArrayLength()==5);
        bool refused=false;
        try { await Read([f.Missing]); }
        catch(IOException) {refused=true;}
        check("PGR1.1 only inaccessible root still fails closed",refused);
    }

    private static bool SequenceEqualByPath(this JsonElement[] left,JsonElement[] right) =>
        left.Select(row=>row.GetProperty("Path").GetString()).SequenceEqual(right.Select(row=>row.GetProperty("Path").GetString()));

    internal static async Task Window(Action<bool,string> check,Action<string,Window> save)
    {
        var f=new Fixture(Path.GetFullPath(Path.Combine("artifacts","groups-"+Guid.NewGuid().ToString("N"))));
        var view=new ExtendedWindow(false,f.Excluded,f.Root,[..f.Roots,f.Missing],null,1,()=>[]);
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(35));
        async Task Idle() {while(view.Stop.IsEnabled) await Task.Delay(15,timeout.Token);}
        static void Click(Button b)=>b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        try
        {
            view.Show();
            view.AllProjects.IsChecked=true;
            Click(view.Scan);
            await Idle();
            check(view.Results.Items.Count==5 && !view.Review.IsEnabled &&
                view.Notice.Text.Contains("未涵蓋") && view.Notice.Text.Contains("排除") && view.Notice.Text.Contains("深度"),
                "PGR1.2 partial coverage with depth and exclusion reasons, no automatic picks");
            var groups=view.FindName("ProjectGroups") as ComboBox;
            var mark=view.FindName("SelectProject") as Button;
            check(groups is {IsVisible:true,SelectedIndex:0} && groups.Items.Count==4 &&
                mark is {IsVisible:true,IsEnabled:false},"PGR1.2 one option per distinct project plus all");
            groups!.SelectedIndex=1;
            check(groups.Text.Contains("122 B") && view.Results.Items.Count==3 && mark!.IsEnabled &&
                !view.Review.IsEnabled,"PGR1.2 choose group filters without selecting");
            check(groups.Text.IndexOf(@"west\client",StringComparison.Ordinal) is >=0 and <30,
                "PGR1.2 same-named project is identifiable before long path clipping");
            view.Search.Text="開發專案";
            check(view.Results.Items.Count==3,"PGR1.2 category search includes held rows without implying eligibility");
            view.Search.Text="trace.log";
            check(view.Results.Items.Count==1 && mark!.Content.ToString()!.Contains("隱藏"),"PGR1.2 warn before including hidden rows");
            Click(mark!);
            check(view.Totals.Text.Contains("122 B") && view.Totals.Text.Contains("隱藏 1") && view.Review.IsEnabled,
                "PGR1.2 full group omits held items and counts hidden");
            view.Search.Clear();
            view.Results.SelectedIndex=2;
            view.UpdateLayout();
            check(view.Detail.Text.Contains("保留") && view.Results.Items.Count==3,"PGR1.2 held reason visible");
            check(!view.Detail.Text.Contains("一併回收"),"PGR1.2 held row explains protection without suggesting recycling");
            save("projectGroups",view);
            groups.SelectedIndex=3;
            check(!mark!.IsEnabled && view.Totals.Text.Contains("隱藏 2"),"PGR1.2 held-only disabled, previous selection kept");
            groups.SelectedIndex=2;
            Click(mark);
            check(view.Totals.Text.Contains("159 B"),"PGR1.2 group selection is additive without double counting");
            Click(view.Review);
            await Idle();
            check(view.Notice.Text.Contains("演練完成") && view.Notice.Text.Contains("159 B") && view.Order==null,
                "PGR1.2 full selection goes through isolated proof capture only");
            File.WriteAllText(Path.Combine(f.Large,"package.json"),"invalid");
            Click(view.Review);
            await Idle();
            check(view.Notice.Text.Contains("未送出") && view.Order==null,"PGR1.2 changed marker prevents handoff");
            Click(view.Clear);
            check(!view.Review.IsEnabled,"PGR1.2 clear also clears hidden rows");
            view.AllProjects.IsChecked=false;
            check(view.Results.Items.Count==0 && !groups.IsVisible,"PGR1.2 scope change discards all groups");
            Click(view.Scan);
            Click(view.Stop);
            await Idle();
            check(view.Notice.Text.Contains("取消") && view.Results.Items.Count==0 && !view.Review.IsEnabled,
                "PGR1.2 cancel publishes no partial selection or results");
        }
        finally {view.Close();}
    }
}
