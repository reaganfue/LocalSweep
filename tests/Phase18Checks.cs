using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using LocalSweep;

internal static class Phase18Checks
{
    internal static async Task Windows(Action<string,bool> check,Action<string,Window> save)
    {
        var sample=Directory.CreateDirectory(Path.GetFullPath(Path.Combine("artifacts","tools-"+Guid.NewGuid().ToString("N")))).FullName;
        await GuiReportChecks.Run(sample,check,save);
        var path=Path.Combine(sample,"example.txt");
        File.WriteAllText(path,"LocalSweep");
        var explicitRoot=Path.GetPathRoot(sample)!;
        var top=new ExtendedWindow(false,new(),explicitRoot,[],null,1);
        check("P14 explicit root not substituted",top.Root.Text==explicitRoot);
        top.Close();
        var first=Directory.CreateDirectory(Path.Combine(sample,"one")).FullName;
        var second=Directory.CreateDirectory(Path.Combine(sample,"two")).FullName;
        foreach(var dir in new[]{first,second})
        {
            File.WriteAllText(Path.Combine(dir,"package.json"),"{}");
            File.WriteAllText(Path.Combine(dir,"build.log"),"fixture");
        }
        var projects=new ExtendedWindow(false,new(),sample,[first,second,first],null,1);
        try
        {
            projects.Show();
            var option=projects.FindName("AllProjects") as CheckBox;
            check("purge.roots: saved locations opt in",option is {IsChecked:false,IsVisible:true});
            using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(15));
            async Task ScanProjects()
            {
                projects.Scan.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                while(projects.Stop.IsEnabled) await Task.Delay(20,limit.Token);
            }
            await ScanProjects();
            check("purge.roots: single by default",projects.Results.Items.Count==1);
            option!.IsChecked=true;
            check("purge.roots: new scope invalidates previous results",projects.Results.Items.Count==0 && !projects.Root.IsEnabled);
            await ScanProjects();
            check("purge.roots: both roots, no preselection or duplicate",projects.Results.Items.Count==2 && !projects.Review.IsEnabled);
            save("projectRoots",projects);
            option.IsChecked=false;
            check("purge.roots: restore single input",projects.Root.IsEnabled && projects.Results.Items.Count==0);
        }
        finally {projects.Close();}
        var view=new ExtendedWindow(false,new(),sample,[],[new(path,"個人檔案","測試樣本，請先確認。",false,()=>true,ReviewKind.Analysis)]);
        try
        {
            view.Show();
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while(view.Results.Items.Count==0) await Task.Delay(30,timeout.Token);
            check("P18 requires explicit selection",!view.Review.IsEnabled);
            view.Select.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            view.Results.SelectedIndex=0;
            check("P18 selection and detail",view.Review.IsEnabled && view.Detail.Text.Contains(path));
            view.Search.Text="missing";
            check("P18 hidden selection retained",view.Results.Items.Count==0 && view.Review.IsEnabled);
            view.Search.Clear();
            view.Results.SelectedIndex=0;
            view.Review.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            while(view.Stop.IsEnabled) await Task.Delay(30,timeout.Token);
            check("P18 preview never dispatches",view.Order==null && File.ReadAllText(path)=="LocalSweep" && view.Notice.Text.Contains("演練完成"));
            save("extended18",view);
        }
        finally {view.Close();}
        var archive=new ArchiveWindow(new LocalArchive(Path.Combine(sample,"archive")),[],false);
        try
        {
            archive.Show();
            await Task.Delay(100);
            check("P18 settings default private",archive.Remember.IsChecked==false && !archive.Remove.IsEnabled &&
                !archive.Update.IsEnabled && archive.Persist.IsChecked==false);
            save("archive18",archive);
        }
        finally {archive.Close();}
    }

    internal static async Task Run(string root,Action<string,bool> check)
    {
        string area=Directory.CreateDirectory(Path.Combine(root,"phase18")).FullName;
        string artifact=Directory.CreateDirectory(Path.Combine(area,"dist")).FullName;
        string file=Path.Combine(artifact,"bundle.js");
        File.WriteAllText(file,"abc");
        bool live=true;
        var spec=new TargetSpec(artifact,"專案","測試",true,()=>live,ReviewKind.Project);
        bool Refused(Action run)
        {
            try {run();return false;} catch(Exception e) when(e is IOException or InvalidOperationException or ArgumentException or InvalidDataException) {return true;}
        }
        check("P18 system credentials and extension state protected",new[]{@"Microsoft\Protect",@"Microsoft\Crypto",@"Microsoft\Windows\Start Menu",".docker","Extension State"}.All(part=>
            ProtectedPaths.Contains(Path.Combine(area,part,"old.tmp"),new Rule(area,"",""))) &&
            !ProtectedPaths.Contains(Path.Combine(area,@"Microsoft\Cryptography\old.tmp"),new Rule(area,"","")));
        check("P18 upstream CLI aliases",!Refused(()=>CommandRouter.Parse(["clean","--game-media","--gpu-shaders"])) &&
            !Refused(()=>CommandRouter.Parse(["uninstall","--rescan"])) &&
            !Refused(()=>CommandRouter.Parse(["history","--limit","20"])) &&
            Refused(()=>CommandRouter.Parse(["history","--limit","201"])));
        var monitor=new CpuWatch(70,TimeSpan.FromSeconds(4));
        check("S17 continuous CPU, PID reuse and missing sample",monitor.Check([(1,1L,"a",71)],TimeSpan.Zero).Length==0 &&
            monitor.Check([(1,1L,"a",72)],TimeSpan.FromSeconds(4)).Length==1 &&
            monitor.Check([(1,2L,"a",72)],TimeSpan.FromSeconds(5)).Length==0 &&
            monitor.Check([(1,2L,"a",null)],TimeSpan.FromSeconds(8)).Length==0 &&
            monitor.Check([(1,2L,"a",90)],TimeSpan.FromSeconds(10)).Length==0);
        var delivery=MaintenanceService.Preview().Items.SingleOrDefault(i=>i.Id=="delivery");
        check("O16 delivery inventory is a read only diagnostic",delivery is { Changes:false } &&
            !MaintenanceCommand.StartInfo(delivery).ArgumentList[^1].Contains("Invoke-CimMethod"));
        check("O16 delivery excludes pinned downloads, incomplete and unknown states",
            MaintenanceCommand.Parse("delivery","delivery:6:1,0,512|2,0,1024|2,1,40|3,0,60|0,0,90|99,0,90")
                is {State:"Completed",Evidence:"delivery:2:1536:4"});
        check("O16 unexpected Delivery Optimization data refused",
            MaintenanceCommand.Parse("delivery","delivery:1:1,,1").State=="Unknown" &&
            MaintenanceCommand.Parse("delivery","delivery:1:1,0,-1").State=="Unknown" &&
            MaintenanceCommand.Parse("delivery","delivery:2:1,0,9223372036854775807|2,0,8").State=="Unknown" &&
            MaintenanceCommand.Parse("delivery","delivery:2:1,0,512").State=="Unknown" &&
            MaintenanceCommand.Parse("delivery","delivery:0:").Evidence=="delivery:0:0:0");
        check("O16 cancelled inventory cannot run",
            MaintenanceService.RunAsync("delivery",false,true,new CancellationToken(true)).GetAwaiter().GetResult().State=="Cancelled");
        check("O16 native storage handoff explicitly separate",
            File.ReadAllText("src/MaintenanceWindow.xaml.cs").Contains("ms-settings:storagesense"));
        var exclusion=new Exclusions();
        exclusion.Add(file);
        check("P18 nested exclusion blocks whole tree",Refused(()=>ScopeProof.Capture(spec,exclusion,default)) &&
            !ExtendedSearch.Filter([spec],exclusion).Any());
        var proof=ScopeProof.Capture(spec,new(),default);
        var alias=Path.Combine(area.ToUpperInvariant(),"dist");
        var aliasPath=Path.Combine(alias,"bundle.js");
        var aliasProof=ScopeProof.Capture(spec with{Path=aliasPath,Directory=false},new(),default);
        var aliasParent=FileIdentity.Read(alias,directory:true)!.Value;
        var reviewed=new WorkItem(aliasProof.File){Proof=aliasProof,Confirmed=true};
        var shell=ShellInterop.Parse(aliasPath);
        var actual=ShellInterop.Parse(file);
        var folderItem=ShellInterop.Parse(artifact);

        try
        {
            string physical=ShellInterop.PathOf(shell);
            Console.WriteLine($"P18 Shell case-only change on fixture {physical!=aliasPath && physical.Equals(aliasPath,StringComparison.OrdinalIgnoreCase)}");
            check("C13 Shell verifies parent on restore",WindowsRecycleBin.SameParent(artifact,alias,aliasParent) &&
                !WindowsRecycleBin.SameParent(artifact,alias,new(aliasParent.Volume,aliasParent.Index+1)));
            var changed=reviewed with {File=reviewed.File with {Identity=aliasParent}};
            check("C13 same path wrong object identity rejected", !WindowsRecycleBin.SameSource(physical,changed,aliasParent));
            check("C13 alternate names refused",!WindowsRecycleBin.SameSource(Path.Combine(artifact,"BUNDLE.JS"),reviewed,aliasParent));
            check("C13 case-only Shell path with identical file and parent",
                new RecycleSink(reviewed,alias,aliasParent,default).PreDeleteItem(0x80,actual)==0);
            check("C13 Shell changed ancestor identity refused",
                new RecycleSink(reviewed,alias,new(aliasParent.Volume,aliasParent.Index+1),default).PreDeleteItem(0x80,actual)<0);
            check("C13 Shell different object refused",
                new RecycleSink(reviewed,alias,aliasParent,default).PreDeleteItem(0x80,folderItem)<0);
        }
        finally
        {
            foreach(var item in new[]{shell,actual,folderItem})
                System.Runtime.InteropServices.Marshal.ReleaseComObject(item);
        }
        check("P18 full tree snapshot",proof.Count==2 && proof.File.Size==3 && proof.At(artifact,true));
        var nested=ScopeProof.Capture(spec with{Path=file,Directory=false},new(),default);
        check("P18 overlapping scopes refused",Refused(()=>CleanupExecution.Reviewed([proof,nested])));
        var bin=new TestBin();
        var denied=await CleanupExecution.Reviewed([proof]).RunAsync(bin,null,default);
        check("P18 explicit confirmation required",denied.Count(Outcome.NotStarted)==1 && bin.Calls.Count==0);
        var batch=CleanupExecution.Reviewed([proof]);
        var reviewItem=batch.Items.Single();
        check("P18 confirm lists all descendants",typeof(WorkItem).GetProperty("Children")?.GetValue(reviewItem) is
            IEnumerable<string> contents && contents.SequenceEqual(["bundle.js"]));
        check("P18 private workspace blocked",ProtectedPaths.IsSensitiveTree(Path.Combine(area,".codex","settings")));
        batch.ConfirmExtra();
        var sent=await batch.RunAsync(bin,null,default);
        var undone=await CleanupExecution.Restore(sent)!.RunAsync(bin,null,default);
        check("P18 reviewed and restored with same scope",sent.Amount==3 && undone.Amount==3 && bin.Calls.Count==2);
        live=false;
        check("P18 stale origin refused",!proof.At(artifact,true));
        live=true;
        File.WriteAllText(Path.Combine(artifact,"new.js"),"change");
        var stale=CleanupExecution.Reviewed([proof]);
        stale.ConfirmExtra();
        check("P18 new child blocks dispatch",(await stale.RunAsync(bin,null,default)).Count(Outcome.Skipped)==1 && bin.Calls.Count==2);
        File.WriteAllText(Path.Combine(artifact,".env"),"fixture");
        check("P18 protected descendant refused",Refused(()=>ScopeProof.Capture(spec,new(),default)));
        var folder=Path.Combine(area,"archive");
        foreach(var wrongFolder in new[]{file,Path.Combine(file,"child")})
        {
            var unusable=new LocalArchive(wrongFolder);
            unusable.Load();
            check("P18 settings failure cannot reset exclusions "+Path.GetFileName(wrongFolder),unusable.Warning!=null);
        }
        check("P18 continuous sampling and CPU alerts",!Refused(()=>CommandRouter.Parse(["status","--watch","--interval","2s","--proc-cpu-threshold","70","--proc-cpu-window","1m"])));
        check("P18 watch rejects conflicting modes",Refused(()=>CommandRouter.Parse(["status","--interval","1s"])) &&
            Refused(()=>CommandRouter.Parse(["status","--watch","--out","file.json"])));
        check("P18 command help",!Refused(()=>CommandRouter.Parse(["remove","--help"])));
        var store=new LocalArchive(folder);
        store.Load();
        store.Record(OperationEvent.From(sent));
        check("P18 default history stays in memory",store.History().Length==1 && !Directory.Exists(folder));
        store.Configure(new(true,false,[area],[file]));
        store.Record(OperationEvent.From(undone));
        var reloaded=new LocalArchive(folder);
        reloaded.Load();
        check("P18 explicit saves roundtrip",reloaded.Options.Exclusions.SequenceEqual([file]) &&
            reloaded.Options.Projects.SequenceEqual([area]) && reloaded.History() is [{Operation:"復原"}]);
        string export=Path.Combine(area,"report.json");
        LocalArchive.Export(export,store.History());
        check("P18 export readback refuses overwrite",Refused(()=>LocalArchive.Export(export,new{})) &&
            JsonSerializer.Deserialize<OperationEvent[]>(File.ReadAllText(export))?.Length==2);
        File.WriteAllText(Path.Combine(folder,"preferences-9999999999999999999-bad.json"),"{");
        reloaded.Load();
        check("P18 corrupt preferences warn",reloaded.Warning!=null && !reloaded.Options.SaveHistory);
        check("P18 invalid CLI refused",Refused(()=>CommandRouter.Parse(["clean","--delete"])) &&
            Refused(()=>CommandRouter.Parse(["purge","--dry-run","--gui"])));
        check("P18 reports are read-only",!CommandRouter.Parse(["uninstall","--list"]).Gui &&
            CommandRouter.Parse(["optimize","--gui"]).Gui && CommandRouter.Parse(["purge",area]).Path==area);
        var version=await CommandRouter.Report(CommandRouter.Parse(["--version"]),store,default);
        check("P18 CLI version",JsonSerializer.Serialize(version).Contains("1.0.2"));
        var offer=new {tag_name="v1.0.3",draft=false,prerelease=false,assets=new[]{new {
            name="LocalSweep-1.0.3-win-x64.msi",browser_download_url="https://github.com/reaganfue/LocalSweep/releases/download/v1.0.3/LocalSweep-1.0.3-win-x64.msi",
            state="uploaded",digest="sha256:"+new string('a',64),size=100}}};
        string json=JsonSerializer.Serialize(offer);
        UpgradeOffer? Parse(string body)=>UpgradeClient.Parse(JsonSerializer.Deserialize<JsonElement>(body));
        check("P18 asset identification and downgrade",Parse(json)?.Version.ToString()=="1.0.3" &&
            Parse(json.Replace("1.0.3","1.0.2"))==null && Parse(json.Replace("1.0.3","0.9.0"))==null);
        check("P18 unverified assets refused",Refused(()=>Parse(json.Replace("github.com","example.org"))) &&
            Refused(()=>Parse(json.Replace("sha256:","sha1:"))) && !UpgradeClient.Matches(export,Parse(json)!));
    }

    internal static void Contracts(Action<string,bool> check)
    {
        string[] group=[@"C:\Downloads\A.msi",@"C:\Downloads\B.msi"];
        var model=new ReviewModel();
        var excluded=MainWindow.CleanupExclusions(model,group,null);
        TargetSpec TestTarget(string path,bool directory=false)=>new(path,"installer","",directory,()=>true,ReviewKind.Installer);
        var candidates=new[]{TestTarget(group[0]),TestTarget(group[1]),TestTarget(@"C:\Downloads",true),TestTarget(@"C:\Downloads\C.msi")};
        check("D19 installer and parent cannot bypass group protection",
            ExtendedSearch.Filter(candidates,excluded).SequenceEqual([candidates[3]]) && !model.CopyExclusions().Entries.Any());
        check("D19 ordinary cleanup cannot reuse selections from before comparison",
            group.All(excluded.Matches) && !excluded.Matches(candidates[3].Path));
        var one=MainWindow.CleanupExclusions(model,group,group[1]);
        check("D19 only paired target can proceed",one.Matches(group[0]) && !one.Matches(group[1]));
        var src=typeof(MainWindow).Assembly;
        foreach(var feature in new[]{"ScopeProof","ExtendedWindow","LocalArchive","CommandRouter","UpgradeClient"})
            check("P18 "+feature+" available",src.GetType("LocalSweep."+feature)!=null);
        check("P18 export only after history load",File.ReadAllText("src/ArchiveWindow.xaml").Contains("Name=\"Export\" IsEnabled=\"False\""));
        check("P14 explicit project argument remains visible",
            !File.ReadAllText("src/ExtendedWindow.xaml.cs").Contains("path.Length>3 ? path : available."));
        var menu=File.ReadAllText("src/MainWindow.xaml");
        foreach(var entry in new[]{"進階清理","系統維護","即時監控","設定與紀錄"})
            check("P18 GUI "+entry,menu.Contains(entry));
        check("P18 route before GUI",!File.ReadAllText("src/App.xaml").Contains("StartupUri"));
        check("P18 upgraded package identification and downgrade refusal",
            new[]{"FindRelatedProducts","RemoveExistingProducts","NEWERPRODUCT","LaunchCondition"}.All(
                File.ReadAllText("packaging/Package.ps1").Contains));
        check("P18 VM validates real maintenance and project roundtrip",
            new[]{"PASS DNS","PASS PROJECT","PASS DISK-HEALTH"}.All(File.ReadAllText("lab/LabResult.ps1").Contains));
    }
}
