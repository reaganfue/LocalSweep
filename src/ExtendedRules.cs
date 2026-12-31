using System.IO;
using System.Security;
using System.Security.Principal;

namespace LocalSweep;

internal sealed record ExtendedTarget(string Path,string Category,string Reason,bool Directory,
    Func<bool> StillValid,string? Hold=null,Action? Recycled=null)
{
    internal long? InventoryBytes {get;init;}
    internal string? Cost {get;init;}
    internal SystemCleanupTarget? SystemItem {get;init;}
}

internal readonly record struct ExtendedOptions(bool Shaders=false,bool Packages=false,bool AI=false,
    bool Electron=false,bool Nvidia=false,bool VirtualDisks=false,bool Unity=false)
{
    internal Exclusions? Excluded {get;init;}
    internal bool Overlaps(string root)=>Excluded?.Matches(root)==true || Excluded?.ContainsDescendant(root)==true ||
        ProtectedPaths.NoRead(root) || ProtectedPaths.NoReadRoots.Any(p=>Scanner.Within(p,root));
}

internal static partial class ExtendedRules
{
    private const StringComparison Ignore=StringComparison.OrdinalIgnoreCase;
    private const string Unknown="無法確認路徑、身分或使用狀態，已保留。";
    private const string SystemCategory="系統";
    private const string MediaCategory="遊戲媒體";
    private const string Shared="共用儲存區、工具管理的資料或尚未完成的工作，請透過原程式管理。";
    private const string Elevated="請選取這一列，再按「管理員回收此項」。只授權本項，仍須核對並確認。";

