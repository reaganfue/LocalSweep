using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LocalSweep;

internal static partial class ProjectRules
{
    private const StringComparison Ignore=StringComparison.OrdinalIgnoreCase;
    private const string Unknown="無法完整核對專案、目錄或使用狀態，已保留。";
    private const string Unsupported="缺少對應的專案標記或可重建的產物，請手動確認。";
    private static readonly HashSet<string> Artifacts=new(StringComparer.OrdinalIgnoreCase)
    {
        "node_modules","vendor",".venv","venv","__pycache__",".pytest_cache","target","build","dist",
        ".next",".nuxt",".turbo",".parcel-cache","bin","obj",".gradle","Library"
    };
    private static readonly HashSet<string> Omit=new(StringComparer.OrdinalIgnoreCase)
    {
        ".idea",".vs",".nuget",".cargo",".rustup",".bun",".npm",".pnpm-store",".yarn",".cache",
        ".codex",".vscode",".local",".config","Windows","Program Files","Program Files (x86)","ProgramData"
    };

    private static bool SafeProject(string path,RuleRoots roots)
    {
        if (!ExtendedRules.Folder(path) || path.Split('\\').Any(part=>Artifacts.Contains(part) || Omit.Contains(part)) ||
            Scanner.Within(AppContext.BaseDirectory,path) || path.Equals(roots.Profile,Ignore)) return false;
        foreach (var restricted in new[]{roots.Windows,roots.ProgramData,roots.Roaming,
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)})
            if (restricted.Length>0 && Scanner.Within(path,restricted)) return false;
        if (Scanner.Within(path,Path.Combine(roots.Profile,"AppData")) || Scanner.Within(path,roots.Local))
            return path.StartsWith(Path.Combine(roots.Local,"Temp")+"\\",Ignore);
        return true;
    }

    private static bool ExcludedPath(string path,Exclusions? excluded) =>
        excluded?.Matches(path)==true || ProtectedPaths.NoRead(path);

    // A project may have eligible siblings. An artifact must be safe as a whole.
    private static bool ExcludedTarget(string path,bool directory,Exclusions? excluded) =>
        ExcludedPath(path,excluded) || excluded?.ContainsDescendant(path,directory)==true ||
        directory && ProtectedPaths.NoReadRoots.Any(root=>Scanner.Within(root,path));

    private static bool InsideUnityTree(string path,Exclusions? excluded)
    {
        for (DirectoryInfo? dir=new(path); dir!=null; dir=dir.Parent)
        {
            if (dir.Name.ToLowerInvariant() is not ("assets" or "library" or "temp" or "packages") ||
                dir.Parent is not { } parent) continue;
            try
            {
                var assets=Path.Combine(parent.FullName,"Assets");
                var settings=Path.Combine(parent.FullName,"ProjectSettings");
                var version=Path.Combine(settings,"ProjectVersion.txt");
                if (ExcludedPath(assets,excluded)) return true;
                if (!Exists(assets)) continue;
                if (ExcludedPath(settings,excluded)) return true;
                if (!Exists(settings)) continue;
                if (!ExtendedRules.Folder(assets) || !ExtendedRules.Folder(settings) ||
                    ExcludedPath(version,excluded) || Exists(version)) return true;
            }
            catch (Exception e) when (ExtendedRules.ReadFailure(e)) { return true; }
        }
        return false;
    }

    private static bool ProjectMarker(FileInfo file) =>
        (file.Attributes&FileInventory.Skip)==0 && (file.Name.ToLowerInvariant() is "package.json" or
            "composer.json" or "cargo.toml" or "go.mod" or "pom.xml" or "build.gradle" or "build.gradle.kts" or
            "requirements.txt" or "pyproject.toml" or "setup.py" or "cmakelists.txt" ||
            file.Extension.ToLowerInvariant() is ".csproj" or ".fsproj" or ".vbproj" or ".sln");

    internal static IEnumerable<ExtendedTarget> Scan(string root,CancellationToken token,bool unity=false,
        Func<string,bool>? syncFolder=null,Exclusions? excluded=null,Action<string>? skipped=null)
    {
        token.ThrowIfCancellationRequested();
        var roots=RuleRoots.Current;
        root=Path.TrimEndingDirectorySeparator(root);
        if (ExcludedPath(root,excluded))
        {
            skipped?.Invoke("排除或禁讀");
            yield break;
        }
        if (!SafeProject(root,roots) || FileIdentity.Read(root,directory:true) is not { } rootId)
            throw new IOException("請選擇本機固定磁碟上的專案或專案集合，不支援磁碟根目錄、連結或受保護位置。");
        var pending=new Stack<(string Path,int Depth)>();
        pending.Push((root,0));
        var processes=new Lazy<string[]?>(ProcessPaths);
        while (pending.TryPop(out var next))
        {
            token.ThrowIfCancellationRequested();
            if (ExcludedPath(next.Path,excluded) || !SafeProject(next.Path,roots) || InsideUnityTree(next.Path,excluded))
            {
                skipped?.Invoke("受保護的目錄");
                continue;
            }
            var candidates=new List<FileSystemInfo>();
            bool project=false;
            try
            {
                foreach (var item in new DirectoryInfo(next.Path).EnumerateFileSystemInfos())
                {
                    token.ThrowIfCancellationRequested();
                    if (ExcludedPath(item.FullName,excluded))
                    {
                        skipped?.Invoke("排除或禁讀");
                        continue;
                    }
                    if ((item.Attributes&FileInventory.Skip)!=0)
                    {
                        skipped?.Invoke("連結、離線或系統項目");
                        continue;
                    }
                    if (item is FileInfo file)
                    {
                        if (ProjectMarker(file)) project=true;
                        if (file.Extension.Equals(".log",Ignore)) candidates.Add(file);
                    }
                    else if (Artifacts.Contains(item.Name))
                    {
                        if (ExcludedTarget(item.FullName,true,excluded)) skipped?.Invoke("產物內有排除或禁讀項目");
                        else if (!item.Name.Equals("Library",Ignore)) candidates.Add(item);
                        else if (!unity) skipped?.Invoke("未啟用 Unity Library");
                        else if (UnityFolders(next.Path,excluded)) candidates.Add(item);
                        else skipped?.Invoke("無法核對 Unity 標記");
                    }
                    else if (Omit.Contains(item.Name)) skipped?.Invoke("受保護的目錄");
                    else if (next.Depth>=4) skipped?.Invoke("超過四層深度");
                    else pending.Push((item.FullName,next.Depth+1));
                }
            }
            catch (Exception e) when (ExtendedRules.ReadFailure(e))
            {
                if (next.Depth==0) throw new IOException("無法讀取專案根目錄。",e);
                skipped?.Invoke("目錄讀取失敗");
                continue;
            }
            if (candidates.Count==0) continue;
            if (FileIdentity.Read(next.Path,directory:true) is not { } projectId)
            {
                if (next.Depth==0) throw new IOException("無法核對專案根目錄。");
                skipped?.Invoke("無法核對專案身分");
                continue;
            }
            foreach (var item in candidates)
            {
                token.ThrowIfCancellationRequested();
                var path=item.FullName;
                var directory=item is DirectoryInfo;
                bool library=directory && item.Name.Equals("Library",Ignore);
                if (!project && !library)
                {
                    skipped?.Invoke("產物缺少專案標記");
                    continue;
                }
                if (ExcludedTarget(path,directory,excluded))
                {
                    skipped?.Invoke("排除或禁讀");
                    continue;
                }
                if (FileIdentity.Read(path,directory:directory) is not { } id)
                {
                    skipped?.Invoke("無法核對產物身分或連結");
                    continue;
                }
                var target=new Artifact(root,rootId,next.Path,projectId,path,id,directory,syncFolder,excluded);
                var hold=target.Block(processes,token,out var bytes);
                token.ThrowIfCancellationRequested();
                string? cost=item.Name.ToLowerInvariant() switch
                {
                    "node_modules" or "vendor" or ".venv" or "venv"=>"須下載",
                    "__pycache__" or ".pytest_cache"=>"離線重建",
                    _=>directory ? "重建耗時" : null
                };
                yield return new(path,"開發專案",library
                    ? "Unity Library。請先關閉編輯器並備份，整個目錄會一起移動。重新匯入素材、下載套件與編譯可能耗時。"
                    : directory
                    ? "將整個產物資料夾一併回收。請確認沒有手動修改，之後可能需要網路重新安裝相依套件或建置。"
                    : "專案直屬記錄檔，疑難排解時可能仍需要。",directory,
                    ()=>hold==null && target.Block(new(ProcessPaths),CancellationToken.None,out var current)==null &&
                        current==bytes,hold){Cost=cost,InventoryBytes=bytes};
            }
        }
        token.ThrowIfCancellationRequested();
    }

    private sealed record Artifact(string Root,FileIdentity RootId,string Project,FileIdentity ProjectId,
        string Target,FileIdentity TargetId,bool Directory,Func<string,bool>? SyncFolder,Exclusions? Excluded)
    {
        internal string? Block(Lazy<string[]?> processes,CancellationToken token,out long? bytes)
        {
            bytes=null;
            try
            {
                if (ExcludedTarget(Target,Directory,Excluded) || !SafeProject(Project,RuleRoots.Current) ||
                    InsideUnityTree(Project,Excluded) ||
                    !Scanner.Within(Project,Root) ||
                    !Project.Equals(Path.GetDirectoryName(Target),Ignore) || FileIdentity.Read(Root,directory:true)!=RootId ||
                    FileIdentity.Read(Project,directory:true)!=ProjectId || FileIdentity.Read(Target,directory:Directory)!=TargetId)
                    return Unknown;
                bool library=Directory && Path.GetFileName(Target).Equals("Library",Ignore);
                if (library)
                {
                    if (!UnityFolders(Project,Excluded) || !UnityProject()) return Unsupported;
                }
                else
                {
                    var markers=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var file in new DirectoryInfo(Project).EnumerateFiles())
                    {
                        token.ThrowIfCancellationRequested();
                        if (!ExcludedPath(file.FullName,Excluded) && ProjectMarker(file) &&
                            FileIdentity.Inspect(file.FullName)!=null) markers.Add(file.Name);
                    }
                    if (markers.Count==0 || !Kind(markers)) return Unsupported;
                }
                if (processes.Value is not { Length:>0 } snapshot) return Unknown;
                if (library && (NamesPath(snapshot,Project) || snapshot.Any(s=>s.EndsWith(@"\Unity.exe",Ignore))))
                    return "請先關閉 Unity 編輯器及使用此專案的程式。";
                if (NamesPath(snapshot,Target)) return "其他程序正在使用這個路徑，請關閉後重新掃描。";
                token.ThrowIfCancellationRequested();
                if (!RepositoryDataAllowed() || !Untracked(Project,Target)) return "受版本控制或無法核對追蹤狀態，已保留。";
                return InspectTree(token,out bytes);
            }
            catch (Exception e) when (ExtendedRules.ReadFailure(e) ||
                e is JsonException or InvalidOperationException or InvalidDataException or OverflowException)
            { return Unknown; }
        }

        // Untracked probes ancestor metadata. Do not let it consult an excluded repository or index.
        private bool RepositoryDataAllowed()
        {
            for (DirectoryInfo? dir=new(Project);dir!=null;dir=dir.Parent)
            {
                string root=dir.FullName;
                string repo=Path.Combine(root,".git");
                if (ExcludedPath(Path.Combine(root,".hg"),Excluded) ||
                    ExcludedPath(Path.Combine(root,".svn"),Excluded) || ExcludedPath(repo,Excluded)) return false;
                if (Exists(repo)) return !ExcludedTarget(repo,true,Excluded);
            }
            return true;
        }

        private bool UnityProject()
        {
            var temp=Path.Combine(Project,"Temp");
            var unityLock=Path.Combine(temp,"UnityLockfile");
            if (ExcludedPath(temp,Excluded) || Exists(temp) && (!ExtendedRules.Folder(temp) ||
                ExcludedPath(unityLock,Excluded) || Exists(unityLock))) return false;
            string version=ReadMarker(Path.Combine(Project,@"ProjectSettings\ProjectVersion.txt"));
            if (!Regex.IsMatch(version,@"(?m)^m_EditorVersion: [0-9]{4}\.[0-9]+\.[0-9]+[abfp][0-9]+\r?$")) return false;
            using var doc=JsonDocument.Parse(ReadMarker(Path.Combine(Project,@"Packages\manifest.json")));
            return doc.RootElement.TryGetProperty("dependencies",out var items) && items.ValueKind==JsonValueKind.Object;
        }

        private string ReadMarker(string path)
        {
            if (ExcludedPath(path,Excluded) || FileIdentity.Inspect(path) is not {Size:>0 and <=1048576} file)
                throw new InvalidDataException();
            using var stream=FileIdentity.OpenIndexed(file);
            using var reader=new StreamReader(stream);
            string value=reader.ReadToEnd();
            FileIdentity.VerifyIndexed(stream,file);
            return value;
        }

        private bool Package(string path,bool build=false)
        {
            using var json=JsonDocument.Parse(ReadMarker(path));
            var obj=json.RootElement;
            return obj.ValueKind==JsonValueKind.Object && (!build || (obj.TryGetProperty("scripts",out var scripts) &&
                scripts.ValueKind==JsonValueKind.Object && scripts.TryGetProperty("build",out var command) &&
                command.ValueKind==JsonValueKind.String && !string.IsNullOrWhiteSpace(command.GetString())));
        }

        private bool Kind(HashSet<string> markers)
        {
            bool Has(params string[] names)=>names.Any(markers.Contains);
            bool Node(bool build=false)=>Has("package.json") && Package(Path.Combine(Project,"package.json"),build);
            bool Gradle()=>Has("build.gradle","build.gradle.kts");
            if (!Directory) return Target.EndsWith(".log",Ignore) &&
                (markers.Count>1 || !Has("package.json") || Node());
            string kind=Path.GetFileName(Target).ToLowerInvariant();
            return kind switch
            {
                "node_modules" or ".next" or ".nuxt" or ".turbo" or ".parcel-cache"=>Node(),
                "vendor"=>Has("go.mod","composer.json"),
                ".venv" or "venv" or "__pycache__" or ".pytest_cache"=>Has("requirements.txt","pyproject.toml","setup.py"),
                "target"=>Has("Cargo.toml","pom.xml"),
                "build" or "dist"=>kind=="build" && (Gradle() || Has("CMakeLists.txt")) ||
                    Has("setup.py") || Has("pyproject.toml") &&
                    Regex.IsMatch(ReadMarker(Path.Combine(Project,"pyproject.toml")),@"(?m)^\s*\[build-system\]") || Node(true),
                "bin" or "obj"=>markers.Any(name=>Path.GetExtension(name).ToLowerInvariant() is ".csproj" or ".fsproj" or ".vbproj"),
                ".gradle"=>Gradle(),
                _=>false
            };
        }

        private string? InspectTree(CancellationToken token,out long? bytes)
        {
            bytes=null;
            long total=0;
            var guard=new Rule(Project,"","");
            string kind=Directory ? Path.GetFileName(Target).ToLowerInvariant() : "*.log";
            var pending=new Stack<FileSystemInfo>();
            pending.Push(Directory ? new DirectoryInfo(Target) : new FileInfo(Target));
            int count=0;
            bool signature=false, executable=false;
            while (pending.TryPop(out var item))
            {
                token.ThrowIfCancellationRequested();
                string path=item.FullName;
                if (++count>250000 || ExcludedPath(path,Excluded) ||
                    (item.Attributes&(FileInventory.Skip|FileAttributes.ReadOnly))!=0 ||
                    item.Name.EndsWith('.') || item.Name.EndsWith(' ') || ExtendedRules.Personal(item) ||
                    ProtectedPaths.Contains(path,guard) ||
                    item is DirectoryInfo && !ExtendedRules.CanDescend(path,SyncFolder) ||
                    item.Name.Equals(".idea",Ignore) || !Free(path,item is DirectoryInfo)) return Unknown;
                if (item is DirectoryInfo dir)
                {
                    if (kind=="library" && path!=Target && !UnityGenerated(Path.GetRelativePath(Target,path),true))
                        return Unsupported;
                    // A single valid module cannot vouch for an arbitrary sibling.
                    // Validate each direct package, including @scope/package.
                    if (kind=="node_modules" && path!=Target)
                    {
                        var parts=Path.GetRelativePath(Target,path).Split('\\');
                        if (parts.Length==1 && !parts[0].StartsWith('@') &&
                            parts[0] is not (".bin" or ".cache" or ".pnpm") ||
                            parts.Length==2 && parts[0].StartsWith('@'))
                        {
                            if (!Package(Path.Combine(path,"package.json"))) return Unsupported;
                            signature=true;
                        }
                    }
                    foreach (var child in dir.EnumerateFileSystemInfos())
                    {
                        token.ThrowIfCancellationRequested();
                        if (pending.Count+count>=250000) return Unknown;
                        pending.Push(child);
                    }
                    continue;
                }
                if (FileIdentity.Inspect(path) is not {Size:>=0} file) return Unknown;
                total=checked(total+file.Size);
                string relative=Path.GetRelativePath(Target,path).ToLowerInvariant();
                string ext=item.Extension.ToLowerInvariant();
                if (kind=="library" && !UnityGenerated(relative,false)) return Unsupported;
                if (kind=="node_modules" && !relative.Contains('\\') &&
                    relative is not (".package-lock.json" or ".modules.yaml" or ".yarn-integrity" or ".pnpm-workspace-state-v1.json"))
                    return Unsupported;
                if (kind is "bin" or "obj" or "dist" or "build" or "target" &&
                    ext is ".csproj" or ".fsproj" or ".vbproj" or ".sln" or ".ps1" or ".py" or ".go" or ".rs" or ".php")
                    return Unsupported;
                if (kind is "bin" or "dist" or "build" or "target" &&
                    ext is ".cs" or ".vb" or ".fs" or ".java" or ".cpp" or ".c" or ".h" or ".tsx" or ".jsx")
                    return Unsupported;
                if (kind=="__pycache__" && ext!=".pyc") return Unsupported;
                if (kind is "venv" or ".venv" && relative is @"scripts\python.exe" or @"bin\python") executable=true;
                signature|=kind switch
                {
                    "library"=>relative is "artifactdb" or "sourceassetdb",
                    "vendor"=>relative is @"composer\installed.json" or @"composer\installed.php" or "modules.txt" or "autoload.php",
                    "venv" or ".venv"=>relative=="pyvenv.cfg",
                    "__pycache__"=>item.Name.Contains(".cpython-",Ignore) && ext==".pyc",
                    ".pytest_cache"=>relative is "cachedir.tag" or @"v\cache\nodeids" or @"v\cache\lastfailed",
                    "target"=>relative is ".rustc_info.json" or "cachedir.tag" || ext is ".rlib" or ".class" or ".jar" or ".war",
                    "build" or "dist"=>relative=="cmakecache.txt" || ext is ".js" or ".mjs" or ".cjs" or ".css" or ".html" or
                        ".dll" or ".exe" or ".class" or ".jar" or ".whl" or ".gz" or ".obj" or ".pyd" or ".pyc" or ".apk",
                    ".next"=>relative is "build_id" or "build-manifest.json" or "routes-manifest.json" or "trace" ||
                        relative.StartsWith(@"cache\webpack\",Ignore),
                    ".nuxt"=>relative is "tsconfig.json" or "nuxt.json" or "nuxt.d.ts",
                    ".turbo"=>relative.StartsWith(@"cache\",Ignore) || ext==".log",
                    ".parcel-cache"=>relative is "data.mdb" or "lock.mdb" || ext==".mdb",
                    "bin"=>ext is ".dll" or ".pdb" or ".exe",
                    "obj"=>relative is "project.assets.json" or "project.nuget.cache" || ext is ".dll" or ".pdb" or ".cache",
                    ".gradle"=>ext is ".bin" or ".lock" || relative=="file-system.probe",
                    "*.log"=>true,
                    _=>false
                };
            }
            if (!signature || kind is "venv" or ".venv" && !executable) return Unsupported;
            bytes=total;
            return null;
        }
    }

    private static bool UnityFolders(string project,Exclusions? excluded) => new[]{"Assets","ProjectSettings","Packages"}
        .Select(name=>Path.Combine(project,name)).All(path=>!ExcludedPath(path,excluded) && ExtendedRules.Folder(path));

    // Never let a recognizable database justify arbitrary adjacent source, assets or backups.
    private static bool UnityGenerated(string relative,bool directory)
    {
        string[] parts=relative.ToLowerInvariant().Split('\\');
        if (parts.Length==1 && !directory) return parts[0] is "artifactdb" or "sourceassetdb" or
            "artifactdb-lock" or "sourceassetdb-lock" or "libraryformatversion.txt" or "assetimportstate" or
            "buildplayersettings.asset" or "editoronlyscriptingassemblies.json" or "lastscenemanagersetup.txt" or
            "playerdatacache.asset" or "buildsettings.asset";
        if (parts[0]=="artifacts")
            return directory ? parts.Length==1 || parts.Length==2 && parts[1].Length==2 && parts[1].All(char.IsAsciiHexDigit)
                : parts.Length==3 && parts[2].Length==32 && parts[2].All(char.IsAsciiHexDigit);
        if (parts[0] is not ("scriptassemblies" or "shadercache" or "statecache" or "burstcache" or
            "buildcache" or "il2cppbuildcache" or "beecache")) return false;
        return directory || Path.GetExtension(parts[^1]) is ".dll" or ".pdb" or ".cache" or ".bin" or
            ".dat" or ".shadercache" or ".hash" or ".obj" or ".res" or ".info";
    }
}
