using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using LocalSweep;

internal static class PackageCacheChecks
{
    internal static async Task Run(Action<bool,string> check,Action<string,Window> save)
    {
        string home=Path.GetFullPath(Path.Combine("artifacts","dev-"+Guid.NewGuid().ToString("N")));
        string At(string path)=>Path.Combine(home,path);
        var roots=new RuleRoots(At("Local"),At("Roaming"),home,At("Windows"),At("ProgramData"));
        string Add(string name,string data="hello")
        {
            var path=At(name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path,data);
            File.SetCreationTimeUtc(path,DateTime.UtcNow.AddDays(-90));
            File.SetLastWriteTimeUtc(path,DateTime.UtcNow.AddDays(-90));
            return path;
        }
        string[] stores=[@"Local\mise\cache",@"go\pkg\mod\cache\download",@"Local\NuGet\plugins-cache",
            @"Roaming\terraform.d\plugin-cache",@"Local\Yarn\Cache",@".bun\install\cache",
            @"Local\uv\cache",@".cargo\registry\cache"];
        foreach(var relative in stores) Add(relative+@"\part.bin");
        Add(@"Roaming\GitHub CLI\hosts.yml","private");
        Add(@"Roaming\GitHub CLI\old.json");
        string foreign=Add(@"custom\go-build\test.tmp");
        string personal=Add(@"Local\pip\Cache\http-v2\notes.txt");
        string diary=Add(@"Local\pip\Cache\http-v2\a\diary.body");
        string shortName=Add(@"Local\pip\Cache\http-v2\a\b\response.body");
        const string key="abcdefffffffffffffffffffffffffffffffffffffffffffffffffff";
        string index=Add(@"Local\pip\Cache\http-v2\a\b\c\d\e\"+key+".body");
        string metadata=Add(@"Local\pip\Cache\http-v2\a\b\c\d\e\"+key);
        string wrongBucket=Add(@"Local\pip\Cache\http-v2\a\b\c\d\f\"+key+".body");
        string cache=At(@"Local\go-build");
        string hash=Convert.ToHexStringLower(SHA256.HashData("hello"u8));
        string good=Add($@"Local\go-build\{hash[..2]}\{hash}-d");
        Add(@"Local\go-build\README","This directory holds cached build artifacts from the Go build system.\n");
        Add(@"Local\go-build\trim.txt","1234567890");
        string fake=Add(@"Local\go-build\00\"+new string('0',64)+"-d","other");
        ExtendedTarget[] Scan(bool packages)=>ExtendedRules.CleanAt(roots,false,false,default,new(Packages:packages)).ToArray();
        var failures=new List<string>();
        var require=check;
        check=(ok,label)=>{ if(ok) require(true,label); else {failures.Add(label);Console.WriteLine("FAIL UI "+label);} };
        var off=Scan(false);
        var rows=Scan(true);
        check(off.All(r=>r.InventoryBytes==null && r.Path!=good),"C1.1 package detail is opt-in");
        foreach(string relative in stores)
            check(rows.Count(r=>r.Path==At(relative) && r is {Hold:not null,InventoryBytes:5} && !r.StillValid())==1,
                "C1.1 held exactly once "+relative);
        check(rows.Any(r=>r.Category=="GitHub CLI" && r.InventoryBytes==5 && r.Hold!=null) &&
            rows.All(r=>!r.Path.EndsWith("hosts.yml")),"C1.1 GitHub CLI old JSON metadata only, no credentials");
        check(rows.All(r=>r.Path!=foreign && (r.Path!=personal || r.Hold!=null)) &&
            rows.Any(r=>r.Path==index),"C1.2 ordinary pip body retained as a rule but personal text is not eligible");
        check(rows.All(r=>r.Path!=diary && r.Path!=shortName && r.Path!=wrongBucket) &&
            rows.Any(r=>r.Path==metadata),"C1.2 pip requires exact five matching shards and a 56-digit key");
        check(rows.Any(r=>r.Path==good && !r.Directory && r.Hold==null && r.StillValid()) &&
            rows.All(r=>r.Path!=fake || r.Hold!=null),"C1.2 only verified Go data, wrong digest refused");
        var specs=ExtendedSearch.Find(0,"",false,false,default,new ExtendedOptions(Packages:true),(_,_,_,_)=>rows).ToArray();
        var excluded=new Exclusions();
        excluded.Add(good);
        excluded.Add(At(stores[0]+@"\part.bin"));
        check(!ExtendedSearch.Filter(specs,excluded).Any(r=>r.Path==good || r.Path==At(stores[0])),
            "C1.1 direct and descendant exclusions hide file and whole summary");
        using(var locked=new FileStream(good,FileMode.Open,FileAccess.Read,FileShare.None))
            check(Scan(true).All(r=>r.Path!=good || r.Hold!=null),"C1.2 in-use Go file is never selectable");

        string settings=At(@"Roaming\go\env");
        check(ProtectedPaths.AddNoRead(settings)==null,"C1.2 session-only no-read set on Go configuration");
        try {check(Scan(true).All(r=>r.Path!=good),"C1.2 do not probe a no-read Go environment file");}
        finally {ProtectedPaths.RemoveNoRead(settings);}
        string? custom=null;
        var configured=roots with {GoEnvironment=name=>name=="GOCACHE" ? custom : null};
        var initial=ExtendedRules.CleanAt(configured,false,false,default,new(Packages:true)).Single(r=>r.Path==good);
        custom=At("custom");
        check(!initial.StillValid() && ExtendedRules.CleanAt(configured,false,false,default,new(Packages:true))
            .All(r=>r.Path!=good && r.Path!=foreign),"C1.2 custom GOCACHE blocks scan and revalidation");
        var child=new Exclusions();
        child.Add(fake);
        var guarded=ExtendedRules.CleanAt(roots,false,false,default,new(Packages:true){Excluded=child}).ToArray();
        check(guarded.All(r=>r.Path!=good),"C1.2 an excluded sibling blocks the whole Go cache before digest reads");
        using(var busy=new FileStream(At(@"Local\go-build\README"),FileMode.Open,FileAccess.Read,FileShare.None))
            check(Scan(true).All(r=>r.Path!=good),"C1.2 unavailable owner marker rejects otherwise eligible output");
        using(var stop=new CancellationTokenSource())
        {
            stop.Cancel();
            try{ExtendedRules.CleanAt(roots,false,false,stop.Token,new(Packages:true)).ToArray();check(false,"C1.1 ignored cancellation");}
            catch(OperationCanceledException){check(true,"C1.1 cancelled scan returns no partial selection");}
        }
        using(var stop=new CancellationTokenSource())
        {
            int probes=0;
            var interrupted=roots with {GoEnvironment=_=>{probes++;stop.Cancel();return null;}};
            bool cancelled=false,offered=false;
            try
            {
                foreach(var row in ExtendedRules.CleanAt(interrupted,false,false,stop.Token,new(Packages:true)))
                    if(row.Path==good && row.Hold==null) offered=true;
            }
            catch(OperationCanceledException e){cancelled=e.CancellationToken==stop.Token;}
            check(probes>0 && cancelled && !offered,"C1.2 cancellation within Go recognition yields no selectable output");
        }
        var view=new ExtendedWindow(true,new(),home,[home])
            {ReadClean=(s,m,t,o)=>ExtendedRules.CleanAt(roots,s,m,t,o)};
        try
        {
            view.Show();
            check(view.Packages.IsChecked==false && view.Packages.Content.ToString()!.Contains("開發"),
                "C1.1 developer cache option visible and off by default");
            view.Packages.IsChecked=true;
            view.Scan.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(25));
            while(view.Stop.IsEnabled) await Task.Delay(15,timeout.Token);
            view.Search.Text="mise";
            if(view.Results.Items.Count!=0) view.Results.SelectedIndex=0;
            view.Select.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            check(view.Results.Items.Count==1 && view.Detail.Text.Contains("5 B") &&
                !view.Review.IsEnabled,"C1.1 inventory detail displays bytes without arming review");
            view.Search.Clear();
            view.UpdateLayout();
            save("developerCaches",view);
            view.Search.Text=hash;
            view.Select.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            check(view.Review.IsEnabled && view.Results.Items.Count==1,"C1.2 verified build output can be reviewed");
            view.Packages.IsChecked=false;
            check(!view.Review.IsEnabled && view.Results.Items.Count==0,"C1.2 scope change invalidates selection");
        }
        finally {view.Close();}
        if(specs.SingleOrDefault(x=>x.Path==good && x.Hold==null) is {} candidate)
        {
            var proof=ScopeProof.Capture(candidate,new(),default);
            check(proof.At(good,true) && proof.File.Size==5 &&
                CleanupExecution.Reviewed([proof]) is {ExtraCount:1},"C1.2 single file proof requires additional consent");
            var stamp=File.GetLastWriteTimeUtc(good);
            File.WriteAllText(good,"HELLO");
            File.SetLastWriteTimeUtc(good,stamp);
            check(!proof.At(good,true),"C1.2 same size and time, changed bytes blocked at dispatch");
            File.WriteAllText(good,"hello");
            File.SetLastWriteTimeUtc(good,stamp);
            check(proof.At(good,true),"C1.2 positive control before adding a personal sibling");
            Add($@"Local\go-build\{hash[..2]}\notes.txt");
            check(!proof.At(good,true) && Scan(true).All(r=>r.Path!=good),"C1.2 mixed bucket refused during review and dispatch");
            Add(@"Local\go-build\private.txt");
            check(Scan(true).Single(r=>r.Path==cache).Hold!.Contains("無法"),"C1.2 unknown root content holds the entire cache");
        }
        require(failures.Count==0,"C1 package cases "+string.Join(", ",failures));
    }
}
