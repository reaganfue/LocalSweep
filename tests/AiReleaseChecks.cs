using System.IO;
using System.Runtime.InteropServices;
using LocalSweep;

internal static class AiReleaseChecks
{
    private const string Copilot=@"Local\copilot\pkg\win32-x64";
    private const string Claude=@".local\share\claude\versions";
    private const string Cursor=@"Local\cursor-agent";
    private const string Codex=@".codex\packages\standalone";
    private const string Triple="-x86_64-pc-windows-msvc";
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    private static extern bool CreateHardLinkW(string name,string existing,IntPtr security);
    private static RuleRoots Roots(string area)=>new(Path.Combine(area,"Local"),Path.Combine(area,"Roaming"),area,
        Path.Combine(area,"Windows"),Path.Combine(area,"ProgramData"));

    private static string Seed(string area,string name,string data="fixture")
    {
        var path=Path.Combine(area,name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path,data);
        return path;
    }

    private static string Package(string area,string version,string root=Copilot)
    {
        var package=Path.Combine(root,version);
        Seed(area,Path.Combine(package,".extraction-complete"),"");
        Seed(area,Path.Combine(package,"copilot.exe"));
        return Path.Combine(area,package);
    }

    private static bool Held(ExtendedTarget item)=>item.Cost=="僅查看" && !string.IsNullOrWhiteSpace(item.Hold) &&
        item.SystemItem==null && item.Recycled==null && !item.StillValid();

    private static string Release(string area,string name)
    {
        var release=Path.Combine(area,Codex,"releases",name+Triple);
        Seed(release,@"bin\codex.exe");
        return release;
    }

    private static bool Kept(ExtendedTarget[] rows,string root,string label)=>rows.Any(r=>
        r.Path==root && r.Category.Contains(label) && Held(r) && !r.Reason.Contains("舊版")) &&
        rows.All(r=>r.Path==root || !Scanner.Within(r.Path,root));

    internal static void Run(string basePath,Action<string,bool> check)
    {
        var area=Path.Combine(basePath,"ai");
        var roots=Roots(area);
        string old=Package(area,"1.0.9"), current=Package(area,"1.0.114");
        string claude=Path.Combine(area,Claude);
        Seed(area,Path.Combine(Claude,"1.2.3"),"a");
        Seed(area,Path.Combine(Claude,"1.2.4"),"ab");
        Seed(area,@".local\bin\claude.exe","ab");
        Seed(area,@".local\state\claude\locks\pending");
        var rows=ExtendedRules.CleanAt(roots,false,false,default,new(AI:true)).ToArray();
        check("C2.1 opted in confirms Copilot 1.0.9 only for viewing",
            rows.Count(r=>r.Path==old && r.Category.Contains("Copilot") && r.Reason.Contains("舊版") &&
                r.Reason.Contains("1.0.9") && r.Directory && Held(r))==1 && rows.All(r=>r.Path!=current));
        check("C2.2 active Claude update explicitly keeps the installation",
            rows.Any(r=>r.Path==claude && r.Category.Contains("Claude") && Held(r)) &&
            !rows.Any(r=>r.Path!=claude && Scanner.Within(r.Path,claude)));
        check("C2.1 disabled by default",ExtendedRules.CleanAt(roots,false,false,default).All(r=>r.Path!=old));

        var other=Path.Combine(basePath,"versions");
        string first=Seed(other,Path.Combine(Claude,"2.1.9"),"123");
        Seed(other,Path.Combine(Claude,"2.1.10"),"1234");
        Seed(other,Path.Combine(Claude,"2.1.11"),"12345");
        Seed(other,@".local\bin\claude.exe","1234");
        string renamed=Seed(other,@".local\bin\claude.exe.old.12345.1");
        Seed(other,Path.Combine(Cursor,"cursor-agent.cmd"));
        string oldest=Path.Combine(other,Cursor,@"versions\2026.01.12-a3");
        Seed(oldest,"cursor-agent.exe");
        Seed(other,Path.Combine(Cursor,@"versions\2026.02.01-a4\cursor-agent.exe"));
        Seed(other,Path.Combine(Cursor,@"versions\2026.02.01-a5\cursor-agent.exe"));
        string arm=Package(other,"1.2.3",@"Local\copilot\pkg\win32-arm64");
        Package(other,"1.3.0",@"Local\copilot\pkg\win32-arm64");
        Release(other,"1.0.1");
        Release(other,"1.0.2");
        var more=ExtendedRules.CleanAt(Roots(other),false,false,default,new(AI:true)).ToArray();
        bool Only(string label,params string[] paths)
        {
            var found=more.Where(t=>t.Category.Contains(label) && t.Reason.Contains("舊版")).ToArray();
            return found.Select(t=>t.Path).Order().SequenceEqual(paths.Order()) &&
                found.All(t=>Held(t) && t.Reason.Contains(Path.GetFileName(t.Path)));
        }
        check("C2.1 Claude protects launcher match and newest while identifying renamed copies",
            Only("Claude",first,renamed) && more.Where(t=>t.Path==first || t.Path==renamed).All(t=>!t.Directory));
        check("C2.1 Cursor Agent ties protect the entire newest day",Only("Cursor Agent",oldest));
        check("C2.1 Copilot arm64 has its own newest version",Only("Copilot",arm));
        check("C2.2 missing Codex current keeps all releases",Kept(more,Path.Combine(other,Codex),"Codex"));
        check("C2.2 Codex remains protected globally",ProtectedPaths.IsSensitiveTree(Path.Combine(other,Codex)) &&
            ExtendedRules.CleanAt(Roots(other),false,false,default).All(t=>!Scanner.Within(t.Path,Path.Combine(other,".codex"))));
        CodexChecks(Path.Combine(basePath,"standalone"),check);
        ProtectionChecks(Path.Combine(basePath,"guards"),check);
        CursorChecks(Path.Combine(basePath,"cursor"),check);
        CursorLauncherChecks(Path.Combine(basePath,"launchers"),check);
    }

