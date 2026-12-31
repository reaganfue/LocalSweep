using System.IO;

namespace LocalSweep;

internal sealed record ProjectGroup(string Path,TargetSpec[] Items,long? Bytes,int Eligible)
{
    internal int Held=>Items.Length-Eligible;
    internal string Amount=>Bytes is long n ? Units.Format(n) : "僅保留";
    internal string Label
    {
        get
        {
            var folder=new DirectoryInfo(Path);
            return folder.Parent is {Parent:not null} parent ? parent.Name+"\\"+folder.Name : folder.Name;
        }
    }
    public override string ToString()=>$"{Amount}　{Label}　可選 {Eligible:N0}　保留 {Held:N0}　{Path}";
}

internal sealed record ProjectInventory(ProjectGroup[] Groups,string Coverage)
{
    private static readonly StringComparer Ignore=StringComparer.OrdinalIgnoreCase;
    internal static ProjectInventory Read(string[] roots,ExtendedOptions options,CancellationToken token)
    {
        var excluded=options.Excluded ?? new Exclusions();
        var targets=new Dictionary<string,TargetSpec>(Ignore);
        var omissions=new Dictionary<string,int>();
        void Skip(string reason)=>omissions[reason]=omissions.GetValueOrDefault(reason)+1;
        var failed=new List<int>();
        int requested=0;
        token.ThrowIfCancellationRequested();
        foreach(string root in roots.Distinct(Ignore))
        {
            token.ThrowIfCancellationRequested();
            requested++;
            try
            {
                var found=ExtendedSearch.Find(1,root,false,false,token,options,skipped:Skip);
                foreach(var item in ExtendedSearch.Filter(found,excluded))
                {
                    token.ThrowIfCancellationRequested();
                    if(targets.TryAdd(item.Path,item)) continue;
                    var prior=targets[item.Path];
                    if(prior.Hold!=item.Hold || prior.Directory!=item.Directory || prior.InventoryBytes!=item.InventoryBytes)
                        targets[item.Path]=prior with {Hold="重疊位置的結果不一致，已保留。請重新掃描。",
                            InventoryBytes=null,StillValid=()=>false};
                }
            }
            catch(Exception ex) when(ExtendedRules.ReadFailure(ex))
            {
                failed.Add(requested);
            }
        }
        token.ThrowIfCancellationRequested();
        if(requested>0 && failed.Count==requested)
            throw new IOException("無法讀取指定位置。請確認專案路徑、權限及保護設定，選擇本機固定磁碟上的專案資料夾。");

        if(failed.Count!=0)
        {
            string numbers=string.Join("、",failed.Take(3).Select(n=>"#"+n))+(failed.Count>3 ? " 等" : "");
            omissions[$"位置 {numbers} 無法讀取或不受支援"]=failed.Count;
        }

        // Nested project roots may extend the four-level search. Deduplicate
        // the actual targets before grouping, never the parent subtrees.
        var groups=targets.Values.GroupBy(t=>Path.GetDirectoryName(t.Path)!,Ignore).Select(folder=>
        {
            token.ThrowIfCancellationRequested();
            var items=folder.OrderByDescending(t=>t.InventoryBytes).ThenBy(t=>t.Path,Ignore).ToArray();
            var eligible=items.Where(t=>t.Hold==null).ToArray();
            long? bytes=eligible.Length==0 || eligible.Any(t=>t.InventoryBytes==null)
                ? null : eligible.Sum(t=>t.InventoryBytes);
            return new ProjectGroup(folder.Key,items,bytes,eligible.Length);
        }).OrderByDescending(g=>g.Bytes).ThenBy(g=>g.Path,Ignore).ToArray();
        token.ThrowIfCancellationRequested();
        string coverage=requested==0 ? "未涵蓋任何位置，請指定專案資料夾。" :
            omissions.Count==0 ? "" : "未涵蓋（略過次數）　"+
                string.Join("、",omissions.OrderBy(p=>p.Key,StringComparer.Ordinal).Select(p=>$"{p.Key} {p.Value:N0}"))+"。";
        return new(groups,coverage);
    }

    internal object[] Report()=>Groups.SelectMany(g=>g.Items.Select(item=>(object)new
    {
        item.Path,item.Category,item.Reason,item.Directory,item.Hold,Project=g.Path,
        SizeBytes=item.InventoryBytes,ProjectBytes=g.Bytes,EligibleCount=g.Eligible,HeldCount=g.Held
    })).ToArray();
}
