using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using LocalSweep;

internal static class ExclusionPatternChecks
{
    internal static async Task Run(Action<bool,string> check,Action<string,Window> save)
    {
        var failed=new List<string>();
        void Test(bool result,string label)
        {
            Console.WriteLine((result ? "PASS " : "FAIL ")+"C3.2 "+label);
            if(!result) failed.Add(label);
        }
        string root=Path.GetFullPath(Path.Combine("artifacts","patterns-"+Guid.NewGuid().ToString("N")));
        string At(string path)=>Path.Combine(root,path);
        var archive=new LocalArchive(At("archive"));
        const string pattern=@"C:\Work\[team]?\Cache*\*.tmp";
        const string folder=@"C:\Work\*\Log?";
        const string sample=@"C:\work\[TEAM]A\Cache\old.tmp";
        const string sibling=@"C:\work\[TEAM]B\Other\old.tmp";
        var model=new ReviewModel();
        var first=new Candidate(sample,3,DateTime.UtcNow,new Rule(@"C:\Work","快取","測試"));
        model.Reset(new([first,first with {Path=sibling,Size=7}],0));
        model.SetAll(model.Rows,true);
        Test(model.Exclude(pattern)!=null && new Exclusions().Add(pattern)!=null &&
            model.Hidden==0 && model.ExcludedPaths.Length==0,"literal entry points still reject wildcards");
        var view=new ExclusionsWindow(model,archive);
        void Add(string input)
        {
            view.PathInput.Text=input;
            view.AddPath.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        try
        {
            view.Show();
            view.UpdateLayout();
            Test(view.AddPath.IsVisible && view.AddPath.IsEnabled && view.PathInput.IsVisible,
                "visible add action");
            Add(pattern);
            Test(view.PathInput.Text=="" && view.Entries.Items.Count==1 && model.ExcludedPaths.SequenceEqual([pattern]) &&
                model.Hidden==1 && model.Rows is [{Chosen:true,File.Path:sibling}] && model.SelectedSize=="7 B",
                "add via button hides and deselects only the match");
            Add(folder);
            var rules=model.CopyExclusions();
            Test(rules.Matches(sample) && rules.Matches(@"C:\Work\[team]3\Cache.old\x.tmp") &&
                !rules.Matches(sibling) && !rules.Matches(@"C:\Work\t3\Cache.old\x.tmp") &&
                !rules.Matches(@"C:\Work\[team]33\Cache\x.tmp") && !rules.Matches(@"C:\Work\[team]3\Cache\a\x.tmp"),
                "brackets literal, star may be empty, question mark consumes one, no crossing");
            Test(rules.Matches(@"c:\work\one\logs\child\test.txt") && !rules.Matches(@"c:\work\one\Log\file") &&
                !rules.Matches(@"c:\work\a\b\logs\file") && !rules.Matches(@"D:\work\a\logs\file"),
                "matched folder covers descendants on same drive only");
            Test(rules.ContainsDescendant(@"C:\Work\[team]B\Cache7") &&
                !rules.ContainsDescendant(@"C:\Work\[team]B\Other") && !rules.ContainsDescendant(@"C:\Work2"),
                "possible descendant, different sibling and prefix");
            var combined=new Exclusions();
            combined.Add(@"C:\Other");
            combined.Include(rules);
            Test(combined.Matches(sample) && combined.Matches(@"C:\Other\document"),"copy and include retain both rule kinds");
            save("patternExclusions",view);
            foreach(string invalid in new[]{pattern.ToUpperInvariant(),@"C:\Work\*\..\cache",@"C:\Work\..\*",
                @"C:\Work\.\*.tmp",@"C:\Work\\*.tmp",@"\\server\share\*", @"\\?\C:\Work\*", @"C:*.tmp",
                @"C:\Work\*.tmp:stream",@"C:\Work\*\bad.",@"C:\Work\bad \*",@"C:\Work\*|log",@"C:\Work\NUL\*.tmp",
                @"C:\Work\* \",@"C:\Work\* ","C:\\Work\\*\u202e.txt"})
            {
                var before=model.ExcludedPaths;
                Add(invalid);
                Test(view.PathInput.Text==invalid && view.Feedback.Text.Length!=0 && model.ExcludedPaths.SequenceEqual(before),
                    "refused without changing rules "+invalid);
            }
            view.Entries.SelectedItem=pattern;
            if(view.RestorePath.IsEnabled) view.RestorePath.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Test(model.ExcludedPaths.SequenceEqual([folder]) && model.Hidden==0 && !model.Rows[0].Chosen &&
                model.Rows[1].Chosen && rules.Matches(sample),"remove one rule, preserve snapshot and selection");
            var prior=model.ExcludedPaths;
            Add(@"C:\"+new string('*',256));
            Test(model.ExcludedPaths.SequenceEqual(prior) && view.PathInput.Text.Length==259,"oversize segment rejected");
            Add(@"C:\"+string.Concat(Enumerable.Repeat(@"a\",16382))+"*");
            Test(model.ExcludedPaths.SequenceEqual(prior) && view.PathInput.Text.Length==32768,"oversize pattern rejected");
            Add(@"C:\Work\📁\file?.log");
            Test(model.CopyExclusions().Matches(@"C:\Work\📁\file中.log"),"non-BMP folder and Unicode name");
            Test(!model.CopyExclusions().Matches(@"C:\Work\📁\file📦.log"),"one question mark matches one UTF-16 unit");
            Add(@"C:\Work\📁\file??.log");
            Test(model.CopyExclusions().Matches(@"C:\Work\📁\file📦.log"),"two question marks match a surrogate pair");
            Add(@"C:\Work\long\"+new string('?',255));
            Test(model.CopyExclusions().Matches(@"C:\Work\long\"+new string('中',255)),"maximum segment length");
            Add(At(@"proj1A\*\*.tmp"));
            var fileRule=model.CopyExclusions();
            model.Restore(At(@"proj1A\*\*.tmp"));
            Add(At(@"proj[1]?\build.*"));
            Add(At(@"npm-*\_cacache\*"));
            await Consumers(root,model.CopyExclusions(),fileRule,Test);
        }
        finally {view.Close();}
        await Persistence(root,archive,Test);
        SystemHelper(root,Test);
        check(failed.Count==0,"C3.2 exclusion patterns "+string.Join(", ",failed));
    }

    private static async Task Consumers(string root,Exclusions rules,Exclusions fileRule,Action<bool,string> test)
    {
        string parent=Directory.CreateDirectory(Path.Combine(root,"proj[1]A")).FullName;
        string sibling=Directory.CreateDirectory(Path.Combine(root,"proj1A")).FullName;
        foreach(var project in new[]{parent,sibling})
        {
            File.WriteAllText(Path.Combine(project,"package.json"),"{}");
            File.WriteAllText(Path.Combine(project,"build.log"),"fixture");
        }
        var spec=new TargetSpec(parent,"快取","樣本",true,()=>true,ReviewKind.Storage);
        var results=ExtendedSearch.Filter([spec,spec with {Path=sibling}],rules).ToArray();
        test(results.Length==1 && results[0].Path==sibling,"advanced results protect parent only");
        var options=new ExtendedOptions {Excluded=rules};
        test(options.Overlaps(parent) && !options.Overlaps(sibling),"scan overlap respects literal brackets");
        var info=new IndexedFile(parent,0,DateTime.UtcNow){Attributes=FileAttributes.Directory,Identity=new(1,1)};
        test(AnalysisFileActions.BlockReason(AnalysisAction.Open,[info],rules)?.Contains("排除")==true,
            "analysis open blocks parent");
        bool captureDenied=false;
        try {ScopeProof.Capture(spec,rules,default);}
        catch(IOException ex) when(ex.Message.Contains("排除")) {captureDenied=true;}
        test(captureDenied && ScopeProof.Capture(spec with {Path=sibling},rules,default).Folder,
            "scope proof rejects parent and accepts sibling");
        string file=Path.Combine(sibling,"build.log");
        var fileSpec=spec with {Path=file,Directory=false};
        bool canReview;
        try {canReview=!ScopeProof.Capture(fileSpec,fileRule,default).Folder;}
        catch(IOException ex) when(ex.Message.Contains("排除")) {canReview=false;}
        test(fileRule.ContainsDescendant(sibling) && !fileRule.Matches(file) &&
            ExtendedSearch.Filter([fileSpec],fileRule).Any() && canReview &&
            AnalysisFileActions.BlockReason(AnalysisAction.Open,[info with {Path=file,Attributes=FileAttributes.Normal}],fileRule)==null,
            "a possible pattern descendant cannot be inside a file");
        Directory.CreateDirectory(Path.Combine(root,@"npm-cache\_cacache"));
        bool probed=false,denied=false;
        var host=new OwnerCacheNode.Host(root,()=>false,_=>{probed=true;return false;},
            _=>throw new InvalidOperationException(),(_,_,_)=>throw new InvalidOperationException());
        try {await OwnerCacheNode.PrepareAsync("npm",rules,default,host);}
        catch(InvalidDataException ex) {denied=ex.Message.Contains("排除");}
        test(denied && !probed,"owner guard stops before tool checks for potential descendant");
    }

    private static async Task Persistence(string root,LocalArchive archive,Action<bool,string> test)
    {
        string pattern=Path.Combine(root,@"proj[1]?\build.*");
        var projects=new[]{Path.Combine(root,"proj[1]A"),Path.Combine(root,"proj1A")};
        var view=new ArchiveWindow(archive,[pattern],true);
        try
        {
            view.Show();
            view.Persist.IsChecked=true;
            view.Save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            test(archive.Options.Exclusions.SequenceEqual([pattern]) && !archive.Compare([pattern]).Dirty,
                "settings save pattern verbatim");
        }
        finally {view.Close();}
        var reload=new LocalArchive(archive.Root);
        reload.Load();
        test(reload.Warning==null && reload.Options.Exclusions.SequenceEqual([pattern]),"persisted preferences reload");
        var report=await CommandRouter.Report(CommandRouter.Parse(["purge"]),reload,default,()=>projects);
        var rows=JsonSerializer.SerializeToElement(report).EnumerateArray().Select(r=>r.GetProperty("Path").GetString());
        test(rows.SequenceEqual([Path.Combine(projects[1],"build.log")]),"CLI applies saved exclusions to project results");
        foreach(var bad in new[]{new Preferences(false,false,[pattern],[]),new Preferences(false,false,[],[pattern,pattern]),
            new Preferences(false,false,[],[Path.Combine(root,@"*\..\bad")])})
        {
            bool refused=false;
            try {reload.Configure(bad);}
            catch(InvalidDataException) {refused=true;}
            test(refused,"invalid project, duplicate or noncanonical snapshot refused");
        }
        var broken=new LocalArchive(Path.Combine(root,"invalid"));
        Directory.CreateDirectory(broken.Root);
        LocalArchive.Export(Path.Combine(broken.Root,"preferences-1.json"),new Preferences(false,false,[],[@"C:\*\..\bad"]));
        broken.Load();
        bool stopped=false;
        try {await CommandRouter.Report(CommandRouter.Parse(["purge"]),broken,default,()=>projects);}
        catch(InvalidDataException) {stopped=true;}
        test(broken.Warning!=null && stopped,"invalid exclusions stop CLI instead of ignoring protection");
    }

    private static void SystemHelper(string folder,Action<bool,string> test)
    {
        string At(string name)=>Path.Combine(folder,name);
        var roots=new RuleRoots(At("Local"),At("Roaming"),folder,At("Windows"),At("ProgramData"));
        string temp=Directory.CreateDirectory(At(@"Windows\Temp")).FullName;
        string path=Path.Combine(temp,"fixture.tmp");
        File.WriteAllText(path,"fixture");
        var old=DateTime.UtcNow.AddDays(-70);
        File.SetCreationTimeUtc(path,old);
        File.SetLastWriteTimeUtc(path,old);
        var stamp=FileIdentity.Inspect(path)!;
        var target=new SystemCleanupTarget(path,"windows.temp",temp,FileIdentity.Read(temp,directory:true)!.Value,
            stamp.Identity,stamp.Size,stamp.Created,stamp.Modified,stamp.Attributes,null);
        var request=new SystemCleanupRequest(Guid.NewGuid(),target,[],[]);
        string narrow=Path.Combine(temp,"f?.tmp"),wide=Path.Combine(temp,"f*.tmp");
        string Outcome(string[] current,string[] saved,string[]? noRead=null)
        {
            try
            {
                var order=SystemCleanupElevation.Prepare(request with {Excluded=current,NoRead=noRead ?? []},
                    request.Ticket,true,()=>roots,()=>saved,default);
                return order==null ? "blocked" : "ready";
            }
            catch(InvalidDataException) {return "invalid";}
        }
        test(Outcome([],[])=="ready" && Outcome([narrow],[narrow])=="ready","UAC valid duplicate across separate sources");
        test(Outcome([wide],[])=="blocked" && Outcome([],[wide])=="blocked","UAC either snapshot can block the target");
        test(Outcome([narrow],[wide])=="blocked","UAC combines rule keys even when ? matches the literal star in wider rule");
        test(Outcome([Path.Combine(temp,@"*\*.tmp")],[])=="ready","UAC ignores impossible nested match beneath a file");
        test(Outcome([narrow,narrow],[])=="invalid" && Outcome([],[narrow,narrow])=="invalid" &&
            Outcome([],[],[wide])=="invalid" && !ProtectedPaths.NoRead(path) &&
            !(target with {Path=wide}).Eligible(new()),"UAC malformed lists rejected, no-read and target remain literal");
        test(FileIdentity.Inspect(path)==stamp && File.ReadAllText(path)=="fixture","only prepared proofs, fixture untouched");
    }
}
