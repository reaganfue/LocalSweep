using System.IO;
using LocalSweep;

internal static class CatalogChecks
{
    internal static async Task Run(string folder, Action<string,bool> check)
    {
        string Full(string path) => Path.Combine(folder,path);
        string Seed(string path,int age=120)
        {
            var file=Full(path);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllBytes(file,[1,2,3,4]);
            File.SetCreationTimeUtc(file,DateTime.UtcNow.AddDays(-age));
            File.SetLastWriteTimeUtc(file,DateTime.UtcNow.AddDays(-age));
            return file;
        }
        var expected=new Dictionary<string,(string Group,RuleAccess Access)>();
        void Expect(string group,RuleAccess access,params string[] paths)
        {
            foreach (var path in paths) expected.Add(Seed(path),(group,access));
        }

        const string profile=@"Local\Google\Chrome\User Data\Profile 23";
        const string teams=@"Local\Packages\MSTeams_8wekyb3d8bbwe\LocalCache\Microsoft\MSTeams\EBWebView";
        Expect("瀏覽器",RuleAccess.Recycle,
            profile+@"\Cache\Cache_Data\nested\index",profile+@"\Code Cache\js\data",profile+@"\GPUCache\shader",
            @"Local\Google\Chrome\User Data\ShaderCache\index",
            @"Local\Microsoft\Edge\User Data\Profile 1\Cache\Cache_Data\data",
            @"Local\BraveSoftware\Brave-Browser\User Data\Default\Code Cache\js\index",
            @"Roaming\Opera Software\Opera Stable\Cache\Cache_Data\data",
            @"Local\Opera Software\Opera Stable\Default\GPUCache\index",
            @"Local\Mozilla\Firefox\Profiles\abc.default-release\cache2\entries\data",
            @"Local\Mozilla\Firefox\Profiles\xyz.work\startupCache\index");
        Expect("應用程式",RuleAccess.Recycle,
            @"Roaming\discord\Cache\Cache_Data\index",@"Roaming\Slack\Code Cache\js\index",
            @"Roaming\Microsoft\Teams\GPUCache\index",teams+@"\Default\Cache\Cache_Data\index",
            @"Roaming\Code\CachedData\version\entry",@"Roaming\Code\GPUCache\index");
        Expect("顯示卡",RuleAccess.Confirm,
            @"Local\D3DSCache\index",@"Local\NVIDIA\DXCache\shader",@"Local\NVIDIA\GLCache\shader",
            @"Local\NVIDIA Corporation\NV_Cache\shader",@"Local\AMD\DXCache\shader",@"Local\AMD\GLCache\shader",
            @"Local\AMD\VkCache\shader",@"Local\Intel\ShaderCache\shader",@"Roaming\Intel\ShaderCache\shader");
        Expect("開發工具",RuleAccess.AnalyzeOnly,
            @"Local\npm-cache\_cacache\content-v2\data",@"Local\pnpm\store\v3\files\data",
            @"Local\Yarn\Cache\v6\package\data",@"Profile\.cargo\registry\cache\host\pkg.crate",
            @"Profile\.bun\install\cache\pkg\index.js",@"Local\NuGet\plugins-cache\entry.dat",
            @"Local\pip\Cache\http\a\index");
        Expect("Windows",RuleAccess.AnalyzeOnly,
            @"Windows\Temp\old.tmp",@"Windows\Temp\MSIABC.LOG",@"Local\Temp\msi12.log",
            @"ProgramData\Microsoft\Windows\WER\ReportQueue\entry\report.wer",
            @"ProgramData\Microsoft\Windows\WER\ReportArchive\entry\dump.dmp",
            @"Local\Microsoft\Windows\Explorer\thumbcache_96.db",
            @"Windows\SoftwareDistribution\Download\package\update.cab");

        foreach (var path in new[] {
            profile+@"\History",profile+@"\Login Data",profile+@"\Network\Cookies",profile+@"\Bookmarks",
            profile+@"\Extensions\Cache\Cache_Data\index",profile+@"\Cache\Cache_Data\Cookies",
            @"Local\Google\Chrome\User Data\Profile XX\Cache\Cache_Data\index",
            @"Local\Google\Chrome\User Data\Other\Profile 1\Cache\Cache_Data\index",
            @"Roaming\Mozilla\Firefox\Profiles\abc.default-release\cache2\entry",
            @"Roaming\Code\User\workspaceStorage\Cache\index",@"Roaming\Slack\IndexedDB\db",
            @"Roaming\discord\Local Storage\index",teams+@"\Default\Service Worker\CacheStorage\data",
            @"Profile\.cargo\registry\src\pkg\lib.rs",@"Profile\.nuget\packages\pkg.nupkg",
            @"Windows\SoftwareDistribution\DataStore\data.edb",@"Windows\Installer\setup.msi",
            @"Local\Microsoft\Windows\Explorer\iconcache_32.db",
            @"Local\Microsoft\Windows\Explorer\sub\thumbcache_32.db",
            @"Local\Microsoft\Windows\Explorer\thumbcache_32.db.bak" }) Seed(path);
        Seed(@"Local\Temp\MSIrecent.log",15);
        Seed(profile+@"\GPUCache\recent",2);
        var overlap=Seed(@"Local\Temp\nvidia corporation\nv_cache\shader.log");

        var roots=new RuleRoots(Full("Local"),Full("Roaming"),Full("Profile"),Full("Windows"),Full("ProgramData"));
        Rule[] Resolve(string scope)
        {
            var rules=RuleCatalog.ForScope(scope,roots,default,out int errors);
            check("F7.2-5 missing optional roots are normal",errors==0);
            return rules;
        }
        async Task<Candidate[]> Scan(string scope)
        {
            var scanner=new Scanner(engine:Full("missing.exe")) { Locations=roots };
            return (await scanner.ScanAsync(scope,default)).Preview!.Items;
        }

        var all=await Scan(folder);
        var fault=new Scanner(engine:Full("missing.exe"))
        {
            Locations=roots,
            ReadDirectory=dir=>dir.FullName==Full(@"ProgramData\Microsoft\Windows\WER\ReportQueue")
                ? throw new UnauthorizedAccessException() : dir.EnumerateFileSystemInfos()
        };
        var partial=(await fault.ScanAsync(folder,default)).Preview!;
        var review=new ReviewModel();
        var prior=new Preview(all,0);
        review.Reset(prior);
        review.SetAll(review.Rows,true);
        var selected=review.SelectedSize;
        var comparison=ScanComparison.Compare(review.Capture(folder,prior),partial,default);
        check("F7.5 denied report folder reports incomplete and later groups survive",
            partial.ReadErrors==1 && partial.Skipped>=1 && partial.Items.Length==all.Length-1 &&
            partial.Items.Any(i=>i.Rule.Id=="windows.thumbs") &&
            !comparison.CanApply);
        check("F7.5 comparing incomplete scan cannot change prior selection",
            !review.TryApply(comparison.Prepare(true,default),folder,default) && selected!="0 B" &&
            review.SelectedSize==selected && review.Total==all.Sum(i=>i.Size) && review.Rows.Length==all.Length);
        bool Overlap(Candidate item) => item.Path.Equals(overlap,StringComparison.OrdinalIgnoreCase);
        check("F7.4 nested NVIDIA Temp path appears once with extra consent across casing",
            all.Where(Overlap).ToArray() is [{ Rule.Access:RuleAccess.Confirm, Rule.Group:"顯示卡" }]);
        var items=all.Where(i=>!Overlap(i)).ToArray();
        var allowed=all.Where(i=>i.Rule.Access is RuleAccess.Recycle or RuleAccess.Confirm).ToArray();
        check("F7.1 built-in reconstruction rejects elevated permissions and altered identities",
            allowed.Length>0 && allowed.All(i=>WindowsRecycleBin.MatchesCatalog(i,roots) &&
            !WindowsRecycleBin.MatchesCatalog(i with { Rule=i.Rule with {Id="fake"} },roots)) &&
            all.Where(i=>i.Rule.Access==RuleAccess.AnalyzeOnly).All(i=>!WindowsRecycleBin.MatchesCatalog(i with
                {Rule=i.Rule with {Access=RuleAccess.Recycle}},roots)));
        var shader=all.Single(Overlap);
        var broad=Resolve(shader.Path).Single(r=>r.Id=="user.temp");
        check("F7.4 cannot forge a less restricted Temp log under the GPU root",
            !WindowsRecycleBin.MatchesCatalog(shader with {Rule=broad},roots) &&
            !WindowsRecycleBin.MatchesCatalog(shader with {Rule=shader.Rule with {Access=RuleAccess.Recycle}},roots));
        var byPath=items.ToDictionary(i=>i.Path);
        foreach (var pair in new[]{("7.2","瀏覽器"),("7.3","應用程式"),("7.4","顯示卡"),("7.4","開發工具"),("7.5","Windows")})
        {
            var wanted=expected.Where(p=>p.Value.Group==pair.Item2).ToArray();
            check($"F{pair.Item1} known roots, restrictions and stable IDs for {pair.Item2}",wanted.All(p=>
                byPath.TryGetValue(p.Key,out var file) && file.Rule.Group==p.Value.Group &&
                file.Rule.Access==p.Value.Access && !string.IsNullOrWhiteSpace(file.Rule.Id) &&
                (pair.Item1 is not ("7.2" or "7.3") || !string.IsNullOrWhiteSpace(file.Rule.Owners))));
        }
        check("F7.2-5 no protected, near-miss, recent, source or installer paths",items.All(i=>expected.ContainsKey(i.Path)));
        check("F7.2 Firefox lock uses the matching roaming profile",items.Any(i=>
            i.Rule.LockPath==Full(@"Roaming\Mozilla\Firefox\Profiles\abc.default-release\parent.lock")));
        var leaf=Full(profile+@"\Cache\Cache_Data\nested");
        var nested=await Scan(leaf);
        check("F7.2 same rule when starting inside profile cache and resolving a single file",
            nested.Length==1 && byPath.TryGetValue(Path.Combine(leaf,"index"),out var original) &&
            ScanComparison.SameRule(original.Rule,nested[0].Rule) &&
            Resolve(original.Path).Any(rule=>ScanComparison.SameRule(original.Rule,rule)));
        check("F7.5 thumbnail filter cannot be bypassed by starting in a child folder",
            (await Scan(Full(@"Local\Microsoft\Windows\Explorer\sub"))).Length==0);
        check("F7.2-5 reject user data and preserve isolated fixture bytes",
            expected.Keys.All(path=>File.ReadAllBytes(path).SequenceEqual(new byte[]{1,2,3,4})));

        var gpu=Path.GetDirectoryName(overlap)!;
        foreach(var suffix in new[]{"tmp","temp","bin"}) Seed(Path.Combine(gpu,"shader."+suffix));
        var shared=await Scan(gpu);
        var selectedGpu=new ReviewModel();
        selectedGpu.Reset(new(shared,0));
        selectedGpu.SetAll(selectedGpu.Rows,true);
        var rehearsal=await selectedGpu.PrepareDryRun(gpu).RunAsync(null,default);
        var choices=rehearsal.Plan.Options;
        check("F7.1 NVIDIA Temp keeps stricter impact for tmp and temp plus GPU consent",
            shared.Length==4 && shared.All(i=>i.Rule.Access==RuleAccess.Confirm) &&
            choices[0].Bytes==4 && choices[1].Bytes==12 && choices[2].Bytes==16 &&
            rehearsal.Plan.Rows.All(row=>row.Impact== (Path.GetExtension(row.File.Path) switch
                {".log"=>Impact.Preserve,".bin"=>Impact.Rebuildable,_=>Impact.Confirm})));
        check("F7.1 native reconstruction checks the effective impact",
            shared.All(i=>WindowsRecycleBin.MatchesCatalog(i,roots)) &&
            shared.Where(i=>i.Path.EndsWith(".tmp") || i.Path.EndsWith(".temp")).All(i=>
                !WindowsRecycleBin.MatchesCatalog(i with { Rule=i.Rule with { Impact=Impact.Rebuildable } },roots)));
        check("F7.4 strict strategy still demands extra consent",
            selectedGpu.TryPublish(rehearsal,gpu,default) &&
            CleanupExecution.Prepare(selectedGpu,gpu,selectedGpu.LastSimulation,0) is { ExtraCount:1 } &&
            CleanupExecution.Prepare(selectedGpu,gpu,selectedGpu.LastSimulation,1) is { ExtraCount:3 });
    }
}
