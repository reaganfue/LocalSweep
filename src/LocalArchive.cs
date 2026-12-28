using System.IO;
using System.Text.Json;

namespace LocalSweep;

internal sealed record Preferences(bool SaveHistory,bool CheckUpdates,string[] Projects,string[] Exclusions)
{
    internal static Preferences Default => new(false,false,[],[]);
    // Pre-1.0.1 preferences stored no flag. A non-empty saved list was always a snapshot.
    public bool? ExclusionSnapshot { get; init; }
    internal bool HasSnapshot=>ExclusionSnapshot ?? Exclusions.Length>0;
}
internal sealed record ExclusionChanges(bool Saved,int Count,string[] Added,string[] Removed,bool Unavailable)
{
    internal bool Dirty=>Added.Length!=0 || Removed.Length!=0;
    internal string Description=>
        (Unavailable ? "無法讀取快照" : Saved ? $"已存快照 {Count:N0} 條" : "僅留在記憶體")+
        (Dirty ? $"　未儲存 · 新增 {Added.Length:N0} 條、移除 {Removed.Length:N0} 條" :
            Saved ? "　與目前清單一致" : "　尚未儲存快照");
    internal string Details=>string.Join(Environment.NewLine,
        Added.Select(p=>"新增　"+p).Concat(Removed.Select(p=>"移除　"+p)));
}
internal sealed record EventItem(string Path,long Bytes,string Status,string Note);
internal sealed record OperationEvent(DateTime Time,string Operation,string Root,EventItem[] Items)
{
    public long? MovedBytes {get;init;}
    public DriveReading? Space {get;init;}
    public string Caption=>$"{Time.ToLocalTime():yyyy/MM/dd HH:mm:ss}  {Operation} · {Items.Length:N0} 項";
    internal static OperationEvent From(ExecutionReport report) => new(report.Finished,
        report.Restoring ? "復原" : "回收",report.Root,report.Rows.Select(r=>
            new EventItem(r.Path,r.Item.File.Size,r.Status,r.Note)).ToArray())
        {MovedBytes=report.Amount,Space=report.Space};
    internal string Summary=>MovedBytes is long amount
        ? (Operation=="復原" ? "已復原" : "已移至資源回收筒")+"　"+Units.Format(amount)+"\n"+
          (Space?.Summary ?? "可用空間變化未知")+"\n"
        : Operation is "回收" or "復原" ? "舊紀錄未提供實測容量。\n" : "";
}

