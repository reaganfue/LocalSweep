using System.IO;

namespace LocalSweep;

public enum ChangeKind { Added, Changed, Ineligible, Missing, Skipped, Unknown, Matched }

public sealed record Difference(Candidate? Before, Candidate? After, ChangeKind Kind, bool Chosen,
                                Finding? Observation = null)
{
    public Candidate File => After ?? Before!;
    public bool CanKeep => Chosen && Kind==ChangeKind.Matched && After?.CanSelect==true;
    public string Name => Path.GetFileName(File.Path);
    public string Label => Kind switch
    {
        ChangeKind.Added => "新增候選",
        ChangeKind.Changed => "已變更",
        ChangeKind.Ineligible => "不再符合",
        ChangeKind.Missing => "已不存在",
        ChangeKind.Skipped => "已略過",
        ChangeKind.Unknown => "無法確認",
        _ => "資料相符"
    };

    public string Reason => Kind switch
    {
        ChangeKind.Unknown => "本次未能確認此項目，不能推定檔案已消失。",
        ChangeKind.Added => "上次清單沒有此候選，不會自動勾選。",
        ChangeKind.Changed when !ScanComparison.SameRule(Before!.Rule,After!.Rule) => "候選規則已變更，不會保留勾選。",
        ChangeKind.Changed when Before!.Hold!=After!.Hold => After.Hold ?? "使用狀態已變更，請重新勾選。",
        ChangeKind.Changed => "檔案屬性已變更，仍符合本次規則。",
        ChangeKind.Matched => Chosen ? "原已勾選，確認後會再次核對屬性。" : "上次未勾選，將保持未勾選。",
        _ => Observation?.Reason ?? ""
    };
}

public sealed class ScanSnapshot
{
    internal ScanSnapshot(string root, Preview source, ReviewSummary selection, Candidate[] visible, Exclusions excluded)
    {
        Root=root;
        Source=source;
        Selection=selection;
        Visible=visible;
        Excluded=excluded;
    }

    public string Root { get; }
    public Preview Source { get; }
    public ReviewSummary Selection { get; }
    internal Candidate[] Visible { get; }
    internal Exclusions Excluded { get; }
}

public sealed class ScanComparison
{
    public ScanSnapshot Previous { get; }
    public Preview Next { get; }
    public Difference[] Changes { get; }
    public long BeforeBytes { get; }
    public long AfterBytes { get; }
    public int BeforeCount => Previous.Visible.Length;
    public int AfterCount { get; }
    public long Delta => AfterBytes-BeforeBytes;
    public int AddedCount { get; }
    public int ChangedCount { get; }
    public long AddedBytes { get; }
    public long ChangedBefore { get; }
    public long ChangedAfter { get; }
    public int AbsentCount { get; }
    public long AbsentBytes { get; }
    public int KeepCount { get; }
    public long KeepBytes { get; }
    public bool CanApply { get; }

    private ScanComparison(ScanSnapshot previous, Preview next, Difference[] changes)
    {
        Previous=previous;
        Next=next;
        Changes=changes;
        BeforeBytes=previous.Visible.Sum(f=>f.Size);
        CanApply=next.ReadErrors==0 && previous.Source.Deep==next.Deep;
        foreach (var row in changes)
        {
            if (row.After is { } file) { AfterCount++; AfterBytes+=file.Size; }
            else { AbsentCount++; AbsentBytes+=row.Before!.Size; }
            if (row.CanKeep) { KeepCount++; KeepBytes+=row.File.Size; }
            switch (row.Kind)
            {
                case ChangeKind.Added:
                    AddedCount++;
                    AddedBytes+=row.File.Size;
                    break;
                case ChangeKind.Changed:
                    ChangedCount++;
                    ChangedBefore+=row.Before!.Size;
                    ChangedAfter+=row.After!.Size;
                    break;
                case ChangeKind.Unknown:
                    CanApply=false;
                    break;
            }
        }
    }

