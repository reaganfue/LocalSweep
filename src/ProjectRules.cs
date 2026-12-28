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
        ".next",".nuxt",".turbo",".parcel-cache","bin","obj",".gradle"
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

    private static bool ProjectMarker(FileInfo file) =>
        (file.Attributes&FileInventory.Skip)==0 && (file.Name.ToLowerInvariant() is "package.json" or
            "composer.json" or "cargo.toml" or "go.mod" or "pom.xml" or "build.gradle" or "build.gradle.kts" or
            "requirements.txt" or "pyproject.toml" or "setup.py" or "cmakelists.txt" ||
            file.Extension.ToLowerInvariant() is ".csproj" or ".fsproj" or ".vbproj" or ".sln");

    internal static IEnumerable<ExtendedTarget> Scan(string root,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var roots=RuleRoots.Current;
        root=Path.TrimEndingDirectorySeparator(root);
        if (!SafeProject(root,roots) || FileIdentity.Read(root,directory:true) is not { } rootId)
            throw new IOException("請選擇本機固定磁碟上的專案或專案集合，不支援磁碟根目錄、連結或受保護位置。");
        var pending=new Stack<(string Path,int Depth)>();
        pending.Push((root,0));
        var processes=new Lazy<string[]?>(ProcessPaths);
        while (pending.TryPop(out var next))
        {
            token.ThrowIfCancellationRequested();
            if (!SafeProject(next.Path,roots)) continue;
            var candidates=new List<FileSystemInfo>();
            bool project=false;
            try
            {
                foreach (var item in new DirectoryInfo(next.Path).EnumerateFileSystemInfos())
                {
                    token.ThrowIfCancellationRequested();
                    if ((item.Attributes&FileInventory.Skip)!=0) continue;
                    if (item is FileInfo file)
                    {
                        if (ProjectMarker(file)) project=true;
                        if (file.Extension.Equals(".log",Ignore)) candidates.Add(file);
                    }
                    else if (Artifacts.Contains(item.Name)) candidates.Add(item);
                    else if (next.Depth<4 && !Omit.Contains(item.Name)) pending.Push((item.FullName,next.Depth+1));
                }
            }
            catch (Exception e) when (ExtendedRules.ReadFailure(e)) { continue; }
            if (!project || FileIdentity.Read(next.Path,directory:true) is not { } projectId) continue;
            foreach (var item in candidates)
            {
                token.ThrowIfCancellationRequested();
                var path=item.FullName;
                var directory=item is DirectoryInfo;
                if (FileIdentity.Read(path,directory:directory) is not { } id) continue;
                var target=new Artifact(root,rootId,next.Path,projectId,path,id,directory);
                var hold=target.Block(processes,token);
                yield return new(path,"開發專案",directory
                    ? "將整個產物資料夾一併回收。請確認沒有手動修改，之後可能需要網路重新安裝相依套件或建置。"
                    : "專案直屬記錄檔，疑難排解時可能仍需要。",directory,
                    ()=>hold==null && target.Block(new(ProcessPaths),CancellationToken.None)==null,hold);
            }
        }
    }

    private sealed record Artifact(string Root,FileIdentity RootId,string Project,FileIdentity ProjectId,
        string Target,FileIdentity TargetId,bool Directory)
    {
        internal string? Block(Lazy<string[]?> processes,CancellationToken token)
        {
            try
            {
                if (!SafeProject(Project,RuleRoots.Current) || !Scanner.Within(Project,Root) ||
                    !Project.Equals(Path.GetDirectoryName(Target),Ignore) || FileIdentity.Read(Root,directory:true)!=RootId ||
                    FileIdentity.Read(Project,directory:true)!=ProjectId || FileIdentity.Read(Target,directory:Directory)!=TargetId)
                    return Unknown;
                var markers=new DirectoryInfo(Project).EnumerateFiles().Where(ProjectMarker)
                    .Where(f=>FileIdentity.Inspect(f.FullName)!=null).Select(f=>f.Name)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                if (markers.Count==0 || !Kind(markers)) return Unsupported;
                if (processes.Value is not { Length:>0 } snapshot) return Unknown;
                if (NamesPath(snapshot,Target)) return "其他程序正在使用這個路徑，請關閉後重新掃描。";
                if (!Untracked(Project,Target)) return "受版本控制或無法核對追蹤狀態，已保留。";
                return InspectTree(token);
            }
            catch (Exception e) when (ExtendedRules.ReadFailure(e) || e is JsonException or InvalidOperationException)
            { return Unknown; }
        }

        private static string ReadMarker(string path)
        {
            if (FileIdentity.Inspect(path) is not {Size:>0 and <=1048576} file) throw new InvalidDataException();
            using var stream=FileIdentity.OpenIndexed(file);
            using var reader=new StreamReader(stream);
            string value=reader.ReadToEnd();
            FileIdentity.VerifyIndexed(stream,file);
            return value;
        }

        private static bool Package(string path,bool build=false)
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

        private string? InspectTree(CancellationToken token)
        {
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
                if (++count>250000 || (item.Attributes&(FileInventory.Skip|FileAttributes.ReadOnly))!=0 ||
                    item.Name.EndsWith('.') || item.Name.EndsWith(' ') || ExtendedRules.Personal(item) ||
                    ProtectedPaths.Contains(path,guard) ||
                    item.Name.Equals(".idea",Ignore) || !Free(path,item is DirectoryInfo)) return Unknown;
                if (item is DirectoryInfo dir)
                {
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
                if (FileIdentity.Read(path)==null) return Unknown;
                string relative=Path.GetRelativePath(Target,path).ToLowerInvariant();
                string ext=item.Extension.ToLowerInvariant();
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
            return signature && (kind is not ("venv" or ".venv") || executable) ? null : Unsupported;
        }
    }
}
