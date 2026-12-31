using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LocalSweep;

internal static partial class ExtendedRules
{
    private static bool ExtraName(FileInfo file,Rule rule)=>rule.Id switch
    {
        "extra.electron"=>file.Name.Equals("installer.exe",Ignore),
        "extra.conda"=>Regex.IsMatch(file.Name,@"^[a-zA-Z0-9_.-]+-[a-zA-Z0-9_.]+-[a-zA-Z0-9_.]+(\.conda|\.tar\.bz2)$",
            RegexOptions.NonBacktracking),
        _=>true
    };

    private static string? ExtraBlock(Candidate item,Func<bool,AppInventory> installed,bool recheck,
        ref AppEntry? registration)
    {
        string root=item.Rule.Root;
        switch (item.Rule.Id)
        {
            case "extra.electron":
                // installer.exe is the differential updater's base. A pending or
                // unrecognized sibling may still belong to an unfinished update.
                if (!Folder(root)) return Unknown;
                foreach (var sibling in Directory.EnumerateFileSystemEntries(root))
                    if (!sibling.Equals(item.Path,Ignore))
                        return "有待處理的更新或其他內容，請先由原程式完成更新。";
                if (InstallerEvidence.Block(item) is { } reason) return reason;
                var info=FileVersionInfo.GetVersionInfo(item.Path);
                string owner=Path.GetFileName(root)[..^8];
                if (!string.Equals(info.ProductName?.Trim(),owner,Ignore) ||
                    info.ProductVersion?.Trim() is not {Length:>0 and <=128} version ||
                    !Regex.IsMatch(version,@"\A[0-9]+(?:\.[0-9]+){1,3}(?:-[0-9A-Za-z.-]+)?(?:\+[0-9A-Za-z.-]+)?\z",
                        RegexOptions.NonBacktracking)) return Unknown;
                var inventory=installed(recheck);
                if (inventory.Errors!=0 || inventory.Items.Where(app=>app.Name.Trim().Equals(owner,Ignore))
                        .Take(2).ToArray() is not [var current] ||
                    string.IsNullOrWhiteSpace(current.Key) || current.Version.Trim()!=version ||
                    recheck && current!=registration)
                    return "無法核對唯一且同版本的已安裝程式，已保留更新檔。";
                if (!recheck) registration=current;
                break;
            case "extra.conda":
                if (!Folder(root) || !ExtraName(new(item.Path),item.Rule) || !Folder(Path.Combine(root,"cache")) ||
                    FileIdentity.Inspect(Path.Combine(root,"urls.txt")) is not {Size:>0}) return Unknown;
                if (Directory.EnumerateFileSystemEntries(root,"*lock*").Any())
                    return "Conda 可能正在更新套件，請稍後重新掃描。";
                break;
        }
        return null;
    }

