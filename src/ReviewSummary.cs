using System.IO;

namespace LocalSweep;

public enum FileState { Pending, Matched, Changed, Missing, Skipped, Unknown }
public enum ReviewOrder { Largest, Smallest, Newest, Oldest }

public sealed record ReviewEntry(CandidateRow Row, FileState State)
{
    public Finding? Observation { get; init; }
    // Put the immediate parent before the line is truncated. Full paths remain searchable and selectable.
    public string Location
    {
        get
        {
            string parent = Row.Parent;
            string? previous = Path.GetDirectoryName(parent);
            if (previous == null || Path.GetDirectoryName(previous)==null) return parent;
            if (parent.Equals(Row.File.Rule.Root,StringComparison.OrdinalIgnoreCase))
                return Path.Combine("…",Path.GetFileName(parent));
            return Path.Combine("…",Path.GetFileName(previous),Path.GetFileName(parent));
        }
    }

    public string Status => State switch
    {
        FileState.Matched => "資料相符",
        FileState.Changed => "已變更",
        FileState.Missing => "已不存在",
        FileState.Skipped => "已略過",
        FileState.Unknown => "無法確認",
        _ => "尚未核對"
    };

    public string Explanation => State switch
    {
        FileState.Matched => "大小、建立與修改時間和掃描紀錄相符，仍符合規則。未比對檔案內容。",
        FileState.Changed => "檔案身分、大小、時間或類型已變更，請重新掃描。",
        FileState.Missing => "核對時找不到原檔案或所在資料夾。",
        FileState.Skipped => Observation?.Reason is {Length:>0} reason ? reason :
            "不符合原範圍或規則，或遇到連結、系統或離線項目。",
        FileState.Unknown => "無法取得檔案屬性，請確認磁碟與讀取權限後重試。",
        _ => "按「重新核對」檢查所有已勾選檔案。"
    };
}

public sealed record CategoryTotal(string? Category, int Count, long Bytes)
{
    public string Label => $"{Category ?? "全部分類"} · {Count:N0} 個 · {Units.Format(Bytes)}";
    public override string ToString() => Label;
}

public sealed class ReviewSummary
{
    public ReviewEntry[] Entries { get; }
    public CategoryTotal[] Categories { get; }
    public DateTime? CompletedAt { get; }
    public long Total { get; }
    public long? MatchedBytes { get; }
    public int MatchedCount { get; }
    public long? AttentionBytes => Total - MatchedBytes;

    internal ReviewSummary(ReviewEntry[] entries, DateTime? completedAt = null)
    {
        Entries = entries;
        CompletedAt = completedAt;
        Total = entries.Sum(e=>e.Row.File.Size);
        Categories = [
            new(null,entries.Length,Total),
            ..entries.GroupBy(e=>e.Row.File.Rule.Category)
                .Select(g=>new CategoryTotal(g.Key,g.Count(),g.Sum(e=>e.Row.File.Size)))
                .OrderByDescending(c=>c.Bytes).ThenBy(c=>c.Category,StringComparer.Ordinal)
        ];
        if (completedAt != null)
        {
            MatchedCount = entries.Count(e=>e.State==FileState.Matched);
            MatchedBytes = entries.Where(e=>e.State==FileState.Matched).Sum(e=>e.Row.File.Size);
        }
    }

    public ReviewEntry[] Filter(string query, string? category = null, FileState? state = null,
                                ReviewOrder order = ReviewOrder.Largest)
    {
        // Whitespace can distinguish otherwise identical names, including a final U+3000.
        var rows = Entries.Where(e=>
            (category == null || e.Row.File.Rule.Category == category)
            && (state == null || e.State == state)
            && (e.Row.File.Path.Contains(query,StringComparison.OrdinalIgnoreCase)
                || e.Row.File.Rule.Category.Contains(query,StringComparison.OrdinalIgnoreCase)));
        var sorted = order switch
        {
            ReviewOrder.Smallest => rows.OrderBy(e=>e.Row.File.Size),
            ReviewOrder.Newest => rows.OrderByDescending(e=>e.Row.File.Modified),
            ReviewOrder.Oldest => rows.OrderBy(e=>e.Row.File.Modified),
            _ => rows.OrderByDescending(e=>e.Row.File.Size)
        };
        return sorted.ThenBy(e=>e.Row.File.Path,StringComparer.Ordinal).ToArray();
    }
}

public sealed partial class ReviewModel
{
    private ReviewSummary? summary;
    private ReviewSummary? pending;

    public ReviewSummary CurrentReview => summary ??= new ReviewSummary(
        Rows.Where(r=>r.Chosen).Select(r=>new ReviewEntry(r,FileState.Pending)).ToArray());

    private void InvalidateReview()
    {
        summary = pending = null;
        LastSimulation = null;
        SimulationRoot = null;
    }

    public ReviewSummary BeginReview()
    {
        InvalidateReview();
        return pending = CurrentReview;
    }

    public void AbandonReview(ReviewSummary request)
    {
        if (pending == request) pending = null;
    }

    public bool TryComplete(ReviewSummary request, Finding[] results, CancellationToken token)
    {
        if (pending != request) return false;
        pending = null;
        if (token.IsCancellationRequested || results.Length != request.Entries.Length) return false;
        var entries = new ReviewEntry[results.Length];
        for (int i=0; i<results.Length; i++)
        {
            var entry = request.Entries[i];
            if (!ReferenceEquals(entry.Row.File,results[i].File) || results[i].State == FileState.Pending) return false;
            entries[i] = entry with {State=results[i].State,Observation=results[i]};
        }
        var complete = new ReviewSummary(entries,DateTime.UtcNow);
        if (token.IsCancellationRequested) return false;
        summary = complete;
        return true;
    }
}
