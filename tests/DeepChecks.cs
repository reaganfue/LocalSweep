using System.IO;
using LocalSweep;

internal static class DeepChecks
{
    internal static async Task Run(Action<string,bool> check)
    {
        await InstallerChecks.Run(check);
        var folder=Directory.CreateDirectory(Path.GetFullPath(Path.Combine("artifacts","deep",Guid.NewGuid().ToString("N")))).FullName;
        string Full(string relative)=>Path.Combine(folder,relative);
        var roots=new RuleRoots(Full("Local"),Full("Roaming"),folder,Full("Windows"),Full("ProgramData"));
        var scanner=new Scanner(engine:Full("absent.exe")) { Locations=roots };
        string Seed(string relative,int age=120)
        {
            var name=Full(relative);
            Directory.CreateDirectory(Path.GetDirectoryName(name)!);
            File.WriteAllBytes(name,[1,2,3,4,5]);
            var then=DateTime.UtcNow.AddDays(-age);
            File.SetCreationTimeUtc(name,then);
            File.SetLastWriteTimeUtc(name,then);
            return name;
        }
        var marker=Seed(@"web\package.json");
        Seed(@"proj\Demo.csproj");
        Seed(@"py\main.py");
        string[] build=[
            Seed(@"web\.next\cache\webpack\client\0.pack"), Seed(@"web\node_modules\.cache\babel-loader\entry.json"),
            Seed(@"py\__pycache__\main.cpython-312.pyc"),Seed(@"proj\obj\project.assets.json")];
        string[] downloads=InstallerChecks.Create(Full("Downloads"));
        var originals=downloads.ToDictionary(p=>p,File.ReadAllBytes);
        Seed(@"Downloads\missing.zip.crdownload");
        foreach(var item in new[]{@"web\src\main.js",@"web\node_modules\pkg\index.js",@"web\.next\cache\secret.env",
            @"other\.next\cache\webpack\client\0.pack",@"py\__pycache__\lost.cpython-312.pyc",
            @"proj\obj\important.json",@"proj\bin\release.exe",@"Windows\web\package.json",
            @"Windows\web\.next\cache\webpack\client\0.pack",@"Downloads\work.exe",@"Downloads\sub\setup.exe",
            @"Other\Downloads\ToolSetup.exe",@"Downloads\notsetupnotes.exe",@"Downloads\data.zip"}) Seed(item);
        Seed(@"Downloads\new.msi",15);
        Seed(@"web\node_modules\.cache\babel-loader\fresh.json",1);
        var baseline=(await scanner.ScanAsync(folder,default)).Preview!;
        check("D8 ordinary scan remains opt-in",baseline.Items.Length==0);
        var result=(await scanner.ScanAsync(folder,default,true)).Preview!;
        check("D8 Node Python .NET verified output",build.All(path=>result.Items.Any(f=>f.Path==path)));
        check("I8 five distinct installer formats",downloads.All(path=>result.Items.Any(f=>f.Path==path)));
        check("D8 I8 no ordinary files, nested downloads or unmarked fake projects",
            result.Items.Length==build.Length+downloads.Length &&
            result.Items.All(f=>build.Contains(f.Path) || downloads.Contains(f.Path)));
        check("D8 I8 separate consent and rebuilt authority",
            result.Items.Length>0 && result.Items.All(f=>f.Rule.Access==RuleAccess.Confirm &&
                WindowsRecycleBin.MatchesCatalog(f,roots) && !WindowsRecycleBin.MatchesCatalog(f with
                    {Rule=f.Rule with {Access=RuleAccess.Recycle}},roots)));
        var inner=Path.GetDirectoryName(build[0])!;
        var child=(await scanner.ScanAsync(inner,default,true)).Preview!;
        check("D8 starting inside marked cache yields same rule",child.Items is [var entry] &&
            entry.Path==build[0] && result.Items.Any(f=>f.Path==entry.Path && ScanComparison.SameRule(f.Rule,entry.Rule)));
        string? actual=Full("Downloads");
        var custom=roots with {DownloadsPath=()=>actual};
        var downloadScan=new Scanner(engine:Full("absent.exe")) {Locations=custom};
        var packages=(await downloadScan.ScanAsync(folder,default,true)).Preview!;
        var installer=packages.Items.FirstOrDefault(i=>i.Path==downloads[0]);
        if (installer!=null)
        {
            var altered=installer with { Rule=new(folder,"unregistered","") };
            check("D8 unrelated rule cannot bypass recovery boundary with a receipt",
                !WindowsRecycleBin.Allowed(altered,new([1],"missing",default) { Original=altered }));
            check("I8 recovery receipt belongs to its original candidate only",
                WindowsRecycleBin.Allowed(installer,new([1],"missing",default) { Original=installer }) &&
                !WindowsRecycleBin.Allowed(installer,new([1],"missing",default) { Original=altered }));
        }
        var review=new ReviewModel();
        review.Reset(packages);
        review.SetAll(review.Rows.Where(r=>r.File.Rule.Group=="安裝檔"),true);
        var dry=await review.PrepareDryRun(folder).RunAsync(null,default);
        var published=review.TryPublish(dry,folder,default);
        var request=CleanupExecution.Prepare(review,folder,review.LastSimulation,1);
        check("I8 installer confirmation and mode retained",published && request is {DeepScan:true, ExtraCount:5});
        var comparison=ScanComparison.Compare(review.Capture(folder,packages),packages,default);
        check("D8 cannot replace deep scan with ordinary scan during comparison",
            !ScanComparison.Compare(review.Capture(folder,packages),baseline,default).CanApply);
        actual=Full(@"Other\Downloads");
        var redirected=(await downloadScan.ScanAsync(folder,default,true)).Preview!;
        check("I8 redirected known folder supersedes former Downloads",
            redirected.Items.Any(i=>i.Path==Full(@"Other\Downloads\ToolSetup.exe")) &&
            !redirected.Items.Any(i=>downloads.Contains(i.Path)) && installer!=null &&
            !WindowsRecycleBin.MatchesCatalog(installer,custom) && comparison.Prepare(true,default)?.Count==0);
        actual=null;
        var invalid=(await downloadScan.ScanAsync(folder,default,true)).Preview!;
        check("I8 unavailable location cannot authorize former files",
            invalid.ReadErrors==1 && invalid.Items.All(i=>!downloads.Contains(i.Path)) &&
            !ScanComparison.Compare(review.Capture(folder,packages),invalid,default).CanApply);
        if (request!=null)
        {
            request.ConfirmExtra();
            var bin=new TestBin();
            var report=await request.RunAsync(bin,null,default);
            check("I8 late relocation blocks dispatch",bin.Calls.Count==0 && report.Count(Outcome.Skipped)==5);
        }
        // Change only an attribute on a new fixture, never remove or rename a project marker.
        File.SetAttributes(marker,FileAttributes.System);
        check("D8 invalidated project marker blocks reconstruction and revalidation",
            child.Items is [var old] && !WindowsRecycleBin.MatchesCatalog(old,roots) &&
            Revalidator.Observe(old,folder,DateTime.UtcNow).Reason.Contains("標記"));
        check("D8 I8 all isolated inputs remain in place",build.Append(marker)
            .All(p=>File.ReadAllBytes(p).SequenceEqual(new byte[]{1,2,3,4,5})) &&
            originals.All(pair=>File.ReadAllBytes(pair.Key).SequenceEqual(pair.Value)));

        // A package store may contain source projects, or even be the redirected Downloads folder.
        // A missing/failed stricter traversal must never let a second rule authorize the file.
        foreach (var (profile,casing,failFirst) in new[]{("upper",".BUN",false),("lower",".bun",false),("fault",".bun",true)})
        {
            var cache=Path.Combine(Full(profile),casing,@"install\cache");
            var special=roots with {Profile=Full(profile),DownloadsPath=()=>cache};
            var setup=Seed(Path.Combine(cache,"old.msi"));
            Seed(Path.Combine(cache,@"pkg\main.py"));
            var py=Seed(Path.Combine(cache,@"pkg\__pycache__\main.cpython-312.pyc"));
            bool denied=false;
            IEnumerable<FileSystemInfo> Read(DirectoryInfo dir)
            {
                if (failFirst && !denied && dir.FullName.Equals(cache,StringComparison.OrdinalIgnoreCase))
                {
                    denied=true;
                    throw new IOException();
                }
                return dir.EnumerateFileSystemInfos();
            }
            var scan=new Scanner(engine:Full("absent.exe")) {Locations=special,ReadDirectory=Read};
            var before=(await new Scanner(engine:Full("absent.exe")) {Locations=special}
                .ScanAsync(special.Profile,default,true)).Preview!;
            var snapshot=(await scan.ScanAsync(special.Profile,default,true)).Preview!;
            var model=new ReviewModel();
            model.Reset(before);
            var difference=ScanComparison.Compare(model.Capture(special.Profile,before),snapshot,default);
            check($"I8 Bun {profile} only counts actual read failures",snapshot.ReadErrors==(failFirst ? 1 : 0));
            check($"I8 Bun {profile} comparison follows actual coverage",
                difference.CanApply==!failFirst &&
                model.TryApply(difference.Prepare(false,default),special.Profile,default)==!failFirst);
            model.Reset(snapshot);
            model.SetAll(model.Rows,true);
            check($"D8 I8 Bun {profile} only analyzed once or unreadable",
                (failFirst ? denied && snapshot.ReadErrors>0 && model.Rows.Length==0 :
                    model.Rows.Length==3 && model.Total==15 && snapshot.Items.Select(i=>i.Identity).Distinct().Count()==3)
                && model.Rows.All(r=>r.File.Rule.Access==RuleAccess.AnalyzeOnly));
            var bin=new TestBin();
            if (model.Rows.Any(row=>row.Chosen))
            {
                var trial=await model.PrepareDryRun(special.Profile).RunAsync(null,default);
                model.TryPublish(trial,special.Profile,default);
                if (CleanupExecution.Prepare(model,special.Profile,model.LastSimulation,1) is { } order)
                {
                    order.ConfirmExtra();
                    await order.RunAsync(bin,null,default);
                }
            }
            check($"D8 I8 Bun {profile} cannot select or dispatch",model.SelectedSize=="0 B" && bin.Calls.Count==0);
            foreach (var (path,id) in new[]{(py,"deep.python"),(setup,"deep.installers")})
            {
                var template=result.Items.First(f=>f.Rule.Id==id);
                var probe=template with {Path=path,Rule=template.Rule with
                    {Root=Path.GetDirectoryName(path)!,DeepRoots=special},Identity=FileIdentity.Read(path)};
                check($"D8 I8 Bun {profile} rejects reconstructed {id}",!WindowsRecycleBin.MatchesCatalog(probe,special));
            }
        }
    }
}
