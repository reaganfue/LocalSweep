using System.IO;
using System.Security;

namespace LocalSweep;

internal sealed record AppCache(string Name,string Path,long Bytes,int Count)
{
    public string Amount => Units.Format(Bytes);
    public string CountLabel => $"{Count:N0} 個檔案";
}

internal sealed record AppCaches(AppCache[] Items,int Errors=0)
{
    // Only known catalog families qualify. A possible match is enough to withhold a cache.
    private static readonly Dictionary<string,string[]> Families=new(StringComparer.Ordinal)
    {
        ["chrome"]=["Chrome"], ["edge"]=["Microsoft Edge","MicrosoftEdge","msedge"],
        ["brave"]=["Brave"], ["opera"]=["Opera"], ["firefox"]=["Firefox"],
        ["discord"]=["Discord"], ["slack"]=["Slack"],
        ["vscode"]=["Visual Studio Code","VS Code","VSCode"], ["teams"]=["Teams"]
    };

    private static bool PossibleResidue(Rule rule,AppInventory inventory)
    {
        if (rule.Group is not ("瀏覽器" or "應用程式") || rule.Access!=RuleAccess.Recycle ||
            !Families.TryGetValue(rule.Id.Split('.')[0],out var aliases)) return false;
        return !inventory.Items.Any(item=>aliases.Any(name=>
            item.Name.Contains(name,StringComparison.OrdinalIgnoreCase) ||
            item.Key.Contains(name,StringComparison.OrdinalIgnoreCase)));
    }

    private static bool ReadError(Exception error) =>
        error is IOException or UnauthorizedAccessException or SecurityException or OverflowException;

    internal static bool CanPreview(string leaf,RuleRoots roots,AppInventory inventory,CancellationToken token)
    {
        if (inventory.Errors!=0) return false;
        var targets=RuleCatalog.ForScope(leaf,roots,token,out int errors);
        return errors==0 && targets.Any(rule=>rule.Root==leaf && PossibleResidue(rule,inventory) &&
            Scanner.AllowedAncestors(leaf,rule));
    }

    internal static AppCaches Scan(RuleRoots roots,AppInventory inventory,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (inventory.Errors>0) return new([]);
        var found=new List<AppCache>();
        int errors=0;
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var scope in new[]{roots.Local,roots.Roaming}.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            token.ThrowIfCancellationRequested();
            if (!Path.IsPathFullyQualified(scope) || !char.IsAsciiLetter(scope[0]) ||
                new DriveInfo(scope[..3]).DriveType!=DriveType.Fixed) { errors++; continue; }
            var targets=RuleCatalog.ForScope(scope,roots,token,out int unavailable);
            errors+=unavailable;
            foreach (var rule in targets)
            {
                token.ThrowIfCancellationRequested();
                if (!Scanner.Within(rule.Root,scope) || !PossibleResidue(rule,inventory) || !seen.Add(rule.Root)) continue;
                try
                {
                    if (!Scanner.AllowedAncestors(rule.Root,rule)) continue;
                }
                catch (Exception ex) when (ex is DirectoryNotFoundException or FileNotFoundException) { continue; }
                catch (Exception ex) when (ReadError(ex)) { errors++; continue; }
                try
                {
                    var cache=Measure(rule,token);
                    if (cache.Count!=0) found.Add(cache);
                }
                catch (Exception ex) when (ReadError(ex)) { errors++; }
            }
        }
        return new(found.OrderByDescending(cache=>cache.Bytes).ToArray(),errors);
    }

    // This total measures recognizable cache files of any age. The preview separately
    // checks age, locks, identity and exclusions before the user can select anything.
    private static AppCache Measure(Rule rule,CancellationToken token)
    {
        var pending=new Stack<DirectoryInfo>();
        pending.Push(new(rule.Root));
        int count=0;
        long bytes=0;
        while (pending.TryPop(out var folder))
        {
            token.ThrowIfCancellationRequested();
            if (!Scanner.AllowedAncestors(folder.FullName,rule)) continue;
            foreach (var entry in folder.EnumerateFileSystemInfos())
            {
                token.ThrowIfCancellationRequested();
                if ((entry.Attributes & Scanner.Skip)!=0) continue;
                if (entry is DirectoryInfo child) pending.Push(child);
                if (entry is not FileInfo file || !Scanner.AllowedExtension(file,rule)) continue;
                checked { count++; bytes+=file.Length; }
            }
        }
        return new(rule.Category,rule.Root,bytes,count);
    }
}
