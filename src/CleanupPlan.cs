namespace LocalSweep;

public sealed record PlanCategory(string Name, int Count, long Bytes, int TotalCount, long TotalBytes)
{
    public long SkippedBytes => TotalBytes-Bytes;
    public int SkippedCount => TotalCount-Count;
    public double Share => TotalBytes==0 ? 0 : (double)Bytes/TotalBytes;
}

public sealed class PolicyResult
{
    public CleanupPolicy Policy { get; }
    public DateTime Cutoff { get; }
    public int Count { get; }
    public long Bytes { get; }
    public PlanCategory[] Categories { get; }
    public int WarningCount { get; }

    internal PolicyResult(CleanupPolicy policy, DateTime at, PlanItem[] rows, CancellationToken token)
    {
        Policy=policy;
        Cutoff=at.AddDays(-policy.Days);
        var groups=new Dictionary<string,(int count,long bytes,int total,long size)>();
        foreach (var row in rows)
        {
            token.ThrowIfCancellationRequested();
            var key=row.File.Rule.Category;
            groups.TryGetValue(key,out var group);
            group.total++;
            group.size=checked(group.size+row.File.Size);
            if (row.SkipReason(policy,Cutoff)==null)
            {
                group.count++;
                group.bytes+=row.File.Size;
                Count++;
                Bytes=checked(Bytes+row.File.Size);
                if (row.Impact==Impact.Preserve) WarningCount++;
            }
            groups[key]=group;
        }
        Categories=groups.Select(g=>new PlanCategory(g.Key,g.Value.count,g.Value.bytes,g.Value.total,g.Value.size))
            .OrderByDescending(c=>c.Bytes).ThenByDescending(c=>c.TotalBytes).ThenBy(c=>c.Name,StringComparer.Ordinal).ToArray();
    }
}

public sealed class CleanupPlan
{
    public PlanItem[] Rows { get; }
    public PolicyResult[] Options { get; }
    public long Total { get; }
    public DateTime AsOf { get; }
    public DateTime? CompletedAt { get; }
    public int BlockedCount { get; }

    internal CleanupPlan(ReviewSummary selection, Exclusions excluded, DateTime at, bool verified, CancellationToken token)
    {
        AsOf=at;
        CompletedAt=verified ? selection.CompletedAt : null;
        var paths=new Dictionary<string,int>(StringComparer.Ordinal);
        var items=new List<PlanItem>(selection.Entries.Length);
        foreach (var entry in selection.Entries)
        {
            token.ThrowIfCancellationRequested();
            var file=entry.Row.File;
            if (paths.TryAdd(file.Path,items.Count))
            {
                items.Add(CleanupPolicy.Classify(entry,excluded.Matches(file.Path)));
                continue;
            }
            int i=paths[file.Path];
            var prior=items[i];
            var other=CleanupPolicy.Classify(entry,excluded.Matches(file.Path));
            if (!ScanComparison.SameRule(prior.File.Rule,file.Rule) || !Revalidator.SameAttributes(prior.File,file)
                || prior.Impact!=other.Impact || prior.Explanation!=other.Explanation)
                items[i]=new(prior.File.Size>=file.Size ? prior.File : file,Impact.Blocked,
                    "同一路徑有衝突紀錄，僅列一次並以較大容量顯示。請重新掃描。");
        }
        Rows=items.ToArray();
        Total=Rows.Sum(r=>r.File.Size);
        BlockedCount=Rows.Count(r=>r.Impact==Impact.Blocked);
        Options=[
            new(CleanupPolicy.Conservative,at,Rows,token),
            new(CleanupPolicy.Standard,at,Rows,token),
            new(CleanupPolicy.Deep,at,Rows,token)
        ];
    }
}

public sealed partial class ReviewModel
{
    public CleanupPlan Estimate(DateTime utc) => new(CurrentReview,exclusions,utc,false,default);
}
