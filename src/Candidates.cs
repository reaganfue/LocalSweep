using System.IO;

namespace LocalSweep;

public sealed partial class Scanner
{
    // Windows cloud providers may set either recall flag without setting Offline.
    internal const FileAttributes Skip = FileAttributes.ReparsePoint | FileAttributes.Offline | FileAttributes.System |
        (FileAttributes)(0x00040000|0x00400000);

    public static bool Old(DateTime created, DateTime modified, DateTime now, int days=7)
    {
        if (days<7 || days>now.Ticks/TimeSpan.TicksPerDay) return false;
        DateTime end = now.AddDays(-days);
        return created > DateTime.FromFileTimeUtc(0) && modified > DateTime.FromFileTimeUtc(0)
            && created < end && modified < end;
    }

    internal static bool Within(string path, string parent)
    {
        var prefix = Path.EndsInDirectorySeparator(parent) ? parent : parent + Path.DirectorySeparatorChar;
        return path.Equals(parent, StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith(prefix,StringComparison.OrdinalIgnoreCase);
    }

    public static Rule[] StandardRules()
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(local)) throw new IOException();
        return Legacy(local);
    }

    internal static Rule[] Legacy(string local)
    {
        return [
            new(Path.Combine(local,"Temp"),"使用者暫存","暫存或記錄檔，仍可能由應用程式使用。",[".tmp",".temp",".log"])
                { Id="user.temp", Group="使用者", Impact=Impact.Confirm },
            new(Path.Combine(local,"CrashDumps"),"錯誤傾印","應用程式當機時產生，可能仍有診斷用途。",[".dmp"])
                { Id="user.dumps", Group="使用者", Impact=Impact.Preserve },
            new(Path.Combine(local,"D3DSCache"),"DirectX 快取","著色器快取，之後可能需要重新編譯。")
                { Id="gpu.directx", Group="顯示卡", Access=RuleAccess.Confirm, Impact=Impact.Rebuildable },
            new(Path.Combine(local,@"Google\Chrome\User Data\Default\Cache\Cache_Data"),"Chrome 快取","預設設定檔的網頁快取，之後可能需要重新下載。")
                { Id="chrome.cache", Group="瀏覽器", Owners="chrome", LockPath=Path.Combine(local,@"Google\Chrome\User Data\lockfile"),
                  Impact=Impact.Rebuildable },
            new(Path.Combine(local,@"Microsoft\Edge\User Data\Default\Cache\Cache_Data"),"Edge 快取","預設設定檔的網頁快取，之後可能需要重新下載。")
                { Id="edge.cache", Group="瀏覽器", Owners="msedge", LockPath=Path.Combine(local,@"Microsoft\Edge\User Data\lockfile"),
                  Impact=Impact.Rebuildable },
            new(Path.Combine(local,@"Google\Chrome\User Data\Default\Code Cache\js"),"Chrome 程式碼快取","Chrome 預設設定檔的 JavaScript 快取，下次瀏覽時可能需要重新編譯。")
                { Id="chrome.js", Group="瀏覽器", Owners="chrome", LockPath=Path.Combine(local,@"Google\Chrome\User Data\lockfile"),
                  Impact=Impact.Rebuildable },
            new(Path.Combine(local,@"Microsoft\Edge\User Data\Default\Code Cache\js"),"Edge 程式碼快取","Edge 預設設定檔的 JavaScript 快取，下次瀏覽時可能需要重新編譯。")
                { Id="edge.js", Group="瀏覽器", Owners="msedge", LockPath=Path.Combine(local,@"Microsoft\Edge\User Data\lockfile"),
                  Impact=Impact.Rebuildable },
            new(Path.Combine(local,@"npm-cache\_logs"),"npm 日誌","npm 操作記錄，排查套件安裝錯誤時可能需要保留。",[".log"])
                { Id="npm.logs", Group="開發工具", Owners="node", Impact=Impact.Preserve },
            new(Path.Combine(local,@"pip\Cache\http-v2"),"pip 下載快取","pip 的 HTTP 回應快取，離線安裝時可能需要保留。")
                { Id="pip.http-v2", Group="開發工具", Owners="python|pythonw|pip", Impact=Impact.Confirm },
            new(Path.Combine(local,@"pip\Cache\wheels"),"pip 套件快取","已建置的 Python 套件，下次安裝時可能需要重新建置。",[".whl"])
                { Id="pip.wheels", Group="開發工具", Owners="python|pythonw|pip", Impact=Impact.Confirm },
            new(Path.Combine(local,@"NuGet\v3-cache"),"NuGet 快取","NuGet 的套件來源快取，下次還原套件時可能需要連線。",[".dat"])
                { Id="nuget.v3", Group="開發工具", Owners="dotnet|nuget|devenv", Impact=Impact.Confirm }
        ];
    }

    internal static bool AllowedExtension(FileInfo file, Rule rule)
    {
        if (rule.TopOnly && !string.Equals(file.DirectoryName,rule.Root,StringComparison.OrdinalIgnoreCase) ||
            rule.Prefix!=null && !file.Name.StartsWith(rule.Prefix,StringComparison.OrdinalIgnoreCase) ||
            rule.Extensions!=null && !rule.Extensions.Contains(file.Extension,StringComparer.OrdinalIgnoreCase))
            return false;
        if (ProtectedPaths.Contains(file.FullName,rule)) return false;
        if (rule.DeepRoots!=null) return DeepRules.NameMatches(file,rule);
        // pip's HTTP cache is sharded. Never treat a document or script placed
        // beside the cached responses as a disposable HTTP payload.
        if (rule.Id=="pip.http-v2")
        {
            var parts=Path.GetRelativePath(rule.Root,file.FullName).Split('\\');
            // pip uses the first five characters of a SHA-224 key as
            // separate directories, with an optional .body suffix.
            string key=file.Name.EndsWith(".body",StringComparison.Ordinal) ? file.Name[..^5] : file.Name;
            if (parts.Length!=6 || key.Length!=56 || !key.All(c=>c is >= '0' and <= '9' or >= 'a' and <= 'f')) return false;
            for (int i=0;i<5;i++)
                if (parts[i].Length!=1 || parts[i][0]!=key[i]) return false;
            return true;
        }
        if (rule.Id is "user.temp" or "windows.temp" && file.Name.StartsWith("MSI",StringComparison.OrdinalIgnoreCase)
            && file.Extension.Equals(".log",StringComparison.OrdinalIgnoreCase)) return false;
        return true;
    }

    // A single label and traversal own the path, but access, retention and impact are
    // independent constraints. A GPU cache inside Temp must keep both sets of safeguards.
    internal static Rule? Match(FileInfo file,IEnumerable<Rule> targets,Rule? traversal=null)
    {
        var matches=targets.Where(r=>Within(file.FullName,r.Root) && file.FullName.Length>r.Root.Length &&
            AllowedExtension(file,r)).ToArray();
        if (matches.Length==0) return null;
        var owner=matches.OrderByDescending(r=>r.Access).ThenByDescending(r=>r.MinDays)
            .ThenByDescending(r=>r.Root.Length).ThenBy(r=>r.Id,StringComparer.Ordinal).First();
        if (traversal!=null && !ReferenceEquals(traversal,owner)) return null;
        if (matches.Length==1) return owner;
        var impact=matches.Any(r=>r.Impact==Impact.Blocked) ? Impact.Blocked : matches.Max(r=>r.Impact);
        var days=matches.Max(r=>r.MinDays);
        if (owner.Impact==impact && owner.MinDays==days) return owner;
        return owner with
        {
            Impact=impact, MinDays=days,
            Reason=owner.Reason+" 同時符合其他規則，採用較嚴格的保留條件。"
        };
    }

    internal static bool AllowedAncestors(string directory, Rule rule)
    {
        if (ProtectedPaths.NoRead(directory) || ProtectedPaths.InventoryOnly(directory)) return false;
        // Inspect from the drive down. A drive root may itself be marked System.
        var chain = new Stack<DirectoryInfo>();
        for (DirectoryInfo? d = new(directory); d != null; d = d.Parent) chain.Push(d);
        foreach (var folder in chain)
        {
            var mask = Within(folder.FullName,rule.Root) ? Skip : Skip & ~FileAttributes.System;
            if ((File.GetAttributes(folder.FullName) & mask) != 0) return false;
        }
        return !ProtectedPaths.SyncFolder(directory);
    }

    private Preview FindCandidates(string scope, Rule[] targets, CancellationToken token,int errors=0)
    {
        DateTime now = DateTime.UtcNow;
        var items = new List<Candidate>();
        int skipped = errors, readErrors = errors;
        var seen=new HashSet<string>(StringComparer.Ordinal);
        var usage=new UsageGuard();
        // Deep roots exclude the built-in application and system trees. Their file patterns are disjoint.
        var standard=targets.Where(r=>r.DeepRoots==null).ToArray();
        bool fixedDrive=new DriveInfo(scope[..3]).DriveType==DriveType.Fixed;
        foreach (var rule in targets)
        {
            token.ThrowIfCancellationRequested();
            string? start = Within(scope,rule.Root) ? scope : Within(rule.Root,scope) ? rule.Root : null;
            if (start == null) continue;
            if (rule.TopOnly && !start.Equals(rule.Root,StringComparison.OrdinalIgnoreCase)) continue;
            Rule[] overlaps=rule.DeepRoots!=null ? [rule] :
                standard.Where(r=>Within(rule.Root,r.Root) || Within(r.Root,rule.Root)).ToArray();
            try
            {
                if (!AllowedAncestors(start,rule)) { skipped++; continue; }
            }
            catch (Exception e) when (e is DirectoryNotFoundException or FileNotFoundException) { continue; }
            catch (Exception e) when (e is UnauthorizedAccessException or IOException) { skipped++; readErrors++; continue; }

            var todo = new Stack<DirectoryInfo>();
            todo.Push(new(start));
            while (todo.TryPop(out var dir))
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    if ((File.GetAttributes(dir.FullName) & Skip) != 0 || ProtectedPaths.SyncFolder(dir.FullName) ||
                        ProtectedPaths.InventoryOnly(dir.FullName)) { skipped++; continue; }
                    foreach (var entry in ReadDirectory(dir))
                    {
                        token.ThrowIfCancellationRequested();
                        if ((entry.Attributes & Skip) != 0)
                        { skipped++; continue; }
                        if (entry is DirectoryInfo child) { if (!rule.TopOnly) todo.Push(child); continue; }
                        if (entry is not FileInfo file || !Old(file.CreationTimeUtc,file.LastWriteTimeUtc,now)) continue;
                        var match=overlaps.Length==1 ? (AllowedExtension(file,rule) ? rule : null) : Match(file,overlaps,rule);
                        if (match==null || match.Access==RuleAccess.Protected ||
                            !Old(file.CreationTimeUtc,file.LastWriteTimeUtc,now,match.MinDays) || !seen.Add(file.FullName)) continue;
                        var identity=FileIdentity.Read(file.FullName);
                        var candidate=new Candidate(file.FullName,file.Length,file.LastWriteTimeUtc,match)
                        {
                            Created=file.CreationTimeUtc, Identity=identity
                        };
                        if (match.Id=="deep.installers" && InstallerEvidence.Block(candidate) is { } reason)
                            match=match with {Access=RuleAccess.AnalyzeOnly,Impact=Impact.Blocked,Reason=reason};
                        string? hold=match.Access==RuleAccess.AnalyzeOnly ? null :
                            !fixedDrive ? "僅可回收本機固定磁碟上的檔案。" :
                            identity==null ? "無法確認檔案身分或存在硬連結。" :
                            (file.Attributes & FileAttributes.ReadOnly)!=0 ? "這是唯讀檔案。" :
                            usage.Check(match,file.FullName);
                        items.Add(candidate with {Rule=match,Hold=hold});
                    }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { skipped++; readErrors++; }
            }
        }
        return new(items.OrderByDescending(i=>i.Size).ToArray(),skipped) { ReadErrors=readErrors };
    }
}