    private static void CursorLauncherChecks(string area,Action<string,bool> check)
    {
        string home=Path.Combine(area,Cursor);
        Seed(home,"cursor-agent.exe");
        string versions=Path.Combine(home,"versions");
        string older=Path.Combine(versions,"2026.01.12-a3");
        Seed(older,"cursor-agent.exe");
        Seed(versions,@"2026.02.01-a4\cursor-agent.exe");
        ExtendedTarget[] Scan()=>ExtendedRules.AiReleases(Roots(area),new(AI:true),default,(_,_)=>true).ToArray();
        bool OnlyOld()=>Scan() is [var row] && row.Path==older && row.Reason.Contains("舊版") && Held(row);
        check("C2.1 Cursor native launcher alone supports native packages",OnlyOld());
        Seed(home,"cursor-agent.cmd");
        var hook=Seed(versions,"promote-staged.cmd");
        check("C2.1 Cursor installed promotion helper does not indicate an update",OnlyOld());
        using(var held=File.Open(hook,FileMode.Open,FileAccess.Read,FileShare.None))
            check("C2.2 Cursor locked helper cannot be ignored",Kept(Scan(),home,"Cursor Agent"));
        Seed(versions,"promote-staged.cmd","");
        check("C2.2 Cursor incomplete helper keeps the group",Kept(Scan(),home,"Cursor Agent"));
        Seed(versions,"promote-staged.cmd");
        string pending=Directory.CreateDirectory(Path.Combine(versions,"pending-launchers")).FullName;
        check("C2.1 Cursor empty staging folder does not indicate an update",OnlyOld());
        Seed(pending,"cursor-agent.cmd.pending");
        check("C2.2 Cursor staged launcher blocks comparison",Kept(Scan(),home,"Cursor Agent"));
        string unknown=Path.Combine(area,"unknown");
        Seed(unknown,Path.Combine(Cursor,"cursor-agent.cmd"));
        Seed(unknown,Path.Combine(Cursor,@"versions\2026.01.12-a3\cursor-agent.exe"));
        Seed(unknown,Path.Combine(Cursor,@"versions\2026.02.01-a4\cursor-agent.exe"));
        Seed(unknown,Path.Combine(Cursor,@"versions\other.cmd"));
        check("C2.2 Cursor unknown helper keeps the group",
            Kept(ExtendedRules.AiReleases(Roots(unknown),new(AI:true),default,(_,_)=>true).ToArray(),
                Path.Combine(unknown,Cursor),"Cursor Agent"));
    }

