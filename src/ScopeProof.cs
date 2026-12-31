using System.IO;
using System.Security.Principal;

namespace LocalSweep;

internal enum ReviewKind { Storage, Project, Installer, Residue, Analysis }
internal sealed record TargetSpec(string Path,string Category,string Reason,bool Directory,
    Func<bool> StillValid,ReviewKind Kind,string? Hold=null,Action? Recycled=null)
{
    internal long? InventoryBytes {get;init;}
    internal string? Cost {get;init;}
    internal Func<string,CancellationToken,bool>? VerifyPair {get;init;}
    internal SystemCleanupTarget? SystemItem {get;init;}
}

// An in-memory capability, never reconstructed from settings, reports or CLI input.
internal sealed class ScopeProof
{
    private sealed record Stamp(string Relative,FileIdentity Identity,bool Folder,long Size,
        DateTime Created,DateTime Modified,FileAttributes Attributes);
    private readonly Stamp[] tree;
    private readonly TargetSpec target;
    private readonly Exclusions excluded;
    private readonly FileIdentity parent;
    internal Candidate File { get; }
    internal bool Folder => target.Directory;
    internal void Recycled() => target.Recycled?.Invoke();
    internal int Count => tree.Length;
    internal IEnumerable<string> Contents => tree.Select(s=>s.Relative.Length==0 ? File.Path : s.Relative);
    private ScopeProof(TargetSpec source,Exclusions exclusions,FileIdentity parentId,Stamp[] nodes)
    {
        tree=nodes;
        parent=parentId;
        target=source;
        excluded=exclusions;
        var rule=new Rule(Path.GetDirectoryName(source.Path)!,source.Category,source.Reason)
        {
            Id="review."+source.Kind, Group="進階清理", Impact=Impact.Confirm, Access=RuleAccess.Confirm, MinDays=0
        };
        File=new Candidate(source.Path,nodes.Sum(s=>s.Size),nodes[0].Modified,rule)
            {Created=nodes[0].Created,Identity=nodes[0].Identity};
    }

