using System.IO;
using System.Security.Principal;
using LocalSweep;

internal static class ExtendedRulesChecks
{
    internal static void Run(Action<string,bool> check)
    {
        var folder=Path.GetFullPath(Path.Combine("artifacts","rules18-checks",Guid.NewGuid().ToString("N")));
        string Full(string name)=>Path.Combine(folder,name);
        string Seed(string name,string data="fixture",int days=120)
        {
            var file=Full(name);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file,data);
            var stamp=DateTime.UtcNow.AddDays(-days);
            File.SetCreationTimeUtc(file,stamp);
            File.SetLastWriteTimeUtc(file,stamp);
            return file;
        }

        var roots=new RuleRoots(Full("Local"),Full("Roaming"),folder,Full("Windows"),Full("ProgramData"));
        var token=CancellationToken.None;
        string[] caches=[
            Seed(@"Local\Temp\a.tmp"),Seed(@"Local\VulkanCache\shader.bin"),
            Seed(@"Roaming\Qoder\Code Cache\js\index"),Seed(@"Local\JetBrains\IDE2026\index\map"),
            Seed(@"Local\Battle.net\BrowserCaches\Default\GPUCache\data_0"),
            Seed(@"Local\Microsoft\Windows\WER\ReportArchive\AppCrash_Sample\Report.wer"),
            Seed(@"Local\360Chrome\Chrome\User Data\Profile 1\DawnWebGPUCache\index")
        ];
        string[] never=[
            Seed(@"Local\Temp\other.txt"),Seed(@"Local\VulkanCache\id_rsa"),Seed(@"Local\Temp\fresh.tmp",days:1),
            Seed(@"Roaming\Qoder\Code Cache\Cookies"),Seed(@"Local\Microsoft\Windows\WER\ReportArchive\notes.txt"),
            Seed(@"Local\JetBrains\IDE2026\projects\source.cs"),Seed(@"Local\Temp\MSI-new.log",days:14),
            Seed(@"Windows\System32\logs\record.log"),Seed(@"Windows\Logs\CBS\CBS.log"),
            Seed(@"Roaming\Qoder\Local Storage\index"),Seed(@"Local\Temp\old.tmp\credentials.json"),
            Seed(@"Local\VulkanCache\report.docx"),Seed(@"Roaming\Qoder\Code Cache\account.pst")
        ];
        string media=Seed(@"Videos\Captures\clip.mp4");
        string young=Seed(@"Videos\Captures\young.mp4",days:89);
        string system=Seed(@"Windows\Temp\LocalSweep-"+Guid.NewGuid().ToString("D")+@"\sample.tmp");
        string shared=Seed(@"Local\pnpm\store\pack");
        string active=Seed(@"Local\Microsoft\Windows\WER\ReportQueue\AppCrash_Other\Report.wer");
        Seed(@"Local\Microsoft\Windows\WER\ReportQueue\AppCrash_Other\dump.dmp",days:2);
        var sibling=Seed(@"Local\Microsoft\Windows\WER\ReportArchive\AppCrash_Sample\dump.dmp");
        var archived=Path.GetDirectoryName(caches[5])!;
        Directory.SetCreationTimeUtc(archived,DateTime.UtcNow.AddDays(-30));
        Directory.SetLastWriteTimeUtc(archived,DateTime.UtcNow.AddDays(-30));
        string driver=Seed(@"NVIDIA\DisplayDriver\old\archive.exe");
        using var cts=new CancellationTokenSource();
        var scan=ExtendedRules.CleanAt(roots,false,false,cts.Token,new(Shaders:true)).ToArray();
        cts.Cancel();
        foreach (var path in caches)
            check("C13 cache "+Path.GetRelativePath(folder,path),scan.Count(row=>row.Path==path)==1);
        check("C13 opted out by default",scan.Length>0 && scan.All(row=>row.Path!=media && row.Path!=system));
        check("C13 shared store held",scan.Any(row=>Scanner.Within(shared,row.Path) && row.Hold!=null && !row.StillValid()));
        check("C13 retain active error report",scan.Any(row=>row.Path==active && row.Hold!=null && !row.StillValid()));
        var first=scan.Single(r=>r.Path==caches[5]);
        var second=scan.Single(r=>r.Path==sibling);
        Directory.SetLastWriteTimeUtc(archived,DateTime.UtcNow);
        check("C13 recent WER directory without receipt stays protected",!second.StillValid());
        (typeof(ExtendedTarget).GetProperty("Recycled")?.GetValue(first) as Action)?.Invoke();
        check("C13 WER receives verified sibling timestamp",first.Hold==null && second.StillValid());
        Seed(@"Local\Microsoft\Windows\WER\ReportArchive\AppCrash_Sample\pending.tmp",days:0);
        check("C13 WER rejects new activity despite receipt",!second.StillValid());
        var old=scan.SingleOrDefault(row=>row.Path==caches[0]);
        check("C13 validation independent of previous scan token",old?.Hold==null && old?.StillValid()==true);
        File.SetLastWriteTimeUtc(caches[0],DateTime.UtcNow);
        check("C13 changed time rejected",old?.StillValid()==false);
        var opted=ExtendedRules.CleanAt(roots,true,true,token,new(Shaders:true)).ToArray();
        using var identity=WindowsIdentity.GetCurrent();
        bool elevated=new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        check("C13 elevated check at both boundaries",opted.Any(row=>row.Path==system &&
            (row.Hold==null)==elevated && row.StillValid()==elevated));
        check("C13 driver archive isolated and held",opted.Any(row=>Scanner.Within(driver,row.Path) && row.Hold!=null));
        check("C13 media age",opted.Any(row=>row.Path==media) && opted.All(row=>row.Path!=young));
        check("C13 sensitive and unrelated files protected",opted.Length>0 &&
            opted.All(row=>row.Hold!=null || !never.Any(path=>Scanner.Within(path,row.Path))));

