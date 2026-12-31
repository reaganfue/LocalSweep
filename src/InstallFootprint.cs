using System.IO;

namespace LocalSweep;

internal static class InstallFootprint
{
    private const int MaxEntries=250000;

    internal static long? Measure(RemovalItem item,Exclusions excluded,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(!item.CanSelect || item.Hidden || item.UnclearLocation) return null;
        if(item.Type=="AppX")
            return Inventory(item.Path,excluded,token,package:item);
        return item.Type is "MSI" or "EXE" && RemovalFolder.Allowed(item)
            ? Inventory(item.Path,excluded,token) : null;
    }

    // The caller establishes a current, exclusive owner. Inventory is metadata
    // only, with a separate entry for isolated trees that need no registration.
    internal static long? Inventory(string root,Exclusions excluded,CancellationToken token,int limit=MaxEntries,
        Func<DirectoryInfo,IEnumerable<FileSystemInfo>>? enumerate=null,RemovalItem? package=null)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            if(limit is <0 or >MaxEntries || root.Length==0 || RemovalFolder.Normalize(root)!=root ||
                Scanner.Within(AppContext.BaseDirectory,root)) return null;
            bool Excluded()=>excluded.Matches(root) || excluded.ContainsDescendant(root) ||
                ProtectedPaths.NoReadRoots.Any(path=>Scanner.Within(path,root));
            if(Excluded()) return null;
            Func<string,bool> blocked;
            if(package!=null)
            {
                if(package.Path!=root || ProtectedPaths.PackageInventoryBlocker(package) is not { } guard) return null;
                blocked=guard;
            }
            else
            {
                var rule=new Rule(Path.GetDirectoryName(root)!,"","");
                blocked=path=>RemovalFolder.Normalize(path)!=path || ProtectedPaths.Contains(path,rule);
            }
            if(blocked(root) || Scanner.LocalDirectory(root)!=root || !FileInventory.AllowedFolder(root) ||
                FileIdentity.InspectDirectory(root) is not { } top) return null;
            enumerate??=folder=>folder.EnumerateFileSystemInfos();
            var pending=new List<(IndexedFile Folder,List<IndexedFile> Files)>{(top,[])};
            var seen=new HashSet<FileIdentity>{top.Identity};
            int count=0;
            long bytes=0;
            for(int index=0;index<pending.Count;index++)
            {
                token.ThrowIfCancellationRequested();
                var (folder,files)=pending[index];
                if(blocked(folder.Path) || !FileInventory.AllowedFolder(folder.Path)) return null;
                using var handle=FileIdentity.LockDirectory(folder);
                foreach(var entry in enumerate(new DirectoryInfo(folder.Path)))
                {
                    token.ThrowIfCancellationRequested();
                    string path=entry.FullName;
                    if(++count>limit || Path.GetDirectoryName(path)!=folder.Path || blocked(path) ||
                        (entry.Attributes&FileInventory.Skip)!=0) return null;
                    IndexedFile? stamp;
                    if(entry is DirectoryInfo)
                    {
                        if(!FileInventory.AllowedFolder(path)) return null;
                        stamp=FileIdentity.InspectDirectory(path);
                        if(stamp==null) return null;
                        // The parent enumeration can cache an older modification time.
                        // Refresh only a stale timestamp, then verify the live child again under lock.
                        if(stamp.Modified!=entry.LastWriteTimeUtc && stamp.Created==entry.CreationTimeUtc &&
                            stamp.Attributes==entry.Attributes) entry.Refresh();
                        pending.Add((stamp,[]));
                    }
                    else if(entry is FileInfo file)
                    {
                        stamp=FileIdentity.Inspect(path);
                        if(stamp==null || stamp.Size<0 || stamp.Size!=file.Length) return null;
                        files.Add(stamp);
                        bytes=checked(bytes+stamp.Size);
                    }
                    else return null;
                    if(!seen.Add(stamp.Identity) || stamp.Attributes!=entry.Attributes ||
                        stamp.Created!=entry.CreationTimeUtc || stamp.Modified!=entry.LastWriteTimeUtc) return null;
                }
                token.ThrowIfCancellationRequested();
                FileIdentity.VerifyDirectory(handle,folder);
            }

            // Writes to an existing file need not change its parent's timestamp.
            // Check every captured identity and length again under its directory lock.
            foreach(var (folder,files) in pending)
            {
                token.ThrowIfCancellationRequested();
                if(blocked(folder.Path) || !FileInventory.AllowedFolder(folder.Path)) return null;
                using var handle=FileIdentity.LockDirectory(folder);
                foreach(var file in files)
                {
                    token.ThrowIfCancellationRequested();
                    if(blocked(file.Path) || FileIdentity.Inspect(file.Path)!=file) return null;
                }
                FileIdentity.VerifyDirectory(handle,folder);
            }
            token.ThrowIfCancellationRequested();
            return Excluded() || blocked(root) || FileIdentity.InspectDirectory(root)!=top ? null : bytes;
        }
        catch(Exception ex) when(FileInventory.ReadFailure(ex) ||
            ex is OverflowException or System.Security.SecurityException or DllNotFoundException or EntryPointNotFoundException)
        {
            token.ThrowIfCancellationRequested();
            return null;
        }
    }
}
