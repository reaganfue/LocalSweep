using System.IO;
using System.Reflection;
using LocalSweep;

internal static class InstallFootprintChecks
{
    private delegate long? ReadTree(string root,Exclusions excluded,CancellationToken token,int limit,
        Func<DirectoryInfo,IEnumerable<FileSystemInfo>>? enumerate,RemovalItem? package);

    internal static void Run(string basePath,Action<string,bool> check)
    {
        const BindingFlags api=BindingFlags.NonPublic|BindingFlags.Static;
        var type=typeof(RemovalItem).Assembly.GetType("LocalSweep.InstallFootprint");
        var measure=type?.GetMethod("Measure",api)?.CreateDelegate<Func<RemovalItem,Exclusions,CancellationToken,long?>>();
        var read=type?.GetMethod("Inventory",api)?.CreateDelegate<ReadTree>();
        var blocker=typeof(ProtectedPaths).GetMethod("PackageInventoryBlocker",api)?
            .CreateDelegate<Func<RemovalItem,Func<string,bool>?>>();
        string Folder(string name)=>Directory.CreateDirectory(Path.Combine(basePath,"footprint",name)).FullName;
        string root=Folder("Aster"),child=Folder(@"Aster\bin");
        File.WriteAllBytes(Path.Combine(root,"index.dat"),[1,2,3]);
        string file=Path.Combine(child,"part.bin");
        File.WriteAllBytes(file,[4,5,6,7]);
        long? Bytes(string path,Exclusions? excluded=null,int limit=250000,
            Func<DirectoryInfo,IEnumerable<FileSystemInfo>>? enumerate=null,CancellationToken token=default)
            =>read?.Invoke(path,excluded??new(),token,limit,enumerate,null);
        check("R2.1 nested logical bytes at the exact entry limit",Bytes(root,limit:3)==7);
        // A parent enumeration may carry an older directory timestamp. Verify
        // the child through the live handle before discarding a stable tree.
        var cached=new DirectoryInfo(root).EnumerateFileSystemInfos().ToArray();
        var prior=cached.OfType<DirectoryInfo>().Single().LastWriteTimeUtc;
        Directory.SetLastWriteTimeUtc(child,prior.AddMinutes(-5));
        check("R2.1 stale parent metadata and stable live directory must agree on bytes",
            cached.OfType<DirectoryInfo>().Single().LastWriteTimeUtc!=Directory.GetLastWriteTimeUtc(child) &&
            Bytes(root,enumerate:d=>d.FullName==root ? cached : d.EnumerateFileSystemInfos())==7);
        check("R2.1 complete empty directory differs from a missing directory",
            Bytes(Folder("empty"))==0 && Bytes(Path.Combine(root,"missing"))==null);
        check("R2.1 incomplete entry budget never returns a partial amount",read!=null && Bytes(root,limit:2)==null);
        var literal=new Exclusions();
        var pattern=new Exclusions();
        check("R2.1 exact and wildcard exclusions veto the entire tree before enumeration",
            read!=null && literal.Add(file)==null && pattern.AddRule(Path.Combine(root,"*","part.?in"))==null &&
            Bytes(root,literal,enumerate:_=>throw new InvalidOperationException())==null &&
            Bytes(root,pattern,enumerate:_=>throw new InvalidOperationException())==null);
        IEnumerable<FileSystemInfo> Denied(DirectoryInfo folder)
        {
            yield return new FileInfo(Path.Combine(folder.FullName,"index.dat"));
            throw new UnauthorizedAccessException();
        }
        check("R2.1 access denied after a file invalidates the result",read!=null && Bytes(root,enumerate:Denied)==null);
        using var cancel=new CancellationTokenSource();
        IEnumerable<FileSystemInfo> Cancel(DirectoryInfo folder)
        {
            yield return new FileInfo(Path.Combine(folder.FullName,"index.dat"));
            cancel.Cancel();
        }
        bool canceled=false;
        try { Bytes(root,enumerate:Cancel,token:cancel.Token); }
        catch(OperationCanceledException ex) { canceled=ex.CancellationToken==cancel.Token; }
        check("R2.1 cancellation at the end of enumeration propagates",canceled);
        IEnumerable<FileSystemInfo> Changed(DirectoryInfo folder)
        {
            foreach(var entry in folder.EnumerateFileSystemInfos()) yield return entry;
            File.AppendAllText(file,"z");
        }
        check("R2.1 changed file length invalidates the captured bytes",
            read!=null && Bytes(child,enumerate:Changed)==null && Bytes(child)==5);
        foreach(string name in new[]{".ssh","OneDrive","WindowsApps","credentials.json","asset.vhdx"})
        {
            string branch=Folder("guard-"+name);
            Directory.CreateDirectory(Path.Combine(branch,name));
            check("R2.1 protected descendant blocks enumeration of "+name,read!=null &&
                Bytes(branch,enumerate:folder=>folder.FullName==branch ? folder.EnumerateFileSystemInfos() :
                    throw new InvalidOperationException())==null);
        }
        var item=new RemovalItem("Aster","fake","test","1.0","Aster Labs",root,null,"EXE");
        check("R2.1 measurement rejects arbitrary paths and unsupported registrations",measure!=null &&
            new[]{"EXE","MSI","AppX","Steam","other"}.All(kind=>measure(item with {Type=kind},new(),default)==null));

        // Check the AppX scope as text only. No directory or package is opened.
        const string id="Aster_1.0.0.0_x64__abcdefghijklm";
        string packageRoot=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"WindowsApps",id);
        var package=item with {Id=id,Type="AppX",Path=packageRoot,Version="1.0.0.0",Family="Aster_abcdefghijklm"};
        var blocked=blocker?.Invoke(package);
        check("R2.1 AppX exception is confined to one validated package and one WindowsApps segment",
            blocked!=null && !blocked(packageRoot) && !blocked(Path.Combine(packageRoot,"bin","aster.exe")) &&
            blocked(packageRoot+"-sibling") && blocked(Path.Combine(packageRoot,"WindowsApps","other")) &&
            blocked(Path.Combine(packageRoot,".ssh","config")) && blocked(Path.Combine(packageRoot,"OneDrive")) &&
            blocked(Path.Combine(packageRoot,"credentials.json")) && blocked(Path.Combine(packageRoot,"secret.key")) &&
            ProtectedPaths.IsSensitiveTree(packageRoot));
        check("R2.1 invalid package identity never grants an exception",blocker!=null &&
            blocker(package with {Family="other"})==null && blocker(package with {Restriction="blocked"})==null &&
            blocker(package with {Path=root})==null);
    }
}