    private static IEnumerable<ExtendedTarget> AdditionalTargets(RuleRoots roots,ExtendedOptions options,
        bool system,CancellationToken token)
    {
        string L(string name)=>Path.Combine(roots.Local,name);
        string P(string name)=>Path.Combine(roots.Profile,name);
        if (options.Packages)
        {
            foreach (var (path,tool) in new[]
            {
                (L(@"pip\Cache\selfcheck"),"Python pip"),(L(@"pip\Cache\http"),"Python pip"),
                (L(@"mise\cache"),"mise"),(L(@"NuGet\plugins-cache"),"NuGet 外掛"),
                (P(@"go\pkg\mod\cache\download"),"Go 模組"),
                (Path.Combine(roots.Roaming,@"terraform.d\plugin-cache"),"Terraform"),
                (L(@"uv\cache"),"uv"),(L(@"npm-cache\_cacache"),"Node npm"),
                (L(@"npm-cache\_npx"),"Node npx"),(L(@"pnpm\store"),"Node pnpm"),
                (L(@"Yarn\Cache"),"Node Yarn"),(P(RuleCatalog.BunCache),"Bun"),
                (P(@".cargo\registry\cache"),"Rust Cargo"),(P(@".cargo\registry\index"),"Rust Cargo"),
                (P(@".conda\pkgs\cache"),"Conda"),(P(@"anaconda3\pkgs\cache"),"Conda"),
                (P(@"miniconda3\pkgs\cache"),"Conda")
            })
                if (!options.Overlaps(path) && Folder(path))
                    yield return Inventory(path,tool,PackageNote(tool),token);
            string gh=Path.Combine(roots.Roaming,"GitHub CLI");
            if(!options.Overlaps(gh) && Folder(gh))
                yield return Inventory(gh,"GitHub CLI","只盤點第一層超過 7 天的 JSON 大小。設定與權杖保留。",token,oldJson:true);
            foreach(var item in GoCache(roots,options,token)) yield return item;
        }
        if (options.AI)
        {
            foreach(var item in AiReleases(roots,options,token)) yield return item;
            foreach (var (path,tool) in new[]{(P(@".ollama\models"),"Ollama"),(P(@".lmstudio\models"),"LM Studio"),
                (P(@".cache\huggingface\hub"),"Hugging Face")})
                if (LocalFolder(path,true)) yield return Inventory(path,tool,tool+" 的模型或資料集可能是唯一副本。請在原工具管理。",token);
        }
        if (options.VirtualDisks)
        {
            foreach (var path in new[]{L(@"Docker\wsl\disk\docker_data.vhdx"),L(@"Docker\wsl\data\ext4.vhdx"),
                L(@"Docker\vm-data\DockerDesktop.vhdx"),Path.Combine(roots.ProgramData,@"DockerDesktop\vm-data\DockerDesktop.vhdx")})
                if (Disk(path,"Docker Desktop","請先備份，再到 Docker Desktop 查看容器、映像與磁碟區。") is {} row)
                    yield return row;
            foreach (var (path,leaf) in new[]{(L("Packages"),@"LocalState\ext4.vhdx"),(L("wsl"),"ext4.vhdx")})
            {
                if (!Folder(path)) continue;
                foreach (var dir in Children(new(path),token).OfType<DirectoryInfo>())
                    if (Disk(Path.Combine(dir.FullName,leaf),"WSL","請先備份發行版，從 Linux 內檢查用量。") is {} row)
                        yield return row;
            }
        }
        if (system && options.Nvidia)
            foreach (var task in NvidiaTasks(roots,token)) yield return task;
    }

    private static ExtendedTarget? Disk(string path,string owner,string next)
    {
        try
        {
            if (!Folder(Path.GetDirectoryName(path)!) || ProtectedPaths.NoRead(path) ||
                !File.Exists(path) || FileIdentity.Inspect(path) is not {} file) return null;
            return new(path,owner,"虛擬磁碟檔案大小，與可釋放空間不同。",false,()=>false,next+" 請勿直接移動或刪除虛擬磁碟。")
                {InventoryBytes=file.Size,Cost="僅查看"};
        }
        catch(Exception e) when(ReadFailure(e)){return null;}
    }

    private static IEnumerable<ExtendedTarget> NvidiaTasks(RuleRoots roots,CancellationToken token,
        SystemCleanupTarget? original=null)
    {
        string framework=Path.Combine(roots.ProgramData,@"NVIDIA Corporation\NVIDIA app\UpdateFramework");
        string root=Path.Combine(framework,"ota-artifacts");
        if(original!=null && (original.Root!=root || original.Rule!="extra.ota" ||
            !Scanner.Within(original.Path,root))) yield break;
        DirectoryInfo[] List(string path)
        {
            if (!Folder(path)) return [];
            try
            {
                var dirs=new DirectoryInfo(path).EnumerateDirectories().Take(65).ToArray();
                return dirs.Length<=64 && dirs.All(dir=>(dir.Attributes&FileInventory.Skip)==0) ? dirs : [];
            }
            catch(Exception e) when(ReadFailure(e)){return [];}
        }
        var idle=new Lazy<bool>(()=>ProjectRules.UpdateIdle(root));
        foreach (var component in List(root).Where(c=>original==null || Scanner.Within(original.Path,c.FullName)))
        foreach (var container in new[]{component.FullName,Path.Combine(component.FullName,"post-processing")}
            .Where(c=>original==null || c==Path.GetDirectoryName(original.Path)))
        foreach (var dir in List(container))
        {
            token.ThrowIfCancellationRequested();
            if (original!=null && original.Path!=dir.FullName || dir.Name.Length!=32 ||
                !dir.Name.All(char.IsAsciiHexDigit) || !Folder(dir.FullName)) continue;
            string status=Path.Combine(framework,"status",component.Name);
            var target=FileIdentity.Read(dir.FullName,directory:true);
            var parent=FileIdentity.Read(container,directory:true);
            var rule=new Rule(root,"NVIDIA OTA",""){Id="extra.ota"};
            string? Block(CancellationToken stop,bool recheck)
            {
                try
                {
                    if (parent==null || target==null) return Unknown;
                    if (original==null && !Administrator()) return Elevated;
                    if (!Folder(dir.FullName) ||
                        FileIdentity.Read(container,directory:true)!=parent ||
                        FileIdentity.Read(dir.FullName,directory:true)!=target ||
                        !Folder(status) || !Unpinned(status,dir.Name))
                        return "工作在佇列中、已釘選，或無法核對兩份更新佇列。";
                    if (!(recheck ? ProjectRules.UpdateIdle(root) : idle.Value))
                        return "請關閉 NVIDIA App，確認更新已經結束。";
                    if (!dir.EnumerateFileSystemInfos().Any() || !InactiveReport(dir.FullName,rule,stop)) return Unknown;
                    return null;
                }
                catch(Exception e) when(ReadFailure(e) || e is JsonException or InvalidOperationException){return Unknown;}
            }
            string? hold=Block(token,false);
            SystemCleanupTarget? systemItem=null;
            if(hold==Elevated && parent is {} parentId && target is {} identity)
            {
                try
                {
                    if(!InactiveReport(dir.FullName,rule,token)) hold=Unknown;
                    else systemItem=ScopeProof.DescribeSystemFolder(dir.FullName,root,parentId,identity,token);
                }
                catch(Exception e) when(ReadFailure(e)){hold=Unknown;}
            }
            yield return new(dir.FullName,SystemCategory,"NVIDIA OTA 舊更新工作。回收後可能須下載整份套件。",true,
                ()=>hold==null && Block(default,true)==null,hold){Cost="須下載",SystemItem=systemItem};
        }
    }

