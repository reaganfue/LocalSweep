using System.IO;

namespace LocalSweep;

internal enum SpaceKind { Disk, Model, Download, AppData, Other }

// A source is a view of a single scan. It cannot create review targets or perform shell actions.
internal sealed class OverviewSource(SpaceKind kind,string name,string advice,List<IndexedFile> files,long bytes,long total)
{
    internal SpaceKind Kind { get; }=kind;
    public string Name { get; }=name;
    public string Advice { get; }=advice;
    public long Bytes { get; }=bytes;
    public int Count=>files.Count;
    public double Ratio=>total==0 ? 0 : 100d*Bytes/total;
    public string Share=>total==0 ? "—" : Ratio is >0 and <0.1 ? "<0.1%" : $"{Ratio:0.#}%";
    public string Summary=>$"{Count:N0} 個檔案　{Units.Format(Bytes)}　{Share}";
    public bool CanInspect=>Kind is not (SpaceKind.Disk or SpaceKind.Model);
    public string ActionText=>CanInspect ? "查看明細" : "僅供盤點";

    internal IndexedFile[] Details(Exclusions excluded,CancellationToken token)
    {
        if(!CanInspect) return [];
        var visible=new List<IndexedFile>();
        foreach(var file in files)
        {
            token.ThrowIfCancellationRequested();
            if(!excluded.Matches(file.Path) &&
                !ProtectedPaths.Contains(file.Path,new Rule(Path.GetPathRoot(file.Path)!,"","")))
                visible.Add(file);
        }
        var rows=visible.OrderByDescending(file=>file.Size).ThenBy(file=>file.Path,StringComparer.OrdinalIgnoreCase).ToArray();
        token.ThrowIfCancellationRequested();
        return rows;
    }
}

internal sealed record SpaceOverview(OverviewSource[] Sources,string Notice)
{
    // FileInventory already rejects links and only emits each indexed file once.
    // Classify once, before any display filtering. Never add folder totals back to file lengths.
    internal static SpaceOverview Create(IEnumerable<IndexedFile> files,RuleRoots roots,DateTime now,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string? downloads;
        try { downloads=roots.DownloadsPath(); }
        catch(Exception error) when(FileInventory.ReadFailure(error) || error is System.Security.SecurityException)
        { downloads=null; }
        static bool Known(string? path,bool allowRoot=false)=>path is { Length:>=3 } &&
            (allowRoot || path.Length>3) && char.IsAsciiLetter(path[0]) && path[1]==':' && Path.IsPathFullyQualified(path);
        if(!Known(downloads,allowRoot:true)) downloads=null;
        string? app=Known(roots.Profile) ? Path.Combine(roots.Profile,"AppData") : null;
        var notes=new List<string>();
        if(downloads==null) notes.Add("無法辨識下載位置，未分類舊下載。");
        if(app==null || !Known(roots.Local) || !Known(roots.Roaming)) notes.Add("部分應用程式資料位置不明。");
        var groups=new Dictionary<SpaceKind,List<IndexedFile>>();
        var sizes=new Dictionary<SpaceKind,long>();
        bool docker=false,wsl=false;
        long total=0;
        SpaceKind Classify(IndexedFile file)
        {
            string path=file.Path;
            if(ProtectedPaths.VirtualDisk(path))
            {
                if(Known(roots.Local) && Scanner.Within(path,roots.Local))
                {
                    string relative=Path.GetRelativePath(roots.Local,path);
                    if(relative.Equals(@"Docker\wsl\disk\docker_data.vhdx",StringComparison.OrdinalIgnoreCase) ||
                       relative.Equals(@"Docker\wsl\data\ext4.vhdx",StringComparison.OrdinalIgnoreCase) ||
                       relative.Equals(@"Docker\vm-data\DockerDesktop.vhdx",StringComparison.OrdinalIgnoreCase)) docker=true;
                    var parts=relative.Split('\\');
                    if((parts.Length==3 && parts[0].Equals("wsl",StringComparison.OrdinalIgnoreCase) ||
                        parts.Length==4 && parts[0].Equals("Packages",StringComparison.OrdinalIgnoreCase) &&
                        parts[2].Equals("LocalState",StringComparison.OrdinalIgnoreCase)) &&
                        parts[^1].Equals("ext4.vhdx",StringComparison.OrdinalIgnoreCase)) wsl=true;
                }
                if(Known(roots.ProgramData) && path.Equals(Path.Combine(roots.ProgramData,
                    @"DockerDesktop\vm-data\DockerDesktop.vhdx"),StringComparison.OrdinalIgnoreCase)) docker=true;
                return SpaceKind.Disk;
            }
            if(ProtectedPaths.ModelAsset(path)) return SpaceKind.Model;
            if(downloads!=null && Scanner.Within(path,downloads) && Scanner.Old(file.Created,file.Modified,now,90))
                return SpaceKind.Download;
            if(app!=null && Scanner.Within(path,app) || Known(roots.Local) && Scanner.Within(path,roots.Local) ||
                Known(roots.Roaming) && Scanner.Within(path,roots.Roaming)) return SpaceKind.AppData;
            return SpaceKind.Other;
        }
        foreach(var file in files)
        {
            token.ThrowIfCancellationRequested();
            var kind=Classify(file);
            if(!groups.TryGetValue(kind,out var members)) groups[kind]=members=[];
            members.Add(file);
            sizes[kind]=checked(sizes.GetValueOrDefault(kind)+file.Size);
            total=checked(total+file.Size);
        }
        string tools=(docker,wsl) switch { (true,true)=>"Docker、WSL",(true,false)=>"Docker",
            (false,true)=>"WSL",_=>"" };
        (string,string) Label(SpaceKind kind)=>kind switch
        {
            SpaceKind.Disk=>("虛擬磁碟"+(tools=="" ? "" : $"（含 {tools}）"),
                $"請先備份，再用{(tools=="" ? "原工具" : $" {tools} 等原工具")}管理。請勿直接移動磁碟檔。"),
            SpaceKind.Model=>("AI 模型","可能是唯一副本，請從原工具管理模型與資料集。"),
            SpaceKind.Download=>("超過 90 天的下載","建立和修改都已超過 90 天。請確認是否仍需保留。"),
            SpaceKind.AppData=>("應用程式資料 · AppData","可能含設定和個人資料。請從原程式管理快取。"),
            _=>("其他資料","查看檔案明細，或從空間分布圖找出占用較多的資料夾。")
        };
        var sources=groups.Select(pair=>
        {
            var (name,advice)=Label(pair.Key);
            return new OverviewSource(pair.Key,name,advice,pair.Value,sizes[pair.Key],total);
        }).OrderByDescending(x=>x.Bytes).ThenBy(x=>x.Kind).ToArray();
        return new(sources,string.Join(" ",notes));
    }
}