// Immutable snapshots. Never overwrite an existing file or use saved paths as execution tickets.
internal sealed class LocalArchive(string? directory=null)
{
    internal string Root { get; }=directory ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"LocalSweep","Archive");
    internal Preferences Options { get; private set; }=Preferences.Default;
    internal string? Warning { get; private set; }
    internal ExclusionChanges Compare(string[] current)
    {
        var saved=Options.Exclusions;
        return new(Options.HasSnapshot,saved.Length,
            current.Except(saved,StringComparer.OrdinalIgnoreCase).ToArray(),
            saved.Except(current,StringComparer.OrdinalIgnoreCase).ToArray(),Warning!=null);
    }
    private readonly List<OperationEvent> session=[];
    private const int Limit=16*1024*1024;
    private static readonly JsonSerializerOptions Format=new(){WriteIndented=true};

    private static string VerifiedFolder(string path,bool create)
    {
        string full=Path.GetFullPath(path);
        if (full!=path || !Path.IsPathFullyQualified(path) || path[1]!=':' ||
            new DriveInfo(path[..3]).DriveType!=DriveType.Fixed) throw new IOException("請使用本機固定磁碟的完整路徑。");
        for(DirectoryInfo? d=new(full);d!=null;d=d.Parent)
        {
            try { if ((File.GetAttributes(d.FullName)&FileAttributes.ReparsePoint)!=0)
                    throw new IOException("不支援連結路徑。"); }
            catch (Exception e) when (e is DirectoryNotFoundException or FileNotFoundException) { }
        }
        if (create) Directory.CreateDirectory(full);
        return Scanner.LocalDirectory(full);
    }

    internal static void Export(string path,object value)
    {
        if (Path.GetFullPath(path)!=path || !path.EndsWith(".json",StringComparison.OrdinalIgnoreCase) ||
            path.AsSpan(3).Contains(':')) throw new IOException("請另存新的本機 JSON 檔案。");
        VerifiedFolder(Path.GetDirectoryName(path)!,false);
        var bytes=JsonSerializer.SerializeToUtf8Bytes(value,Format);
        using var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        output.Write(bytes);
        output.Flush(true);
    }

    private string Save(object value,string prefix)
    {
        if (JsonSerializer.SerializeToUtf8Bytes(value,Format).Length>Limit)
            throw new IOException("單筆紀錄超過 16 MiB，請改用匯出。");
        var file=Path.Combine(VerifiedFolder(Root,true),$"{prefix}-{DateTime.UtcNow.Ticks:D19}-{Guid.NewGuid():N}.json");
        Export(file,value);
        return file;
    }

    private static T Read<T>(string path) where T:class
    {
        var info=FileIdentity.Inspect(path);
        if(info==null || info.Size is <=0 or >Limit) throw new IOException("紀錄大小或檔案身分無法確認。");
        using var stream=FileIdentity.OpenIndexed(info);
        var parsed=JsonSerializer.Deserialize<T>(stream) ?? throw new InvalidDataException("空白紀錄。");
        FileIdentity.VerifyIndexed(stream,info);
        return parsed;
    }
    private IEnumerable<string> Paths(string prefix)
    {
        // Directory.Exists also returns false on a refused lookup or a name collision.
        var parts=new Stack<DirectoryInfo>();
        for(DirectoryInfo? dir=new(Root);dir!=null;dir=dir.Parent) parts.Push(dir);
        foreach(var part in parts)
        {
            FileAttributes attrs;
            try { attrs=File.GetAttributes(part.FullName); }
            catch (FileNotFoundException) when(part.Parent!=null) { return []; }
            catch (DirectoryNotFoundException) when(part.Parent!=null) { return []; }
            if((attrs & (FileAttributes.Directory|FileAttributes.ReparsePoint))!=FileAttributes.Directory)
                throw new IOException("偏好資料夾不是可用的本機目錄。");
        }
        return Directory.EnumerateFiles(VerifiedFolder(Root,false),prefix+"-*.json").OrderDescending(StringComparer.Ordinal);
    }
    private static void Validate(Preferences prefs)
    {
        if (prefs.ExclusionSnapshot==false && prefs.Exclusions is {Length:>0})
            throw new InvalidDataException("排除清單與快照設定不符。");
        foreach(var list in new[]{prefs.Exclusions,prefs.Projects})
        {
            var seen=new Exclusions();
            if(list==null || list.Length>4096 || list.Any(p=>string.IsNullOrEmpty(p)||seen.Add(p)!=null) ||
                !list.Order(StringComparer.OrdinalIgnoreCase).SequenceEqual(seen.Entries,StringComparer.OrdinalIgnoreCase))
                throw new InvalidDataException("路徑無效、重複或清單過長。");
        }
    }
    internal void Load()
    {
        Options=Preferences.Default;
        Warning=null;
        try
        {
            if(Paths("preferences").FirstOrDefault() is {} path)
            {
                var prefs=Read<Preferences>(path);
                Validate(prefs);
                Options=prefs;
            }
        }
        catch(Exception) { Warning="無法載入儲存的排除與偏好。已停用設定載入，請先重新核對排除清單並儲存。"; }
    }
    internal void Configure(Preferences prefs)
    {
        Validate(prefs);
        var path=Save(prefs,"preferences");
        var saved=Read<Preferences>(path);
        Validate(saved);
        if (JsonSerializer.Serialize(saved)!=JsonSerializer.Serialize(prefs) || Paths("preferences").First()!=path)
            throw new IOException("無法確認設定是否已更新，請重新開啟並檢查。");
        Options=saved;
        Warning=null;
    }
    internal void Record(OperationEvent item)
    {
        if(Options.SaveHistory)
        {
            try { Save(item,"operation"); return; }
            catch { session.Add(item);throw; }
        }
        session.Add(item);
    }
    internal OperationEvent[] History()
    {
        var items=new List<OperationEvent>(session);
        foreach(var file in Paths("operation"))
        {
            try
            {
                var e=Read<OperationEvent>(file);
                if(e.Items==null || e.Items.Any(i=>i==null)) throw new InvalidDataException();
                items.Add(e);
            }
            catch { items.Add(new(DateTime.MinValue,"無法讀取，請檢查紀錄",file,[])); }
        }
        return items.OrderByDescending(e=>e.Time).ToArray();
    }
}