    internal static bool Unpinned(string status,string task)
    {
        foreach(string queue in new[]{"download.json","postprocessing.json"})
        {
            if(FileIdentity.Inspect(Path.Combine(status,queue)) is not {Size:>0 and <=1048576} file) return false;
            using var stream=FileIdentity.OpenIndexed(file);
            using var doc=JsonDocument.Parse(stream);
            FileIdentity.VerifyIndexed(stream,file);
            if (doc.RootElement.ValueKind!=JsonValueKind.Array) return false;
            foreach(var row in doc.RootElement.EnumerateArray())
            {
                if (row.ValueKind!=JsonValueKind.Object || row.EnumerateObject().Count(p=>p.Name.Equals("taskId",Ignore))!=1 ||
                    !row.TryGetProperty("taskId",out var value) || value.GetString() is not {Length:32} id ||
                    !id.All(char.IsAsciiHexDigit) || id.Equals(task,Ignore)) return false;
            }
        }
        return true;
    }

    // Metadata only. A skipped item makes the observed total a lower bound.
    private static ExtendedTarget Inventory(string path,string owner,string reason,CancellationToken token,bool oldJson=false)
    {
        long size=0;
        bool partial=false;
        int count=0;
        var stack=new Stack<string>();
        stack.Push(path);
        try
        {
            while(stack.TryPop(out var folder))
            {
                token.ThrowIfCancellationRequested();
                if(!LocalFolder(folder,true)){partial=true;continue;}
                foreach(var item in new DirectoryInfo(folder).EnumerateFileSystemInfos())
                {
                    token.ThrowIfCancellationRequested();
                    if (++count>250000){partial=true;stack.Clear();break;}
                    if (oldJson && (item is not FileInfo || !item.Extension.Equals(".json",Ignore) ||
                        !Scanner.Old(item.CreationTimeUtc,item.LastWriteTimeUtc,DateTime.UtcNow))) continue;
                    if ((item.Attributes&FileInventory.Skip)!=0 || ProtectedPaths.NoRead(item.FullName) ||
                        (!ProtectedPaths.InventoryOnly(path) && ProtectedPaths.Contains(item.FullName,new(path,"",""))))
                        partial=true;
                    else if(item is DirectoryInfo) stack.Push(item.FullName);
                    else if(FileIdentity.Inspect(item.FullName) is {} file) size=checked(size+file.Size);
                    else partial=true;
                }
            }
        }
        catch(Exception e) when(ReadFailure(e) || e is OverflowException){partial=true;}
        string note=partial ? "部分項目未能核對，僅列已讀取的容量下限。" : "只統計檔案大小，不代表可釋放空間。";
        return new(path,owner,note,true,()=>false,reason){Cost="僅查看",InventoryBytes=partial && size==0 ? null : size};
    }
}
