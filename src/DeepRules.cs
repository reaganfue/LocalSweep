using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace LocalSweep;

// Discover project boundaries without treating an arbitrary "cache", "bin" or "obj" as disposable.
// Reconstruct the same rule from the target file during verification, without scanning the drive again.
internal static class DeepRules
{
    private static readonly StringComparison Ignore=StringComparison.OrdinalIgnoreCase;
    private static readonly string ProgramFiles=Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
    private static readonly string ProgramFilesX86=Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
    private static readonly HashSet<string> IgnoreTrees=new(StringComparer.OrdinalIgnoreCase)
    {
        ".git",".svn",".hg","$Recycle.Bin","System Volume Information",".nuget",".cargo",".venv",
        "WindowsApps","Program Files","Program Files (x86)","ProgramData","AppData","Windows"
    };

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath(in Guid id,uint flags,nint token,out nint path);

    internal static string? Downloads()
    {
        Guid folder=new("374DE290-123F-4565-9164-39C4925E467B");
        int hr=SHGetKnownFolderPath(in folder,0x4000,0,out var pointer);
        try { return hr==0 ? Marshal.PtrToStringUni(pointer) : null; }
        finally { Marshal.FreeCoTaskMem(pointer); }
    }

    private static bool SafeRoot(string path,RuleRoots roots)
    {
        if (!Path.IsPathFullyQualified(path) || !char.IsAsciiLetter(path[0]) || path.Length<=3 ||
            Path.GetFullPath(path)!=path || path.AsSpan(3).Contains(':')) return false;
        foreach (string forbidden in new[]{roots.Windows,roots.ProgramData,roots.Local,roots.Roaming,ProgramFiles,ProgramFilesX86})
            if (forbidden.Length>0 && Scanner.Within(path,forbidden)) return false;
        // This shared store lives outside AppData. Its protection cannot depend on an
        // earlier traversal succeeding, or on how the directory name was capitalized.
        if (Scanner.Within(path,roots.Profile) &&
            Scanner.Within(path,Path.Combine(roots.Profile,RuleCatalog.BunCache))) return false;
        return !path.Split('\\').Any(IgnoreTrees.Contains) && !ProtectedPaths.IsSensitiveTree(path);
    }

    private static Rule? Installer(RuleRoots roots,string? dir)
    {
        if (string.IsNullOrWhiteSpace(dir) || !SafeRoot(dir,roots) || dir.Equals(roots.Profile,Ignore)) return null;
        return new(dir,"下載的安裝檔","已核對安裝格式，仍可能是唯一的離線安裝檔。請先確認來源及用途。")
        {
            Id="deep.installers",Group="安裝檔",Access=RuleAccess.Confirm,Impact=Impact.Confirm,
            TopOnly=true,MinDays=30,DeepRoots=roots
        };
    }