    private static void CursorChecks(string area,Action<string,bool> check)
    {
        string home=Path.Combine(area,Cursor);
        Seed(home,"cursor-agent.cmd");
        string older=Path.Combine(home,@"versions\2026.01.12-a3");
        string later=Path.Combine(home,@"versions\2026.02.01-a4");
        Seed(older,"cursor-agent.exe");
        Seed(later,@"lib\runtime.node");
        ExtendedTarget[] Scan()=>ExtendedRules.AiReleases(Roots(area),new(AI:true),default,(_,_)=>true).ToArray();
        check("C2.2 Cursor dependency alone cannot establish a newer version",Kept(Scan(),home,"Cursor Agent"));
        Seed(later,"agent.exe");
        check("C2.2 Cursor alias alone does not establish the version entry",Kept(Scan(),home,"Cursor Agent"));
        Seed(later,"node.exe");
        Seed(later,"index.js","");
        check("C2.2 Cursor empty entry script cannot establish a newer version",Kept(Scan(),home,"Cursor Agent"));
        Seed(later,"index.js");
        Directory.CreateDirectory(Path.Combine(older,".running"));
        check("C2.1 Cursor native and Node entries allow comparison",Scan() is [var row] &&
            row.Path==older && row.Reason.Contains("舊版") && Held(row));
        using var stop=new CancellationTokenSource();
        int probes=0,rows=0;
        bool cancelled=false;
        try
        {
            foreach(var item in ExtendedRules.AiReleases(Roots(area),new(AI:true),stop.Token,
                (_,_)=>{probes++;stop.Cancel();return true;})) rows++;
        }
        catch(OperationCanceledException e){cancelled=e.CancellationToken==stop.Token;}
        check("C2.2 cancellation between observations publishes nothing",cancelled && probes==1 && rows==0);
        Seed(older,@".running\12345","");
        check("C2.2 Cursor running marker keeps all versions",Kept(Scan(),home,"Cursor Agent"));
    }

    private static void CodexChecks(string area,Action<string,bool> check)
    {
        var roots=Roots(area);
        string home=Path.Combine(area,Codex);
        string launcher=Path.Combine(roots.Local,@"Programs\OpenAI\Codex\bin");
        Directory.CreateDirectory(Path.GetDirectoryName(launcher)!);
        string current=Release(area,"1.0.1"), pinned=Release(area,"1.0.2");
        string old=Release(area,"1.0.3"), newest=Release(area,"1.0.11");
        string marker=Seed(home,"auto-update-version",Path.GetFileName(pinned).PadRight(256));
        string secret=Seed(area,@".codex\auth.json");
        Seed(area,@".codex\sessions\history.json");
        Seed(area,@".codex\models\weights.gguf");
        Seed(area,@".codex\packages\standalone\private.key");
        Seed(old,@"bin\unrelated.dll");
        using var blocked=File.Open(secret,FileMode.Open,FileAccess.Read,FileShare.None);
        var touched=new HashSet<string>();
        string? Link(string path)
        {
            touched.Add(path);
            if(path==launcher) return Path.Combine(current,"bin");
            if(path==Path.Combine(home,"current")) return current;
            throw new Exception("Unexpected link request");
        }
        ExtendedTarget[] Scan(Func<string,string?>? links=null,Exclusions? excluded=null)=>
            ExtendedRules.AiReleases(roots,new(AI:true){Excluded=excluded},default,(_,_)=>true,links ?? Link,
                path=>{touched.Add(path);return true;}).ToArray();
        string[] binaries=[..new[]{current,pinned,old,newest}.Select(p=>Path.Combine(p,@"bin\codex.exe"))];
        var rows=Scan();
        check("C2.1 Codex preserves current, marker and newest versions",
            rows is [var row] && row.Path==old && row.Category.Contains("Codex") &&
            row.Reason.Contains(Path.GetFileName(old)) && row.Reason.Contains("舊版") && Held(row));
        check("C2.2 Codex restricts probes to known links, 256 byte marker and binaries",
            touched.SetEquals([..binaries,marker,launcher,Path.Combine(home,"current")]));
        check("C2.2 Codex mismatched visible launcher keeps all",
            Kept(Scan(p=>p==launcher ? Path.Combine(newest,"bin") : current),home,"Codex"));
        check("C2.2 Codex outside link text cannot redirect lookup",
            Kept(Scan(_=>Path.Combine(area,".codex","sessions")),home,"Codex"));
        int reads=0;
        check("C2.2 Codex checks stable links twice",
            Kept(Scan(p=>p==launcher ? null : ++reads==1 ? current : newest),home,"Codex") && reads==2);
        foreach(var path in new[]{launcher,Path.Combine(old,"bin"),Path.Combine(area,".codex")})
        {
            touched.Clear();
            var excluded=new Exclusions();
            check("C2.2 Codex excludes before lookup "+Path.GetFileName(path),excluded.Add(path)==null &&
                Scan(excluded:excluded).Length==0 && touched.Count==0);
        }
        touched.Clear();
        string noRead=Path.Combine(home,"releases");
        if(ProtectedPaths.AddNoRead(noRead)!=null) throw new IOException();
        try {check("C2.2 manual no-read excludes before lookup",Scan().Length==0 && touched.Count==0);}
        finally {ProtectedPaths.RemoveNoRead(noRead);}
        Seed(home,"auto-update-version",Path.GetFileName(pinned).PadRight(257));
        check("C2.2 257 byte marker is not read or trusted",Kept(Scan(),home,"Codex"));
        Seed(home,"auto-update-version",Path.GetFileName(pinned));
        Directory.CreateDirectory(Path.Combine(home,"install.lock.d"));
        check("C2.2 Codex install in progress",Kept(Scan(),home,"Codex"));
    }