        var downloads=Full("Downloads");
        string valid=InstallerChecks.Create(downloads).Single(path=>path.EndsWith(".msi"));
        var cutoff=DateTime.UtcNow.AddDays(-14);
        File.SetCreationTimeUtc(valid,cutoff);
        File.SetLastWriteTimeUtc(valid,cutoff);
        Seed(@"Downloads\fake.msi");
        Seed(@"Downloads\folder\hidden.msi");
        string current=downloads;
        var setup=ExtendedRules.InstallersAt(roots with {DownloadsPath=()=>current},token).ToArray();
        check("C13 installer direct 14-day real MSI only",setup.Where(row=>row.Hold==null)
            .Select(row=>row.Path).SequenceEqual([valid]));
        var installer=setup.SingleOrDefault(row=>row.Path==valid);
        check("C13 MSI verified",installer?.StillValid()==true);
        current=Full("OtherDownloads");
        check("C13 redirected Downloads",installer?.StillValid()==false);
        current=downloads;
        using (var locked=File.Open(valid,FileMode.Open,FileAccess.Read,FileShare.None))
            check("C13 MSI held",installer?.StillValid()==false);
        File.SetCreationTimeUtc(valid,DateTime.UtcNow);
        check("C13 newly copied old MSI",installer?.StillValid()==false &&
            ExtendedRules.InstallersAt(roots,token).All(row=>row.Path!=valid));

