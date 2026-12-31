using System.Diagnostics;
using System.IO;
using LocalSweep;

internal static class SpaceOverviewChecks
{
    internal static void Run(Action<string,bool> check)
    {
        const long gib=1L<<30;
        var now=new DateTime(2026,12,31,12,0,0,DateTimeKind.Utc);
        var roots=new RuleRoots(@"C:\User\AppData\Local",@"C:\User\AppData\Roaming",
            @"C:\User",@"C:\Windows",@"C:\ProgramData"){ DownloadsPath=()=>@"C:\Moved" };
        IndexedFile File(string path,long size,int created=91,int modified=91)=>
            new(path,size,now.AddDays(-modified)){Created=now.AddDays(-created)};
        var disk=File(roots.Local+@"\Docker\wsl\data\ext4.vhdx",8*gib);
        var local=File(roots.Roaming+@"\demo.txt",2*gib);
        var old=File(@"C:\Moved\older\setup.zip",3*gib);
        var other=File(@"C:\MovedElse\other.dat",gib);
        SpaceOverview Build(params IndexedFile[] files)=>SpaceOverview.Create(files,roots,now,default);
        var result=Build(local,other,old,disk);
        check("A1.03 exact 14 GiB partition, descending, 8 GiB disk counted once",result.Sources
            .Select(x=>(x.Kind,x.Bytes,x.Count)).SequenceEqual(new[]{
                (SpaceKind.Disk,8*gib,1),(SpaceKind.Download,3*gib,1),
                (SpaceKind.AppData,2*gib,1),(SpaceKind.Other,gib,1)}) &&
            result.Sources[0].Advice.Contains("Docker") && result.Sources.Sum(x=>x.Bytes)==14*gib &&
            Math.Abs(result.Sources[0].Ratio-800d/14)<.0001);
        var boundary=Build(old, File(@"C:\Moved\a",1,90),File(@"C:\Moved\b",2,91,90),
            File(@"C:\Moved\c",4,89),File(@"C:\Moved\d",8,91,89),
            File(@"C:\User\Downloads\e",16),File(@"C:\Moved\bad",32) with {Created=default});
        check("A1.02 known Downloads only, both times strictly older, reject unknown",
            boundary.Sources.Single(x=>x.Kind==SpaceKind.Download).Bytes==3*gib &&
            boundary.Sources.Single(x=>x.Kind==SpaceKind.Other).Bytes==63);
        var redirected=SpaceOverview.Create([File(@"D:\older\item.zip",9),other],
            roots with {DownloadsPath=()=>@"D:\"},now,default);
        check("A1.02 known Downloads redirected to a drive root stays on that drive",
            redirected.Sources.Any(x=>x.Kind==SpaceKind.Download && x.Bytes==9) &&
            redirected.Sources.Any(x=>x.Kind==SpaceKind.Other && x.Bytes==gib));
        var mix=Build(File(roots.Local+@"\wsl\abc\ext4.vhdx",100),File(@"C:\Moved\model.gguf",12),
            File(@"C:\User\.ollama\models\blobs\file",10),File(@"C:\User\.ollama\models\disk.VHDX",2));
        check("A1.04 WSL, disk in model store, model in old downloads, no detail action",
            mix.Sources.Length==2 && mix.Sources.All(x=>!x.CanInspect) &&
            mix.Sources[0].Advice.Contains("WSL") && mix.Sources[0].Bytes==102 &&
            mix.Sources[1].Kind==SpaceKind.Model && mix.Sources[1].Bytes==22);
        var exclusions=new Exclusions();
        exclusions.Add(@"C:\Moved\older");
        var held=Build(old,File(@"C:\Moved\credentials.json",7),File(@"C:\Moved\.ssh\test",6),
            File(@"C:\Moved\visible.txt",5)).Sources.Single();
        check("A1.05 exclusion and sensitive names count but cannot be disclosed",
            held.Bytes==3*gib+18 && held.Details(exclusions,default) is [{Path:@"C:\Moved\visible.txt"}]);
        var unknown=SpaceOverview.Create([old],roots with {DownloadsPath=()=>null},now,default);
        check("A1.06 unknown Downloads without guessing, empty and true zero",
            unknown.Notice.Contains("下載") && unknown.Sources.Single().Kind==SpaceKind.Other &&
            Build().Sources.Length==0 && Build(File(@"C:\empty",0)).Sources.Single().Share=="—");
        var many=Enumerable.Range(0,50000).Select(i=>File($@"C:\Moved\item{i}.bin",i)).ToArray();
        long before=GC.GetAllocatedBytesForCurrentThread();
        var timer=Stopwatch.StartNew();
        var large=Build(many);
        timer.Stop();
        var allocated=GC.GetAllocatedBytesForCurrentThread()-before;
        Console.WriteLine($"PERF A1 50000 files: {timer.Elapsed.TotalMilliseconds:F2} ms, {allocated} B");
        check("A1.09 50000 entries exact sum",large.Sources is [{Bytes:1249975000,Count:50000}]);
        bool stopped=false;
        try { SpaceOverview.Create(many,roots,now,new CancellationToken(true)); }
        catch(OperationCanceledException){stopped=true;}
        check("A1.07 cancelled summary never published",stopped);
        using var cancel=new CancellationTokenSource();
        int read=0;
        IEnumerable<IndexedFile> Interrupt()
        {
            foreach(var item in many)
            {
                if(++read==25001) cancel.Cancel();
                yield return item;
            }
        }
        bool interrupted=false;
        try { SpaceOverview.Create(Interrupt(),roots,now,cancel.Token); }
        catch(OperationCanceledException error){interrupted=error.CancellationToken==cancel.Token;}
        check("A1.09 cancellation after 25000 entries stops at next row",interrupted && read==25001);
    }
}