    private static bool Regular(string path)
    {
        try { return (File.GetAttributes(path)&(Scanner.Skip|FileAttributes.Directory))==0; }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return false; }
    }

    private static Rule? Project(DirectoryInfo dir,RuleRoots roots)
    {
        if (dir.Parent is not { } parent) return null;
        const string reason="可由專案重新產生。下次建置可能較慢或需要連線還原相依套件。";
        Rule Make(string id,string name,string owners,string[] extensions,bool topOnly=false) =>
            new(dir.FullName,name,reason,extensions)
            {
                Id="deep."+id,Group="開發專案",Access=RuleAccess.Confirm,Impact=Impact.Confirm,
                DeepRoots=roots,Owners=owners,TopOnly=topOnly
            };
        if (dir.Name.Equals("__pycache__",Ignore))
            return Make("python","Python 位元組碼","python|pythonw|py",[".pyc"],true);
        if (dir.Name.Equals("obj",Ignore))
        {
            if (!parent.EnumerateFiles().Any(f=>
                (f.Extension.ToLowerInvariant() is ".csproj" or ".fsproj" or ".vbproj") &&
                (f.Attributes & Scanner.Skip)==0)) return null;
            return Make("dotnet",".NET 還原快取","dotnet|MSBuild|devenv",[".json",".cache",".props",".targets"],true);
        }
        bool next=dir.Name.Equals("cache",Ignore) && parent.Name.Equals(".next",Ignore);
        bool modules=dir.Name.Equals(".cache",Ignore) && parent.Name.Equals("node_modules",Ignore);
        if (!(next || modules) || parent.Parent==null ||
            !Regular(Path.Combine(parent.Parent.FullName,"package.json"))) return null;
        return next ? Make("next","Next.js 建置快取","node",[".pack",".gz",".br"]) :
            Make("node","Node.js 建置快取","node",[".pack",".json",".gz",".br"]);
    }

    internal static bool NameMatches(FileInfo file,Rule rule)
    {
        string name=file.Name;
        switch (rule.Id)
        {
            case "deep.installers":
                if (file.Extension.ToLowerInvariant() is ".part" or ".crdownload" or ".partial")
                    name=Path.GetFileNameWithoutExtension(name);
                if (Path.GetExtension(name).ToLowerInvariant() is ".msi" or ".msix" or ".msixbundle" or ".appx" or ".appxbundle")
                    return true;
                if (!name.EndsWith(".exe",Ignore)) return false;
                string stem=Path.GetFileNameWithoutExtension(name);
                return Regex.IsMatch(stem,@"(?:^|[-_. ])(?:setup|installer)(?:[-_. ](?:x64|x86|arm64|v?[0-9.]+))*$",
                    RegexOptions.IgnoreCase|RegexOptions.CultureInvariant|RegexOptions.NonBacktracking)
                    || stem.EndsWith("Setup",StringComparison.Ordinal) || stem.EndsWith("Installer",StringComparison.Ordinal);
            case "deep.python":
                int tag=name.IndexOf(".cpython-",StringComparison.Ordinal);
                return tag>0 && Regex.IsMatch(name[(tag+9)..],@"^\d{2,3}(?:\.opt-[12])?\.pyc$") &&
                    Regular(Path.Combine(Directory.GetParent(rule.Root)!.FullName,name[..tag]+".py"));
            case "deep.dotnet":
                if (name.ToLowerInvariant() is "project.assets.json" or "project.nuget.cache") return true;
                int split=name.IndexOf(".nuget.",Ignore);
                return split>0 && (name[split..].ToLowerInvariant() is ".nuget.dgspec.json" or ".nuget.g.props" or ".nuget.g.targets") &&
                    (Path.GetExtension(name[..split]).ToLowerInvariant() is ".csproj" or ".fsproj" or ".vbproj") &&
                    Regular(Path.Combine(Directory.GetParent(rule.Root)!.FullName,name[..split]));
            case "deep.next":
            case "deep.node":
                var rel=Path.GetRelativePath(rule.Root,file.FullName);
                if (rel.StartsWith("babel-loader\\",Ignore) && rule.Id=="deep.node")
                    return name.EndsWith(".json",Ignore);
                return rel.StartsWith("webpack\\",Ignore) && (name.EndsWith(".pack",Ignore) ||
                    name.EndsWith(".pack.gz",Ignore) || name.EndsWith(".pack.br",Ignore));
            default: return false;
        }
    }

    internal static bool Matches(Candidate file,RuleRoots roots)
    {
        var dir=new DirectoryInfo(file.Rule.Root);
        if (!SafeRoot(dir.FullName,roots) || !Scanner.Within(file.Path,dir.FullName) ||
            !Scanner.AllowedAncestors(dir.FullName,file.Rule)) return false;
        var rule=file.Rule.Id=="deep.installers" ? Installer(roots,roots.DownloadsPath()) : Project(dir,roots);
        return rule!=null && ScanComparison.SameRule(file.Rule,rule) && Scanner.AllowedExtension(new FileInfo(file.Path),rule);
    }

    internal static Rule[] Discover(string scope,RuleRoots roots,CancellationToken token,ref int errors)
    {
        var rules=new List<Rule>();
        // An intentionally excluded location does not make a comparison incomplete.
        var downloads=roots.DownloadsPath();
        if (string.IsNullOrWhiteSpace(downloads) || !Path.IsPathFullyQualified(downloads))
        {
            if (Scanner.Within(roots.Profile,scope)) errors++;
        }
        else if (Scanner.Within(downloads,scope) && Installer(roots,downloads) is { } installer)
            rules.Add(installer);

        // A scan can start inside a cache. Resolve only its ancestors, then descend from scope.
        var start=new DirectoryInfo(scope);
        var pending=new Stack<DirectoryInfo>();
        for (DirectoryInfo? ancestor=start.Parent;ancestor?.Parent!=null;ancestor=ancestor.Parent)
        {
            token.ThrowIfCancellationRequested();
            if (!SafeRoot(ancestor.FullName,roots)) continue;
            try
            {
                if (Scanner.AllowedAncestors(ancestor.FullName,new(ancestor.FullName,"","")) &&
                    Project(ancestor,roots) is { } rule && !rule.TopOnly)
                {
                    rules.Add(rule);
                    return rules.ToArray();
                }
            }
            catch (Exception e) when (e is UnauthorizedAccessException or IOException) { errors++; }
        }
        pending.Push(start);
        while (pending.TryPop(out var dir))
        {
            token.ThrowIfCancellationRequested();
            if (dir.Parent!=null && !SafeRoot(dir.FullName,roots)) continue;
            try
            {
                if (dir.Parent!=null && (dir.Attributes&Scanner.Skip)!=0 || ProtectedPaths.SyncFolder(dir.FullName)) continue;
                if (Project(dir,roots) is { } rule)
                {
                    rules.Add(rule);
                    continue;
                }
                bool modules=dir.Name.Equals("node_modules",Ignore), next=dir.Name.Equals(".next",Ignore);
                foreach(var child in dir.EnumerateDirectories())
                {
                    token.ThrowIfCancellationRequested();
                    if ((child.Attributes&Scanner.Skip)!=0 || IgnoreTrees.Contains(child.Name)) continue;
                    if (modules && !child.Name.Equals(".cache",Ignore) || next && !child.Name.Equals("cache",Ignore)) continue;
                    pending.Push(child);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { errors++; }
        }
        return rules.ToArray();
    }
}
