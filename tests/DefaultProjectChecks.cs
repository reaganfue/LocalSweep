using System.IO;
using System.Windows;
using System.Windows.Controls;
using LocalSweep;

internal static class DefaultProjectChecks
{
    internal static async Task Run(Action<bool,string> check,Action<string,Window> save)
    {
        var root=Path.GetFullPath(Path.Combine("artifacts","roots-"+Guid.NewGuid().ToString("N")));
        var roots=new[]{"one","two"}.Select(name=>Directory.CreateDirectory(Path.Combine(root,name)).FullName).ToArray();
        foreach(var dir in roots)
        {
            File.WriteAllText(Path.Combine(dir,"package.json"),"{}");
            File.WriteAllText(Path.Combine(dir,"build.log"),"fixture");
        }
        string[] Defaults()=>[roots[0],roots[1],roots[0]];
        foreach(var few in new[]{Array.Empty<string>(),new[]{roots[0]}})
        {
            var single=new ExtendedWindow(false,new(),roots[0],[],null,1,()=>few);
            try
            {
                single.Show();
                check(!single.AllProjects.IsVisible && single.Root.IsEnabled && single.Root.Text==roots[0],
                    $"G1.3 {few.Length} default locations retain manual selection");
            }
            finally {single.Close();}
        }
        var view=new ExtendedWindow(false,new(),roots[0],[],null,1,Defaults);
        try
        {
            check(view.Root.Items.Count==2,"G1.3 repeated default roots deduplicated");
            view.Show();
            check(view.AllProjects.IsVisible && view.AllProjects.IsChecked==false &&
                view.AllProjects.Content.ToString()!.Contains("預設"),"G1.3 two defaults without saved roots offer a single opt-in");
            view.AllProjects.IsChecked=true;
            view.Scan.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(15));
            while(view.Stop.IsEnabled) await Task.Delay(15,timeout.Token);
            check(!view.Root.IsEnabled && !view.Review.IsEnabled && view.Results.Items.Count==2,
                "G1.3 both projects, no automatic selection");
            var store=new LocalArchive(Path.Combine(root,"archive"));
            var report=await CommandRouter.Report(CommandRouter.Parse(["purge"]),store,timeout.Token,Defaults);
            static string?[] Paths(object rows)=>System.Text.Json.JsonSerializer.SerializeToElement(rows)
                .EnumerateArray().Select(row=>row.GetProperty("Path").GetString()).Order().ToArray();
            var expected=roots.Select(dir=>Path.Combine(dir,"build.log")).Order().ToArray();
            check(Paths(report).SequenceEqual(expected) && Paths(view.Results.Items.Cast<object>().ToArray()).SequenceEqual(expected),
                "G1.3 GUI and CLI results match both independent fixture paths");
            save("defaultProjects",view);
            view.AllProjects.IsChecked=false;
            check(view.Results.Items.Count==0 && view.Root.IsEnabled,"G1.3 scope change discards old results");
        }
        finally {view.Close();}
    }
}
