using System.IO;
using System.Security;
using System.Security.Principal;

namespace LocalSweep;

internal sealed record ExtendedTarget(string Path,string Category,string Reason,bool Directory,
    Func<bool> StillValid,string? Hold=null,Action? Recycled=null);

internal static partial class ExtendedRules
{
    private const StringComparison Ignore=StringComparison.OrdinalIgnoreCase;
    private const string Unknown="無法確認路徑、身分或使用狀態，已保留。";
    private const string SystemCategory="系統";
    private const string MediaCategory="遊戲媒體";
    private const string Shared="共用儲存區、工具管理的資料或尚未完成的工作，請透過原程式管理。";
    private const string Elevated="需以系統管理員身分重新掃描。";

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

    internal static bool Folder(string path)
    {
        try
        {
            return path.Length>3 && char.IsAsciiLetter(path[0]) && path[1]==':' && path[2]=='\\' &&
                Path.GetFullPath(path)==path && !path.AsSpan(3).Contains(':') &&
                !path.Split('\\').Any(part=>part.EndsWith('.') || part.EndsWith(' ')) &&
                !ProtectedPaths.IsSensitiveTree(path) && new DriveInfo(path[..3]).DriveType==DriveType.Fixed &&
                FileInventory.AllowedFolder(path) && FileIdentity.Read(path,directory:true)!=null;
        }
        catch (Exception e) when (ReadFailure(e)) { return false; }
    }

    internal static IEnumerable<ExtendedTarget> Projects(string root,CancellationToken token) =>
        ProjectRules.Scan(root,token);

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

    internal static IEnumerable<ExtendedTarget> Clean(bool system,bool media,CancellationToken token) =>
        CleanAt(RuleRoots.Current,system,media,token);

    internal static IEnumerable<ExtendedTarget> CleanAt(RuleRoots roots,bool system,bool media,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var usage=new UsageGuard();
        var rules=Catalog(roots,system,media,token);
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var reports=new Dictionary<string,bool>(StringComparer.OrdinalIgnoreCase);
        var ownChanges=new Dictionary<string,(FileIdentity Parent,DateTime Written)>(StringComparer.OrdinalIgnoreCase);
        var now=DateTime.UtcNow;
        foreach (var rule in rules)
        {
            token.ThrowIfCancellationRequested();
            if (!Folder(rule.Root)) continue;
            if (rule.Access is RuleAccess.AnalyzeOnly or RuleAccess.Protected)
            {
                if (seen.Add(rule.Root))
                    yield return new(rule.Root,rule.Group,rule.Category+"。"+rule.Reason,true,()=>false,rule.Reason);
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
                            r.Access is RuleAccess.Protected or RuleAccess.AnalyzeOnly)) pending.Push(sub);
                        continue;
                    }
                    if (child is not FileInfo file || !Scanner.Old(file.CreationTimeUtc,file.LastWriteTimeUtc,now) ||
                        Scanner.Match(file,overlaps,rule) is not { } match ||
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
                    yield return FileTarget(file,match,folderId,usage,reportReady,ownChanges);
                }
            }
        }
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
    private static bool InactiveReport(string root,Rule rule,CancellationToken token,
        Dictionary<string,(FileIdentity Parent,DateTime Written)>? ownChanges=null)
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
                if (!FileIdentity.Available(item.FullName) || FileIdentity.Read(item.FullName)==null) return false;
                continue;
            }
            foreach (var child in dir.EnumerateFileSystemInfos())
            {
                if (visited+pending.Count>=4096) return false;
                pending.Push(child);
            }
        }
        return true;
    }

    private static ExtendedTarget FileTarget(FileInfo file,Rule rule,FileIdentity parent,UsageGuard usage,bool reportReady,
        Dictionary<string,(FileIdentity Parent,DateTime Written)> ownChanges)
    {
        string path=file.FullName;
        string folder=file.DirectoryName!;
        var item=new Candidate(path,file.Length,file.LastWriteTimeUtc,rule)
        {
            Created=file.CreationTimeUtc,Identity=FileIdentity.Read(path)
        };
        string? Block(UsageGuard probe,bool recheck)
        {
            try
            {
                if (rule.Group==SystemCategory && !Administrator()) return Elevated;
                if (item.Identity==null || (file.Attributes&FileAttributes.ReadOnly)!=0) return Unknown;
                if (rule.Id=="extra.wer" && (!reportReady ||
                    recheck && !InactiveReport(ReportRoot(path,rule),rule,CancellationToken.None,ownChanges)))
                    return "同份錯誤報告仍有新檔案、使用中或無法完整核對，已保留。";
                if (recheck && (!Folder(folder) || FileIdentity.Read(folder,directory:true)!=parent ||
                    FileIdentity.Read(path,item)==null || !Scanner.Within(path,rule.Root) ||
                    !Scanner.AllowedExtension(new FileInfo(path),rule) ||
                    !Scanner.Old(item.Created,item.Modified,DateTime.UtcNow,rule.MinDays))) return Unknown;
                return probe.Check(rule,path);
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
        return new(path,rule.Group,rule.Category+"。"+rule.Reason,false,
            ()=>hold==null && Block(new UsageGuard(),true)==null,hold,rule.Id=="extra.wer" ? RememberParent : null);
    }
}