    internal static bool Administrator()
    {
        using var identity=WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    internal static bool ReadFailure(Exception e)=>FileInventory.ReadFailure(e) || e is SecurityException
        or System.ComponentModel.Win32Exception;

    // An ordinary-looking cache directory may contain a user's export, backup
    // or database. Its presence also disqualifies an entire project artifact.
    internal static bool Personal(FileSystemInfo item) => item is FileInfo && item.Extension.ToLowerInvariant() is
        ".doc" or ".docx" or ".docm" or ".odt" or ".xls" or ".xlsx" or ".xlsm" or ".ods" or ".ppt" or ".pptx" or
        ".pdf" or ".one" or ".pst" or ".ost" or ".eml" or ".msg" or ".mbox" or ".bak" or ".backup" or ".sql" or
        ".sqlite" or ".sqlite3" or ".mdf" or ".vhd" or ".vhdx" or ".vmdk" or ".rdp" or ".ppk" or ".keystore" or
        ".jks" or ".ovpn" or ".wallet" or ".kdb" or ".vault";

    internal static bool Folder(string path)=>LocalFolder(path,false);

    private static bool LocalFolder(string path,bool inventory)
    {
        try
        {
            return path.Length>3 && char.IsAsciiLetter(path[0]) && path[1]==':' && path[2]=='\\' &&
                Path.GetFullPath(path)==path && !path.AsSpan(3).Contains(':') &&
                !path.Split('\\').Any(part=>part.EndsWith('.') || part.EndsWith(' ')) &&
                (inventory ? !ProtectedPaths.NoRead(path) : !ProtectedPaths.IsSensitiveTree(path)) &&
                new DriveInfo(path[..3]).DriveType==DriveType.Fixed &&
                FileInventory.AllowedFolder(path) && FileIdentity.Read(path,directory:true)!=null;
        }
        catch (Exception e) when (ReadFailure(e)) { return false; }
    }

    internal static IEnumerable<ExtendedTarget> Projects(string root,CancellationToken token,bool unity=false) =>
        ProjectRules.Scan(root,token,unity);

    internal static IEnumerable<ExtendedTarget> Installers(CancellationToken token) =>
        InstallersAt(RuleRoots.Current,token);

    // The Downloads known folder must still be the direct profile child when a
    // plan is used. Do not follow a redirect, a substituted directory or a link.
    internal static IEnumerable<ExtendedTarget> InstallersAt(RuleRoots roots,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        const string reason="下載已至少 14 天的 MSI 安裝資料庫，可能是唯一的離線副本。";
        string downloads=Path.Combine(roots.Profile,"Downloads");
        bool InScope()=>Folder(downloads) && string.Equals(roots.DownloadsPath(),downloads,Ignore);
        if (!InScope() || FileIdentity.Read(downloads,directory:true) is not { } directoryId) yield break;
        var rule=new Rule(downloads,"安裝檔",reason,[".msi"]){TopOnly=true,MinDays=14};
        bool Eligible(FileInfo file,DateTime cutoff) =>
            (file.Attributes&FileInventory.Skip)==0 && file.DirectoryName!.Equals(downloads,Ignore) &&
            !file.Name.StartsWith('.') && Scanner.AllowedExtension(file,rule) &&
            file.CreationTimeUtc>DateTime.FromFileTimeUtc(0) && file.LastWriteTimeUtc>DateTime.FromFileTimeUtc(0) &&
            file.CreationTimeUtc<=cutoff && file.LastWriteTimeUtc<=cutoff;
        var time=DateTime.UtcNow.AddDays(-14);
        FileInfo[] files;
        try
        {
            files=new DirectoryInfo(downloads).EnumerateFileSystemInfos().Take(4096).OfType<FileInfo>()
                .Where(f=>{token.ThrowIfCancellationRequested(); return Eligible(f,time);})
                .OrderByDescending(f=>f.Length).Take(128).ToArray();
        }
        catch (Exception e) when (ReadFailure(e)) { yield break; }
        foreach (var file in files)
        {
            token.ThrowIfCancellationRequested();
            var candidate=new Candidate(file.FullName,file.Length,file.LastWriteTimeUtc,rule)
            {
                Created=file.CreationTimeUtc,Identity=FileIdentity.Read(file.FullName)
            };
            string? Block()
            {
                try
                {
                    if (!InScope() || FileIdentity.Read(downloads,directory:true)!=directoryId ||
                        !Eligible(new FileInfo(candidate.Path),DateTime.UtcNow.AddDays(-14)) ||
                        FileIdentity.Read(candidate.Path,candidate)==null || !FileIdentity.Available(candidate.Path))
                        return Unknown;
                    return InstallerEvidence.Block(candidate);
                }
                catch (Exception e) when (ReadFailure(e)) { return Unknown; }
            }
            string? hold=Block();
            yield return new(candidate.Path,rule.Category,reason,false,()=>hold==null && Block()==null,hold);
        }
    }

    internal static IEnumerable<ExtendedTarget> Clean(bool system,bool media,CancellationToken token,
        ExtendedOptions options=default) => CleanAt(RuleRoots.Current,system,media,token,options);

    internal static IEnumerable<ExtendedTarget> CleanAt(RuleRoots roots,bool system,bool media,CancellationToken token,
        ExtendedOptions options=default,Func<CancellationToken,AppInventory>? readInstalled=null)
    {
        token.ThrowIfCancellationRequested();
        var usage=new UsageGuard();
        var rules=Catalog(roots,system,media,token,options);
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in AdditionalTargets(roots,options,system,token))
            if (seen.Add(item.Path)) yield return item;
        var reports=new Dictionary<string,bool>(StringComparer.OrdinalIgnoreCase);
        // Load the registry only when a qualifying installer needs it. Never
        // reuse the scan snapshot to authorize a subsequent review or move.
        readInstalled??=stop=>AppsWindows.Services().Read(stop);
        AppInventory? registrations=null;
        AppInventory Installed(bool fresh)=>fresh ? readInstalled(default) : (registrations??=readInstalled(token));
        var ownChanges=new Dictionary<string,(FileIdentity Parent,DateTime Written)>(StringComparer.OrdinalIgnoreCase);
        var now=DateTime.UtcNow;
        foreach (var rule in rules)
        {
            token.ThrowIfCancellationRequested();
            if (!options.Shaders && rule.Group=="顯示卡" || !Folder(rule.Root)) continue;
            if (rule.Access is RuleAccess.AnalyzeOnly or RuleAccess.Protected)
            {
                if (seen.Add(rule.Root))
                    yield return new(rule.Root,rule.Group,rule.Category,true,()=>false,rule.Reason){Cost="僅查看"};
                continue;
            }
            var overlaps=rules.Where(other=>Scanner.Within(rule.Root,other.Root) ||
                Scanner.Within(other.Root,rule.Root)).ToArray();
            var pending=new Stack<DirectoryInfo>();
            pending.Push(new(rule.Root));
            while (pending.TryPop(out var folder))
            {
                token.ThrowIfCancellationRequested();
                if (!Folder(folder.FullName) ||
                    FileIdentity.Read(folder.FullName,directory:true) is not { } folderId) continue;
                foreach (var child in Children(folder,token))
                {
                    if ((child.Attributes&FileInventory.Skip)!=0 || Personal(child) || ProtectedPaths.Contains(child.FullName,rule))
                        continue;
                    if (child is DirectoryInfo sub)
                    {
                        if (!rule.TopOnly && !overlaps.Any(r=>r!=rule && Scanner.Within(sub.FullName,r.Root) &&
                            (r.Access is RuleAccess.Protected or RuleAccess.AnalyzeOnly ||
                             !options.Shaders && r.Group=="顯示卡"))) pending.Push(sub);
                        continue;
                    }
                    if (child is not FileInfo file || !Scanner.Old(file.CreationTimeUtc,file.LastWriteTimeUtc,now) ||
                        Scanner.Match(file,overlaps,rule) is not { } match ||
                        !ExtraName(file,match) ||
                        !Scanner.Old(file.CreationTimeUtc,file.LastWriteTimeUtc,now,match.MinDays) ||
                        !seen.Add(file.FullName)) continue;
                    bool reportReady=true;
                    if (match.Id=="extra.wer")
                    {
                        string report=ReportRoot(file.FullName,match);
                        if (!reports.TryGetValue(report,out reportReady))
                        {
                            try { reportReady=InactiveReport(report,match,token); }
                            catch (Exception e) when (ReadFailure(e)) { reportReady=false; }
                            reports.Add(report,reportReady);
                        }
                    }
                    yield return FileTarget(file,match,folderId,usage,reportReady,ownChanges,Installed);
                }
            }
        }
        // TEMP is a hint, never a new scan root. Do not stat it or let its
        // value shadow a real rule, even if it names an existing target.
        if (RedirectedTemp(roots) is {} redirected && !options.Overlaps(redirected) && seen.Add(redirected))
            yield return new(redirected,"使用者","TEMP 設定",true,()=>false,
                "TEMP 已重導。僅顯示設定路徑，不因此掃描或回收該處的檔案。"){Cost="僅查看"};
    }

