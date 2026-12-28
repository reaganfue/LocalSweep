using System.IO;
using System.Diagnostics;
using Microsoft.Win32;
using LocalSweep;

internal static class ExpandedRulesChecks
{
    internal static void Run(Action<string,bool> check,RuleRoots roots,Func<string,string,int,string> seed,
        string msi,bool elevated)
    {
        string At(string path)=>Path.Combine(roots.Profile,path);
        string Add(string path,string content="sample",int days=120)=>seed(path,content,days);
        AppInventory inventory=new([]);
        int reads=0;
        AppInventory Installed(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            reads++;
            return inventory;
        }
        ExtendedTarget[] Scan(ExtendedOptions options,bool system=false)=>
            ExtendedRules.CleanAt(roots,system,false,default,options,Installed).ToArray();
        const string version="m_EditorVersion: 6000.0.36f1";
        foreach (var project in new[]{"game","mix","legacy"})
        {
            Add($@"unity\{project}\Assets\Scene.unity");
            Add($@"unity\{project}\Packages\manifest.json","{\"dependencies\":{}}");
            Add($@"unity\{project}\ProjectSettings\ProjectVersion.txt",project=="legacy"?"invalid":version);
            Add($@"unity\{project}\Library\ArtifactDB");
            Add($@"unity\{project}\Library\Artifacts\aa\0123456789abcdef0123456789abcdef");
        }
        Add(@"unity\mix\Library\my.cs");
        Add(@"unity\unrelated\Library\ArtifactDB");
        Add(@"unity\unrelated\Library\nested\package.json","{}");
        Add(@"unity\unrelated\Library\nested\build.log");
        var library=At(@"unity\game\Library");
        check("R20 opt out skips Library descendants",!ExtendedRules.Projects(At("unity"),default).Any());
        var projects=ExtendedRules.Projects(At("unity"),default,true).ToArray();
        var ready=projects.SingleOrDefault(item=>item.Path==library);
        check("R20 recognize verified Unity project only",ready is {Hold:null,Cost:"重建耗時"} &&
            ready.StillValid() && projects.All(item=>item.Path==library || item.Hold!=null));
        var candidate=ExtendedSearch.Find(1,At("unity"),false,false,default,new ExtendedOptions(Unity:true))
            .SingleOrDefault(item=>item.Path==library);
        var proof=candidate?.Hold==null && candidate!=null ? ScopeProof.Capture(candidate,new(),default) : null;
        check("R20 Unity dry run sees existing project protection",candidate is {Kind:ReviewKind.Project,Cost:"重建耗時"} &&
            proof is {Count:5} && proof.File.Size==12);
        bool syncing=false;
        string nested=Path.Combine(library,@"Artifacts\aa");
        var syncProbe=ProjectRules.Scan(At(@"unity\game"),default,true,p=>syncing && p==nested).Single(r=>r.Path==library);
        check("C19 nested project control eligible before sync",syncProbe.Hold==null);
        syncing=true;
        check("C19 nested project sync invalidates tree",!syncProbe.StillValid());
        Add(@"unity\game\Temp\UnityLockfile");
        check("R20 late Unity lock blocks",ready?.StillValid()==false && proof?.At(library,true)==false);

        var shader=Add(@"Local\Temp\NVIDIA Corporation\NV_Cache\old.tmp");
        string ai=Add(@"Roaming\Cursor\CachedData\0123456789abcdef0123456789abcdef01234567\main.code");
        string other=Add(@"Roaming\Cursor\CachedData\untagged\work.js");
        string model=Add(@".ollama\models\blobs\sha256-abcd");
        string hub=Add(@".cache\huggingface\hub\models--xyz\blobs\data");
        string docker=Add(@"Local\Docker\wsl\disk\docker_data.vhdx");
        string wsl=Add(@"Local\Packages\CanonicalGroupLimited.UbuntuonWindows_demo\LocalState\ext4.vhdx");
        string uv=Add(@"Local\uv\cache\wheels-v5\foo");
        string npm=Add(@"Local\npm-cache\_cacache\content-v2\foo");
        string cargo=Add(@".cargo\registry\cache\index\foo.crate");
        string conda=Add(@"miniconda3\pkgs\cache\12345678.json");
        Add(@"miniconda3\pkgs\urls.txt");
        string archive=Add(@"miniconda3\pkgs\numpy-1.26.1-py312_0.conda");
        string unknown=Add(@"miniconda3\pkgs\work.conda");
        string py=Add(@"Local\pip\Cache\selfcheck\state");
        string Installer(string name)
        {
            string destination=Add($@"Local\{name}-updater\installer.exe");
            File.WriteAllBytes(destination,File.ReadAllBytes(Path.Combine(Path.GetDirectoryName(msi)!,"ToolSetup.exe")));
            File.SetLastWriteTimeUtc(destination,DateTime.UtcNow.AddDays(-120));
            return destination;
        }
        string installed=Installer("setup");
        var registration=new AppEntry(RegistryHive.CurrentUser,RegistryView.Registry64,"installer-key","Setup",
            Version:FileVersionInfo.GetVersionInfo(installed).ProductVersion!);
        string pending=Installer("pending");
        Add(@"Local\pending-updater\pending\temp-download");
        string fake=Add(@"Local\fake-updater\installer.exe","MZ");
        const string ota=@"ProgramData\NVIDIA Corporation\NVIDIA app\UpdateFramework";
        const string task="0123456789abcdef0123456789abcdef";
        string queue=Add(ota+@"\status\display\download.json","[]");
        string secondQueue=Add(ota+@"\status\display\postprocessing.json","[]");
        string status=Path.GetDirectoryName(queue)!;
        check("R20 OTA pair of empty queues",ExtendedRules.Unpinned(status,task));
        string job=At(ota+@"\ota-artifacts\display\"+task);
        Add(ota+@"\ota-artifacts\display\"+task+@"\driver.cab");
        Directory.SetCreationTimeUtc(job,DateTime.UtcNow.AddDays(-120));
        Directory.SetLastWriteTimeUtc(job,DateTime.UtcNow.AddDays(-120));

        var report=At(@"Local\Microsoft\Windows\WER\ReportArchive\OldWithNested");
        var nestedReport=Path.Combine(report,"nested");
        Add(@"Local\Microsoft\Windows\WER\ReportArchive\OldWithNested\nested\Report.wer");
        foreach (var path in new[]{nestedReport,report})
        {
            Directory.SetCreationTimeUtc(path,DateTime.UtcNow.AddDays(-120));
            Directory.SetLastWriteTimeUtc(path,DateTime.UtcNow.AddDays(-120));
        }
        bool Inactive(bool sync)=>ExtendedRules.InactiveReport(report,new(report,"",""),default,
            syncFolder:path=>sync && path==nestedReport);
        check("C19 nested WER local control",Inactive(false));
        check("C19 nested WER sync holds whole report",!Inactive(true));
        var off=Scan(default,true);
        check("R20 opt out does not probe registrations",reads==0);
        check("R20 opt out before generic temp or system fallback",off.All(item=>
            !new[]{shader,ai,installed,docker,wsl,job}.Contains(item.Path) && item.InventoryBytes==null &&
            !item.Path.EndsWith("-updater") && !item.Path.Contains("ota-artifacts")));
        var absent=Scan(new(Electron:true)).Single(row=>row.Path==installed);
        check("R20 uninstalled Electron must be held",absent.Hold!=null && !absent.StillValid());
        inventory=new([registration]);
        var opted=Scan(new(Shaders:true,AI:true,VirtualDisks:true,Packages:true,Electron:true,Nvidia:true),true);
        check("R20 shader overlap once",opted.Count(item=>item.Path==shader && item.Cost=="重建耗時")==1);
        check("R20 AI code only in a versioned cache",opted.Any(item=>item.Path==ai && item.Cost=="離線重建") &&
            opted.All(item=>item.Path!=other || item.Hold!=null));
        var package=opted.SingleOrDefault(item=>item.Path==archive);
        check("R20 Conda archive with two markers only",package is {Cost:"須下載"} &&
            opted.All(item=>item.Path!=unknown || item.Hold!=null));
        Add(@"miniconda3\pkgs\.conda_lock");
        check("R20 Conda late lock",package?.StillValid()==false);
        foreach (var file in new[]{model,hub,docker,wsl,uv,npm,cargo,conda,py})
            check("R20 measured and held "+Path.GetRelativePath(roots.Profile,file),opted.Count(row=>
                Scanner.Within(file,row.Path) && row.Hold!=null && row.Cost=="僅查看" &&
                row.InventoryBytes==6 && !row.StillValid())==1);
        var updater=opted.SingleOrDefault(item=>item.Path==installed);
        check("R20 completed Electron installer only",updater is {Hold:null,Cost:"須下載"} && updater.StillValid() &&
            opted.All(row=>row.Hold!=null || row.Path!=pending && row.Path!=fake));
        inventory=new([]);
        check("R20 uninstall after review blocks Electron",updater?.StillValid()==false);
        inventory=new([registration with {Version="99.98.97"}]);
        check("R20 changed Electron version refused",updater?.StillValid()==false);
        inventory=new([registration,registration with {Key="second",Name=" Setup ",Version="99.98.97"}]);
        check("R20 ambiguous Electron registration refused",updater?.StillValid()==false);
        inventory=new([registration],Errors:1);
        check("R20 incomplete installed inventory refused",updater?.StillValid()==false);
        inventory=new([registration with {Key="replacement"}]);
        check("R20 replacement registration refused",updater?.StillValid()==false);
        inventory=new([registration]);
        check("R20 pre-pending unique registration still works",updater?.StillValid()==true);
        Add(@"Local\setup-updater\pending\update-info.json");
        check("R20 Electron recheck late pending",updater?.StillValid()==false);
        var nvidia=opted.SingleOrDefault(item=>item.Path==job);
        check("R20 OTA requires both toggles and elevation",nvidia!=null && nvidia.StillValid()==elevated &&
            !Scan(new(Nvidia:true)).Any(row=>row.Path==job));
        File.WriteAllText(queue,"[{\"taskId\":\""+task+"\"}]");
        check("R20 re-read OTA pin",!ExtendedRules.Unpinned(status,task) && nvidia?.StillValid()==false &&
            Scan(new(Nvidia:true),true).Any(row=>row.Path==job && row.Hold!=null));
        File.WriteAllText(queue,"[]");
        File.WriteAllText(secondQueue,"[{\"taskId\":\""+task.ToUpperInvariant()+"\"}]");
        check("R20 postprocessing pin counts too",!ExtendedRules.Unpinned(status,task));
        File.WriteAllText(queue,"{\"bad\":true}");
        check("R20 unknown queue retains package",!ExtendedRules.Unpinned(status,task) &&
            Scan(new(Nvidia:true),true).Any(row=>row.Path==job && row.Hold!=null));
    }
}
