using System.IO;
using System.Windows;
using System.Windows.Controls;
using LocalSweep;

internal static class AiReleaseWindowChecks
{
    internal static async Task Run(Action<bool,string> check,Action<string,Window> save)
    {
        string home=Path.GetFullPath(Path.Combine("artifacts","ai-ui-"+Guid.NewGuid().ToString("N")));
        string At(string path)=>Path.Combine(home,path);
        var roots=new RuleRoots(At("Local"),At("Roaming"),home,At("Windows"),At("ProgramData"));
        string store=At(@"Local\copilot\pkg\win32-x64");
        foreach(string version in new[]{"1.0.9","1.0.114"})
        {
            string dir=Directory.CreateDirectory(Path.Combine(store,version)).FullName;
            File.WriteAllText(Path.Combine(dir,".extraction-complete"),"");
            File.WriteAllText(Path.Combine(dir,"copilot.exe"),"fixture");
        }
        var view=new ExtendedWindow(true,new(),home,[home])
        {
            ReadClean=(s,m,t,o)=>ExtendedRules.CleanAt(roots,s,m,t,o)
        };
        try
        {
            view.Show();
            bool caption=view.AI.IsVisible && view.AI.IsChecked==false &&
                view.AI.Content.ToString()!.Contains("舊版");
            view.AI.IsChecked=true;
            check(caption && view.Hint.Text.Contains("舊版"),"C2.2 AI opt-in explains release protection");
            view.Scan.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(25));
            while(view.Stop.IsEnabled) await Task.Delay(15,timeout.Token);
            view.Search.Text="1.0.9";
            if(view.Results.Items.Count>0) view.Results.SelectedIndex=0;
            view.Select.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            check(view.Results.Items.Count==1 && view.Detail.Text.Contains("舊版") &&
                view.Detail.Text.Contains(Path.Combine(store,"1.0.9")) && !view.Review.IsEnabled &&
                view.Order==null,"C2.1 old release visible in real opt-in scan, bulk selection stays off");
            save("aiOldVersions",view);
            view.AI.IsChecked=false;
            check(view.Results.Items.Count==0 && view.Detail.Text.Length==0,"C2.2 switching scope discards AI results");
        }
        finally {view.Close();}
    }
}