    private static void ProtectionChecks(string area,Action<string,bool> check)
    {
        string old=Package(area,"3.2.1");
        string file=Path.Combine(old,"copilot.exe");
        Package(area,"3.2.2");
        string nested=Seed(old,@"lib\runtime.node");
        string home=Path.Combine(area,Copilot);
        var roots=Roots(area);
        ExtendedTarget[] Scan(Func<string,string[],bool?> probe,Func<string,bool>? unlocked=null,
            Func<string,bool>? sync=null)=>ExtendedRules.AiReleases(roots,new(AI:true),default,
                probe,unlocked:unlocked,syncFolder:sync).ToArray();
        bool KeptAll(ExtendedTarget[] rows)=>Kept(rows,home,"Copilot");
        check("C2.2 mapped native code protects the entire installation",
            KeptAll(Scan((_,paths)=>!paths.Contains(nested))));
        check("C2.2 unknown process state keeps all",KeptAll(Scan((_,_)=>null)));
        check("C2.2 failed process lookup keeps all",KeptAll(Scan((_,_)=>throw new IOException())));
        using(var held=File.Open(file,FileMode.Open,FileAccess.Read,FileShare.None))
            check("C2.2 actual exclusive lock on executable",KeptAll(Scan((_,_)=>true)));
        int probes=0;
        check("C2.2 executable must remain idle after the process check",
            KeptAll(Scan((_,_)=>true,p=>p!=file || ++probes==1)) && probes==2);
        int calls=0;
        check("C2.2 sync ancestor stops before probing files",KeptAll(Scan((_,_)=>true,
            _=>{calls++;return true;},p=>p==roots.Local)) && calls==0);
        check("C2.2 do not infer oldest from changed list",KeptAll(Scan((_,_)=>{
            Package(area,"3.2.3");
            return true;
        })));
        check("C2.2 metadata changed during lookup",KeptAll(Scan((_,_)=>{
            File.SetLastWriteTimeUtc(file,DateTime.UtcNow.AddDays(-2));
            return true;
        })));
        if(!CreateHardLinkW(Path.Combine(area,"alias.exe"),file,IntPtr.Zero))
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        check("C2.2 hard-linked binaries reject identity",KeptAll(Scan((_,_)=>true)));
        string cursor=Path.Combine(area,Cursor);
        Seed(cursor,"cursor-agent.ps1");
        Seed(cursor,@"versions\2026.01.01-ab\cursor-agent.exe");
        Seed(cursor,@"versions\2026.01.02-12-30-01-bc\cursor-agent.exe");
        check("C2.2 Cursor short and long layouts mixed preserve all",Kept(Scan((_,_)=>true),cursor,"Cursor Agent"));
        string valid=Path.Combine(area,"ok");
        string first=Package(valid,"1.2.3");
        Package(valid,"1.2.4");
        Seed(valid,Path.Combine(Cursor,"cursor-agent.cmd"));
        Seed(valid,Path.Combine(Cursor,@"versions\2026.01.01-ab\cursor-agent.exe"));
        Seed(valid,Path.Combine(Cursor,@"versions\2026.01.02-bc\cursor-agent.exe"));
        Seed(valid,Path.Combine(Cursor,@"versions\.promote-lock"));
        var isolated=ExtendedRules.AiReleases(Roots(valid),new(AI:true),default,(_,_)=>true).ToArray();
        check("C2.2 Cursor update does not suppress unrelated Copilot",
            Kept(isolated,Path.Combine(valid,Cursor),"Cursor Agent") && isolated.Any(t=>t.Path==first && Held(t)));
        Seed(valid,Path.Combine(Copilot,@"1.2.5\copilot.exe"));
        check("C2.2 interrupted extraction protects Copilot",
            Kept(ExtendedRules.AiReleases(Roots(valid),new(AI:true),default,(_,_)=>true).ToArray(),
                Path.Combine(valid,Copilot),"Copilot"));
        bool canceled=false;
        try {ExtendedRules.AiReleases(roots,new(AI:true),new(true)).ToArray();}
        catch(OperationCanceledException){canceled=true;}
        check("C2.2 cancel scan",canceled);
    }
}