    internal static bool Elevated() =>
        new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);

    private static bool InProfile(string path,string profile)=>profile.Length!=0 &&
        Scanner.Within(path,profile) && !Scanner.Within(path,Path.Combine(profile,"AppData")) &&
        !Scanner.Within(Path.Combine(profile,"Downloads"),path) &&
        !Scanner.Within(Path.Combine(profile,"OneDrive"),path);

    // Cheap preview only. Capture still checks the live drive, ancestors, handles and pair.
    private static readonly string Profile=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    internal static bool CanReview(IndexedFile file,Exclusions excluded) =>
        (file.Attributes & FileAttributes.ReadOnly)==0 && InProfile(file.Path,Profile) &&
        !excluded.Matches(file.Path) && !ProtectedPaths.Contains(file.Path,new Rule(Path.GetPathRoot(file.Path)!,"",""));

    internal static ScopeProof Capture(TargetSpec source,Exclusions exclusions,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (source.Hold!=null) throw new IOException(source.Hold);
        var path=source.Path;
        string? folder=Path.GetDirectoryName(path);
        if (folder==null || !Path.IsPathFullyQualified(path) || Path.GetFullPath(path)!=path ||
            path.Length<4 || path[1]!=':' || new DriveInfo(path[..3]).DriveType!=DriveType.Fixed ||
            path.AsSpan(3).Contains(':') || path.Split('\\').Any(p=>p.EndsWith(' ')||p.EndsWith('.')) ||
            Scanner.LocalDirectory(folder)!=folder || FileIdentity.Read(folder,directory:true) is not { } id)
            throw new IOException("只支援可核對的本機固定磁碟路徑。");
        if (!Permitted(source,exclusions,token)) throw new IOException("已排除、受保護、使用中，或規則已失效。");
        var nodes=Snapshot(path,source.Directory,true,token);
        if(source.VerifyPair!=null && !source.VerifyPair(path,token))
            throw new IOException("保留檔或副本已變更，請重新比對。");
        return new(source,exclusions.Copy(),id,nodes);
    }

    private static bool Permitted(TargetSpec source,Exclusions exclusions,CancellationToken token)
    {
        string path=source.Path;
        if (exclusions.Matches(path) || exclusions.ContainsDescendant(path,source.Directory) ||
            Scanner.Within(AppContext.BaseDirectory,path) || ProtectedPaths.IsSensitiveTree(path)) return false;
        foreach(var special in new[]{Environment.SpecialFolder.Windows,Environment.SpecialFolder.ProgramFiles,
            Environment.SpecialFolder.ProgramFilesX86,Environment.SpecialFolder.CommonApplicationData,
            Environment.SpecialFolder.UserProfile,Environment.SpecialFolder.DesktopDirectory,
            Environment.SpecialFolder.MyDocuments,Environment.SpecialFolder.ApplicationData,
            Environment.SpecialFolder.LocalApplicationData,Environment.SpecialFolder.MyMusic,
            Environment.SpecialFolder.MyPictures,Environment.SpecialFolder.MyVideos})
        {
            string root=Environment.GetFolderPath(special);
            if (root.Length==0) continue;
            if (Scanner.Within(root,path)) return false;
            if (!Scanner.Within(path,root)) continue;
            if (special==Environment.SpecialFolder.Windows &&
                (source.Kind!=ReviewKind.Storage || !Elevated())) return false;
            if ((special is Environment.SpecialFolder.ProgramFiles or Environment.SpecialFolder.ProgramFilesX86) &&
                source.Kind!=ReviewKind.Residue) return false;
            if ((special is Environment.SpecialFolder.CommonApplicationData or Environment.SpecialFolder.LocalApplicationData
                or Environment.SpecialFolder.ApplicationData) && source.Kind==ReviewKind.Analysis) return false;
        }
        if (source.Kind==ReviewKind.Analysis)
        {
            string profile=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!InProfile(path,profile)) return false;
        }
        token.ThrowIfCancellationRequested();
        return source.VerifyPair==null ? source.StillValid() : !source.Directory && source.Kind==ReviewKind.Analysis;
    }

    private static Stamp[] Snapshot(string root,bool folder,bool checkSafety,CancellationToken token)
    {
        var entries=new List<Stamp>();
        var pending=new Stack<string>();
        pending.Push(root);
        var guard=new Rule(Path.GetPathRoot(root)!,"","");
        while(pending.TryPop(out string? path))
        {
            token.ThrowIfCancellationRequested();
            if(ProtectedPaths.NoRead(path)) throw new IOException("目錄包含禁讀位置。");
            var attrs=System.IO.File.GetAttributes(path);
            bool directory=attrs.HasFlag(FileAttributes.Directory);
            if (entries.Count>=250000 || (path==root && directory!=folder) ||
                (attrs & (FileInventory.Skip|FileAttributes.ReadOnly))!=0 ||
                (checkSafety && ProtectedPaths.Contains(path,guard)) ||
                Path.GetFileName(path).EndsWith(' ') || Path.GetFileName(path).EndsWith('.'))
                throw new IOException("目錄過大、檔案受保護、唯讀、離線或包含連結。");
            string relative=path==root ? "" : Path.GetRelativePath(root,path);
            if (directory)
            {
                if (ProtectedPaths.SyncFolder(path) || FileIdentity.Read(path,directory:true) is not { } identity)
                    throw new IOException("目錄無法核對。");
                entries.Add(new(relative,identity,true,0,System.IO.File.GetCreationTimeUtc(path),
                    System.IO.File.GetLastWriteTimeUtc(path),attrs));
                foreach(var child in Directory.EnumerateFileSystemEntries(path))
                {
                    token.ThrowIfCancellationRequested();
                    if (entries.Count+pending.Count>=250000) throw new IOException("單一目錄超過 250,000 項。");
                    pending.Push(child);
                }
            }
            else
            {
                var file=FileIdentity.Inspect(path);
                if (file==null || !FileIdentity.Available(path)) throw new IOException("檔案使用中、連結或無法讀取。");
                entries.Add(new(relative,file.Identity,false,file.Size,file.Created,file.Modified,attrs));
            }
        }
        return entries.OrderBy(s=>s.Relative,StringComparer.Ordinal).ToArray();
    }

    // Only the summary crosses the process boundary. The elevated process has
    // to capture its own complete proof, including every child of an OTA task.
    private static string Digest(Stamp[] entries) => Convert.ToHexString(
        System.Security.Cryptography.SHA256.HashData(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(entries)));

    internal static SystemCleanupTarget DescribeSystemFolder(string path,string root,FileIdentity parent,
        FileIdentity identity,CancellationToken token)
    {
        var entries=Snapshot(path,true,true,token);
        var first=entries[0];
        if(entries.Length is <2 or >4096 || first.Identity!=identity) throw new IOException("更新目錄無法核對。");
        return new(path,"extra.ota",root,parent,identity,entries.Sum(e=>e.Size),first.Created,first.Modified,
            first.Attributes,Digest(entries));
    }

    internal bool MatchesSystemItem(SystemCleanupTarget original) =>
        parent==original.Parent && File.Path==original.Path && File.Identity==original.Identity &&
        File.Created==original.Created && File.Modified==original.Modified && File.Size==original.Size &&
        tree[0].Attributes==original.Attributes && (Folder ? Digest(tree)==original.Tree : original.Tree==null);

    internal bool MatchesInventory(FileInventory inventory,IndexedFile selected,CancellationToken token)
    {
        var remaining=tree.ToDictionary(node=>node.Relative,StringComparer.Ordinal);
        IEnumerable<IndexedFile> originals=Folder ? inventory.Subtree(File.Path) : [selected];
        foreach(var file in originals)
        {
            token.ThrowIfCancellationRequested();
            string relative=file.Path==File.Path ? "" : Path.GetRelativePath(File.Path,file.Path);
            if(!remaining.Remove(relative,out var stamp) || stamp.Identity!=file.Identity ||
                stamp.Size!=file.Size || stamp.Attributes!=file.Attributes ||
                stamp.Created!=file.Created || stamp.Modified!=file.Modified) return false;
        }
        return remaining.Count==0;
    }

    internal bool At(string path,bool before,CancellationToken token=default)
    {
        try
        {
            if (before && (path!=File.Path || !Permitted(target,excluded,token))) return false;
            return Snapshot(path,Folder,before,token).SequenceEqual(tree) &&
                (!before || target.VerifyPair==null || target.VerifyPair(path,token));
        }
        catch (OperationCanceledException) { throw; }
        catch { return false; }
    }

    internal bool Current(FileIdentity parentId,CancellationToken token=default) =>
        parent==parentId && Scanner.LocalDirectory(File.Rule.Root)==File.Rule.Root && At(File.Path,true,token);

    internal bool Authorizes(WorkItem item) => ReferenceEquals(item.File,File) &&
        (item.Restore is { } r ? !r.Consumed && ReferenceEquals(r.Original,File) && r.Parent==parent : item.Confirmed);
}
