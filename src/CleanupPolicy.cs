using System.IO;

namespace LocalSweep;

public enum Impact { Blocked, Rebuildable, Confirm, Preserve }

public sealed record CleanupPolicy(string Name, int Days, Impact MaxImpact)
{
    public static readonly CleanupPolicy Conservative = new("保守清理",90,Impact.Rebuildable);
    public static readonly CleanupPolicy Standard = new("標準清理",30,Impact.Confirm);
    public static readonly CleanupPolicy Deep = new("深度清理",7,Impact.Preserve);

    internal static PlanItem Classify(ReviewEntry entry, bool excluded)
    {
        var file = entry.Row.File;
        PlanItem Block(string reason) => new(file,Impact.Blocked,reason);
        if (excluded) return Block("此路徑已排除。");
        if (!file.CanSelect) return Block(file.Hold ?? file.AccessText+"，禁止納入清理。");
        if (entry.State is not (FileState.Pending or FileState.Matched))
            return Block(entry.Status + "。"+ (entry.State==FileState.Changed ? entry.Explanation :
                entry.Observation?.Reason is {Length:>0} reason ? reason : entry.Explanation));
        if (file.Rule.Impact is not (Impact.Rebuildable or Impact.Confirm or Impact.Preserve))
            return Block("沒有可用的影響分類，請先確認規則。");
        if (file.Created<=DateTime.FromFileTimeUtc(0) || file.Modified<=DateTime.FromFileTimeUtc(0))
            return Block("缺少有效的建立或修改時間。");

        // Diagnostic files take precedence even in a cache that accepts all extensions.
        var ext = Path.GetExtension(file.Path);
        if (ext.Equals(".log",StringComparison.OrdinalIgnoreCase) || ext.Equals(".dmp",StringComparison.OrdinalIgnoreCase))
            return new(file,Impact.Preserve,"日誌或傾印檔可能有助於排查問題，建議保留。");
        return new(file,file.Rule.Impact,file.Rule.Reason);
    }
}

public sealed record PlanItem(Candidate File, Impact Impact, string Explanation)
{
    public string ImpactLabel => Impact switch
    {
        Impact.Rebuildable => "可重新產生",
        Impact.Confirm => "建議確認",
        Impact.Preserve => "建議保留",
        _ => "禁止納入"
    };

    // A null reason is the only way a row can contribute to a strategy's total.
    public string? SkipReason(CleanupPolicy policy, DateTime cutoff)
    {
        if (Impact==Impact.Blocked) return Explanation;
        if (Impact>policy.MaxImpact) return Impact==Impact.Preserve
            ? "此策略保留診斷資料。" : "保守策略只納入可重新產生的快取。";
        if (!File.CanSelect) return File.Hold ?? File.AccessText;
        int days=Math.Max(policy.Days,File.Rule.MinDays);
        if (!Scanner.Old(File.Created,File.Modified,cutoff.AddDays(policy.Days),days))
            return $"建立及最後修改時間須同時超過 {days} 天。";
        return null;
    }
}
