using System.IO;
using System.Windows;
using System.Windows.Controls;
using LocalSweep;

internal static class RetainedRuleChecks
{
    internal static async Task Run(Action<bool,string> check,Action<string,Window> save)
    {
        string home=Path.GetFullPath(Path.Combine("artifacts","held-"+Guid.NewGuid().ToString("N")));
        string At(string path)=>Path.Combine(home,path);
        var roots=new RuleRoots(At("Local"),At("Roaming"),home,At("Windows"),At("ProgramData"));
        string Add(string name,bool old=true)
        {
            string file=At(name);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file,"fixture");
            if(old)
            {
                File.SetCreationTimeUtc(file,DateTime.UtcNow.AddDays(-90));
                File.SetLastWriteTimeUtc(file,DateTime.UtcNow.AddDays(-90));
            }
            return file;
        }
        string other=At("Redirected [tmp]");
        roots=roots with {UserTemp=other};
        string redirected=Add(@"Redirected [tmp]\draft.tmp");
        string ordinary=Add(@"Local\Temp\draft.tmp");
        const string custom=@"Local\Google\Chrome\User Data\Work [01]";
        string cache=Add(custom+@"\Cache\Cache_Data\file");
        string cookies=Add(custom+@"\Cookies");
        string known=Add(@"Local\Google\Chrome\User Data\Profile 2\Cache\Cache_Data\file");
        string pending=Add(@"Local\demo-updater\pending\stage.tmp",false);
        string fresh=Add(@"Local\demo-updater\installer.exe",false);
        string updater=At(@"Local\demo-updater");
        string[] privateFiles=[redirected,cache,cookies,pending,fresh,Add(@"Local\SquirrelTemp\setup.log"),
            Add(@"Local\Microsoft\Outlook\Offline Address Books\one\contacts.oab"),Add(@"NVIDIA\DisplayDriver\old\setup.exe")];
        var disabled=ExtendedRules.CleanAt(roots,false,false,default).ToArray();
        var rows=ExtendedRules.CleanAt(roots,true,false,default,new(Electron:true)).ToArray();
        var failed=new List<string>();
        void Expect(bool value,string name)
        {
            if(!value){failed.Add(name);Console.WriteLine("FAIL UI C3.1 "+name);}
            else check(true,"C3.1 "+name);
        }
        bool Held(string path,string phrase)=>rows.Count(r=>r.Path==path && r.Hold!=null && r.Hold.Contains(phrase)
            && !r.StillValid() && r.SystemItem==null && r.InventoryBytes==null)==1;
        Expect(disabled.All(r=>r.Path!=updater && r.Path!=At(@"NVIDIA\DisplayDriver")),"opt-in gates stay closed");
        Expect(rows.Any(r=>r.Path==ordinary) && rows.Count(r=>r.Path==known)==1,"ordinary Temp and standard profile unchanged");
        Expect(Held(other,"重導") && !rows.Any(r=>r.Path==redirected),"redirected TEMP is a notice only");
        Expect(Held(At(custom),"非標準"),"custom Chromium cache profile, brackets literal");
        Expect(Held(updater,"更新") && !rows.Any(r=>r.Path==fresh),"young installer coexists with pending update");
        Expect(Held(At(@"Local\SquirrelTemp"),"Squirrel"),"Squirrel handoff");
        Expect(Held(At(@"Local\Microsoft\Outlook\Offline Address Books"),"離線"),"Outlook offline use");
        Expect(Held(At(@"NVIDIA\DisplayDriver"),"驅動"),"driver recovery archive stays held");
        Expect(rows.All(r=>!privateFiles.Contains(r.Path)),"no personal, pending or archived file offered");
        var hidden=new Exclusions();
        hidden.Add(cookies);
        var visible=ExtendedSearch.Filter(ExtendedSearch.Find(0,"",true,false,default,new ExtendedOptions(Electron:true),
            (_,_,_,_)=>rows),hidden);
        Expect(visible.All(r=>r.Path!=At(custom)),"excluded descendant hides nonstandard profile");
        var view=new ExtendedWindow(true,new(),home,[home]){ReadClean=(s,m,t,o)=>ExtendedRules.CleanAt(roots,s,m,t,o)};
        try
        {
            view.Show();
            view.Electron.IsChecked=true;
            view.Scan.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(20));
            while(view.Stop.IsEnabled) await Task.Delay(15,timeout.Token);
            view.Search.Text="demo-updater";
            if(view.Results.Items.Count>0) view.Results.SelectedIndex=0;
            view.Select.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Expect(view.Results.Items.Count==1 && view.Detail.Text.Contains("更新") &&
                !view.Review.IsEnabled && view.Order==null,"pending reason visible, cannot select or submit");
            save("pendingUpdate",view);
        }
        finally {view.Close();}
        check(failed.Count==0,"C3.1 all held reasons "+string.Join(", ",failed));
    }
}