    private static string? RedirectedTemp(RuleRoots roots)
    {
        if (roots.UserTemp is not {Length:>3} input) return null;
        var paths=new Exclusions();
        if(paths.Add(input)!=null) return null;
        string path=paths.Entries[0];
        return path.Length<=3 || ProtectedPaths.IsSensitiveTree(path) ||
            path.Equals(Path.Combine(roots.Local,"Temp"),Ignore) ? null : path;
    }

    // Stop at the affected directory on a read error. Never infer absence of a
    // protection marker from this best-effort listing.
    private static IEnumerable<FileSystemInfo> Children(DirectoryInfo folder,CancellationToken token)
    {
        IEnumerator<FileSystemInfo> entries;
        try { entries=folder.EnumerateFileSystemInfos().GetEnumerator(); }
        catch (Exception e) when (ReadFailure(e)) { yield break; }
        using (entries)
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                try { if (!entries.MoveNext()) yield break; }
                catch (Exception e) when (ReadFailure(e)) { yield break; }
                yield return entries.Current;
            }
        }
    }

    private static string ReportRoot(string path,Rule rule)
    {
        var parts=Path.GetRelativePath(rule.Root,path).Split('\\');
        return parts.Length<2 ? "" : Path.Combine(rule.Root,parts[0]);
    }

    // Check every sibling before offering any part of a report. Never use
    // Children here, since an incomplete listing cannot establish eligibility.
    internal static bool InactiveReport(string root,Rule rule,CancellationToken token,
        Dictionary<string,(FileIdentity Parent,DateTime Written)>? ownChanges=null,Func<string,bool>? syncFolder=null)
    {
        if (root.Length==0 || !Folder(root)) return false;
        var pending=new Stack<FileSystemInfo>();
        pending.Push(new DirectoryInfo(root));
        int visited=0;
        var now=DateTime.UtcNow;
        while (pending.TryPop(out var item))
        {
            token.ThrowIfCancellationRequested();
            // Recycling a selected sibling changes the directory timestamp. Only accept
            // the precise parent and timestamp observed immediately after a verified receipt.
            var modified=item.LastWriteTimeUtc;
            if(item is DirectoryInfo && ownChanges!=null && ownChanges.TryGetValue(item.FullName,out var known) &&
                known.Written==modified && FileIdentity.Read(item.FullName,directory:true)==known.Parent)
                modified=item.CreationTimeUtc;
            if (++visited>4096 || (item.Attributes&(FileInventory.Skip|FileAttributes.ReadOnly))!=0 ||
                ProtectedPaths.Contains(item.FullName,rule) || Personal(item) ||
                !Scanner.Old(item.CreationTimeUtc,modified,now)) return false;
            if (item is not DirectoryInfo dir)
            {
                if (rule.Id=="extra.ota" && item.Extension.ToLowerInvariant() is not
                    (".exe" or ".cab" or ".7z" or ".zip" or ".dll" or ".nvi" or ".cat" or ".inf")) return false;
                if (!FileIdentity.Available(item.FullName) || FileIdentity.Read(item.FullName)==null) return false;
                continue;
            }
            if (!CanDescend(dir.FullName,syncFolder)) return false;
            foreach (var child in dir.EnumerateFileSystemInfos())
            {
                if (visited+pending.Count>=4096) return false;
                pending.Push(child);
            }
        }
        return true;
    }

    // A nested Cloud Files root need not have an identifiable name or an
    // offline attribute. Recheck each directory before reading any children.
    internal static bool CanDescend(string path,Func<string,bool>? syncFolder) =>
        (File.GetAttributes(path)&(FileInventory.Skip|FileAttributes.Directory))==FileAttributes.Directory &&
        !(syncFolder??ProtectedPaths.SyncFolder)(path);

    // Only after applying the caller's protections may the helper consult its
    // own known folders. The wire path never supplies a rule or a scope root.
    internal static ScopeProof? RevalidateSystem(SystemCleanupTarget original,RuleRoots roots,
        Exclusions excluded,bool administrator,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(!administrator || !original.Eligible(excluded)) return null;
        string path=original.Path;
        ExtendedTarget? current;
        if(original.Tree!=null)
        {
            current=NvidiaTasks(roots,token,original).SingleOrDefault();
        }
        else
        {
            var file=new FileInfo(path);
            var rules=Catalog(roots,true,false,token,default,path);
            if(Scanner.Match(file,rules) is not {Group:SystemCategory,Access:RuleAccess.Confirm} rule ||
                rule.Id!=original.Rule || rule.Root!=original.Root || !Folder(rule.Root) ||
                file.DirectoryName is not {} folder || !Folder(folder) ||
                FileIdentity.Read(folder,directory:true)!=original.Parent ||
                FileIdentity.Inspect(path) is not {} stamp || stamp.Identity!=original.Identity ||
                stamp.Created!=original.Created || stamp.Modified!=original.Modified ||
                stamp.Attributes!=original.Attributes || stamp.Size!=original.Size || Personal(file) ||
                !ExtraName(file,rule) || !Scanner.Old(stamp.Created,stamp.Modified,DateTime.UtcNow,rule.MinDays)) return null;
            bool ready=rule.Id!="extra.wer" || InactiveReport(ReportRoot(path,rule),rule,token);
            current=FileTarget(file,rule,original.Parent,new(),ready,new(),_=>throw new InvalidOperationException(),true);
        }
        if(current is not {Category:SystemCategory,Hold:null} || current.Path!=path) return null;
        var spec=new TargetSpec(path,current.Category,current.Reason,current.Directory,current.StillValid,ReviewKind.Storage);
        var proof=ScopeProof.Capture(spec,excluded,token);
        return proof.MatchesSystemItem(original) ? proof : null;
    }

    private static ExtendedTarget FileTarget(FileInfo file,Rule rule,FileIdentity parent,UsageGuard usage,bool reportReady,
        Dictionary<string,(FileIdentity Parent,DateTime Written)> ownChanges,Func<bool,AppInventory> installed,
        bool verifiedAdministrator=false)
    {
        string path=file.FullName;
        string folder=file.DirectoryName!;
        AppEntry? registration=null;
        var item=new Candidate(path,file.Length,file.LastWriteTimeUtc,rule)
        {
            Created=file.CreationTimeUtc,Identity=FileIdentity.Read(path)
        };
        string? Block(UsageGuard probe,bool recheck)
        {
            try
            {
                if (item.Identity==null || (file.Attributes&FileAttributes.ReadOnly)!=0) return Unknown;
                if (rule.Group==SystemCategory && !verifiedAdministrator && !Administrator()) return Elevated;
                if (rule.Id=="extra.wer" && (!reportReady ||
                    recheck && !InactiveReport(ReportRoot(path,rule),rule,CancellationToken.None,ownChanges)))
                    return "同份錯誤報告仍有新檔案、使用中或無法完整核對，已保留。";
                if (recheck && (!Folder(folder) || FileIdentity.Read(folder,directory:true)!=parent ||
                    FileIdentity.Read(path,item)==null || !Scanner.Within(path,rule.Root) ||
                    !Scanner.AllowedExtension(new FileInfo(path),rule) ||
                    !Scanner.Old(item.Created,item.Modified,DateTime.UtcNow,rule.MinDays))) return Unknown;
                return probe.Check(rule,path) ?? ExtraBlock(item,installed,recheck,ref registration);
            }
            catch (Exception e) when (ReadFailure(e)) { return Unknown; }
        }
        var hold=Block(usage,false);
        void RememberParent()
        {
            try
            {
                if(FileIdentity.Read(folder,directory:true)==parent)
                    ownChanges[folder]=(parent,Directory.GetLastWriteTimeUtc(folder));
            }
            catch(Exception e) when(ReadFailure(e)) { ownChanges.Remove(folder); }
        }
        string? cost=rule.Group=="顯示卡" ? "重建耗時" : rule.Id switch
        {
            "extra.ai"=>"離線重建",
            "extra.electron" or "extra.conda" or "pip.http-v2" or "pip.wheels" or "extra.Rustup 下載" or
                "extra.Poetry artifacts" or "extra.Poetry cache" or "extra.pyenv"=>"須下載",
            _=>null
        };
        SystemCleanupTarget? systemItem=hold==Elevated && item.Identity is {} identity ?
            new(path,rule.Id,rule.Root,parent,identity,item.Size,item.Created,item.Modified,file.Attributes,null) : null;
        return new(path,rule.Group,rule.Category+"。"+rule.Reason,false,
            ()=>hold==null && Block(new UsageGuard(),true)==null,hold,rule.Id=="extra.wer" ? RememberParent : null)
            {Cost=cost,SystemItem=systemItem};
    }
}