        Seed(@"projects\demo\package.json","{\"scripts\":{\"build\":\"vite build\"}}");
        Seed(@"projects\demo\composer.json","{}");
        Seed(@"projects\demo\requirements.txt","pytest");
        Seed(@"projects\demo\Cargo.toml","[package]");
        Seed(@"projects\demo\build.gradle");
        Seed(@"projects\demo\example.csproj","<Project/>");
        string[] artifacts=[
            @"node_modules\fixture\package.json",@"vendor\composer\installed.json",
            @".venv\pyvenv.cfg",@"venv\pyvenv.cfg",@"__pycache__\demo.cpython-312.pyc",
            @".pytest_cache\CACHEDIR.TAG",@"target\.rustc_info.json",@"build\CMakeCache.txt",
            @"dist\index.js",@".next\BUILD_ID",@".nuxt\tsconfig.json",@".turbo\cache\a.tar.zst",
            @".parcel-cache\data.mdb",@"bin\Debug\net10.0\example.dll",@"obj\project.assets.json",
            @".gradle\8.4\checksums\checksums.lock","build.log"
        ];
        foreach(var path in artifacts) Seed(@"projects\demo\"+path,"{}");
        string code=Seed(@"projects\demo\node_modules\fixture\index.js");
        Seed(@"projects\demo\demo.py");
        foreach (var kind in new[]{".venv","venv"}) Seed(@"projects\demo\"+kind+@"\Scripts\python.exe");
        Seed(@"projects\nomarker\node_modules\fixture\package.json","{}");
        Seed(@"projects\guarded\package.json","{}");
        Seed(@"projects\guarded\dist\index.js");
        Seed(@"projects\guarded\node_modules\fixture\package.json","{}");
        Seed(@"projects\guarded\node_modules\fixture\.env.local");
        Seed(@"projects\guarded\vendor\extra\secret.key");
        Seed(@"projects\guarded\.next\.git\config");
        Seed(@"projects\invalid\package.json","broken");
        Seed(@"projects\invalid\node_modules\fixture\package.json","{}");
        Seed(@"projects\badgit\package.json","{}");
        Seed(@"projects\badgit\.git","unknown");
        Seed(@"projects\badgit\node_modules\fixture\package.json","{}");
        Seed(@"projects\mixed\package.json","{\"scripts\":{\"build\":\"vite build\"}}");
        Seed(@"projects\mixed\node_modules\fixture\package.json","{}");
        Seed(@"projects\mixed\node_modules\mine\notes.txt");
        Seed(@"projects\mixed\dist\index.js");
        Seed(@"projects\mixed\dist\manual.cs");
        Seed(@"projects\mixed\.next\BUILD_ID");
        Seed(@"projects\mixed\.next\invoice.xlsx");
        Seed(@"projects\mixed\unrelated\1\2\3\package.json","{}");
        Seed(@"projects\mixed\unrelated\1\2\3\node_modules\fixture\package.json","{}");
        using var source=new CancellationTokenSource();
        var projects=ExtendedRules.Projects(Full("projects"),source.Token).ToArray();
        source.Cancel();
        foreach (var item in artifacts)
        {
            string category=item.Split('\\')[0];
            check("P14 artifact "+category,projects.Count(row=>row.Path==Full(@"projects\demo\"+category) && row.Hold==null)==1);
        }
        check("P14 marker, content and repository protection",projects.Length>0 &&
            projects.All(row=>row.Hold!=null || Scanner.Within(row.Path,Full(@"projects\demo"))));
        foreach (string kind in new[]{"node_modules","dist",".next"})
            check("P14 preserve mixed contents "+kind,projects.Any(row=>row.Path==Full(@"projects\mixed\"+kind) &&
                row.Hold!=null && !row.StillValid()));
        check("P14 project depth",projects.All(row=>!row.Path.Contains(@"\unrelated\")));
        bool canceled=false;
        try { ExtendedRules.Projects(Full("projects"),source.Token).FirstOrDefault(); }
        catch (OperationCanceledException) { canceled=true; }
        check("P14 cancellation",canceled);
        bool rejected=false;
        try { ExtendedRules.Projects(Full(@"projects\demo\node_modules"),token).FirstOrDefault(); }
        catch (IOException) { rejected=true; }
        check("P14 do not descend into dependency root",rejected);
        var modules=projects.SingleOrDefault(row=>row.Path==Full(@"projects\demo\node_modules"));
        check("P14 fresh verification",modules?.StillValid()==true);
        using (var locked=File.Open(code,FileMode.Open,FileAccess.Read,FileShare.None))
            check("P14 locked child",modules?.StillValid()==false);
        Seed(@"projects\demo\node_modules\fixture\.git\config");
        check("P14 nested repository after selection",modules?.StillValid()==false);
        File.WriteAllText(Full(@"projects\demo\package.json"),"{}");
        check("P14 build script removed",projects.SingleOrDefault(row=>row.Path==Full(@"projects\demo\dist"))?.StillValid()==false);
        ParitySampleChecks.Run(check,Full,Seed);
        ExpandedRulesChecks.Run(check,roots,Seed,valid,elevated);
    }
}