    internal static bool SameRule(Rule a, Rule b) =>
        a.Id==b.Id && a.Group==b.Group && a.Access==b.Access && a.MinDays==b.MinDays &&
        a.Owners==b.Owners && a.LockPath==b.LockPath && a.Prefix==b.Prefix && a.TopOnly==b.TopOnly &&
        a.Root==b.Root && a.Category==b.Category && a.Reason==b.Reason && a.Impact==b.Impact &&
        (a.Extensions==null ? b.Extensions==null :
            b.Extensions!=null && a.Extensions.SequenceEqual(b.Extensions,StringComparer.OrdinalIgnoreCase));

    public static ScanComparison Compare(ScanSnapshot previous, Preview next, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var chosen=previous.Selection.Entries.Select(e=>e.Row.File.Path).ToHashSet(StringComparer.Ordinal);
        var remaining=previous.Visible.ToDictionary(f=>f.Path,StringComparer.Ordinal);
        var changes=new List<Difference>(next.Items.Length);
        foreach (var file in next.Items)
        {
            token.ThrowIfCancellationRequested();
            if (previous.Excluded.Matches(file.Path)) continue;
            if (!remaining.Remove(file.Path,out var old))
                changes.Add(new(null,file,ChangeKind.Added,false));
            else
            {
                bool same=old.Hold==file.Hold && SameRule(old.Rule,file.Rule) && Revalidator.SameAttributes(old,file);
                changes.Add(new(old,file,same ? ChangeKind.Matched : ChangeKind.Changed,chosen.Contains(file.Path)));
            }
        }

        // Absence in the new candidate list is not evidence that a file was removed.
        var now=DateTime.UtcNow;
        var usage=new UsageGuard();
        foreach (var old in remaining.Values)
        {
            token.ThrowIfCancellationRequested();
            var check=Revalidator.Observe(old,previous.Root,now,usage);
            var kind=check.State switch
            {
                FileState.Missing => ChangeKind.Missing,
                FileState.Skipped when check.Current==null => ChangeKind.Skipped,
                _ when check.Eligible==false => ChangeKind.Ineligible,
                _ => ChangeKind.Unknown
            };
            changes.Add(new(old,null,kind,chosen.Contains(old.Path),check));
        }
        token.ThrowIfCancellationRequested();
        return new(previous,next,changes.ToArray());
    }

    // Re-read after the dialog: a file may have changed since the comparison was displayed.
    public PreparedScan? Prepare(bool keep, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!CanApply) return null;
        var selected=new Selection();
        if (keep)
        {
            var now=DateTime.UtcNow;
            var usage=new UsageGuard();
            foreach (var change in Changes)
            {
                token.ThrowIfCancellationRequested();
                if (!change.CanKeep) continue;
                var file=change.After!;
                var state=Revalidator.Observe(file,Previous.Root,now,usage).State;
                if (state==FileState.Unknown) return null;
                if (state==FileState.Matched) selected.Set(file,true);
            }
        }
        token.ThrowIfCancellationRequested();
        return new(this,selected);
    }
}

public sealed class PreparedScan
{
    internal PreparedScan(ScanComparison report, Selection selected) { Report=report; Selected=selected; }
    internal ScanComparison Report { get; }
    internal Selection Selected { get; }
    public int Count => Selected.Count;
}

public sealed partial class ReviewModel
{
    public ScanSnapshot Capture(string scope, Preview source) =>
        new(scope,source,CurrentReview,Rows.Select(r=>r.File).ToArray(),exclusions.Copy());

    public bool TryApply(PreparedScan? prepared, string scope, CancellationToken token)
    {
        if (prepared==null || token.IsCancellationRequested) return false;
        var previous=prepared.Report.Previous;
        if (previous.Root!=scope || previous.Selection!=CurrentReview || previous.Source.Items!=snapshot) return false;
        snapshot=prepared.Report.Next.Items;
        DeepScan=prepared.Report.Next.Deep;
        selected=prepared.Selected;
        Rebuild();
        return true;
    }
}
