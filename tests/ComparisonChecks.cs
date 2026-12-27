using System.IO;
using LocalSweep;

internal static class ComparisonChecks
{
    internal static void Run(Preview sample, string root, Action<string,bool> check)
    {
        var model = new ReviewModel();
        var first = sample.Items[0];
        var second = sample.Items[1];
        model.Reset(sample);
        model.SetAll(model.Rows,true);
        var changed = first with {Size=320};
        var stable = second with {Rule=second.Rule with { Extensions=[".tmp"] }};
        var added = second with {Path=Path.Combine(root,"added.tmp"), Size=7};
        var next = new Preview([changed,stable,added],0);
        var token=CancellationToken.None;
        var snapshot=model.Capture(root,sample);
        ScanComparison Compare(Preview data) => ScanComparison.Compare(snapshot,data,token);
        var report=Compare(next);
        check("F4.2 totals and net change",report.BeforeBytes==400 && report.AfterBytes==427 && report.Delta==27);
        check("F4.2 split changed and added totals",report.AddedBytes==7 && report.ChangedBefore==300 &&
            report.ChangedAfter==320 && report.AbsentBytes==0);
        check("F4.2 new candidate and same rule reconstructed",report.AddedCount==1 &&
            report.KeepCount==1 && report.KeepBytes==100 && report.ChangedCount==1);
        var skipped=Compare(next with {Skipped=1});
        var incomplete=Compare(next with {Skipped=1, ReadErrors=1});
        check("F4.4 normal skip distinct from enumeration error",skipped.CanApply && !incomplete.CanApply &&
            incomplete.Prepare(false,token)==null && incomplete.Prepare(true,token)==null);
        var missingRow=Compare(new Preview([stable],0));
        check("F4.2 absent but readable matching file is uncertain",!missingRow.CanApply &&
            missingRow.Changes.Any(d=>d.Kind==ChangeKind.Unknown && d.Before==first));
        var different=stable with {Rule=stable.Rule with {Extensions=[".tmp",".log"]}};
        check("F4.3 different rules cannot restore",Compare(new Preview([changed,different],0)).KeepCount==0);
        var justTicks=stable with {Modified=stable.Modified.AddTicks(1)};
        check("F4.3 subsecond difference cannot restore",Compare(new Preview([changed,justTicks],0)).KeepCount==0);
        var plan=report.Prepare(true,token);
        var canceled=new CancellationToken(true);
        check("F4.4 invalid scope and cancellation preserve original",!model.TryApply(plan,root+"2",token)
            && !model.TryApply(plan,root,canceled) && model.CurrentReview==snapshot.Selection && model.SelectedSize=="400 B");
        check("F4.3 confirm only stable checked file",model.TryApply(plan,root,token) &&
            model.Rows.Length==3 && model.SelectedSize=="100 B" && model.Rows[1].Chosen &&
            model.CurrentReview is {MatchedBytes:null,Entries.Length:1} && !model.TryApply(plan,root,token));
        check("F4.4 stale plan cannot be applied after reset",!model.TryApply(report.Prepare(false,token),root,token));
        model.Reset(sample);
        model.SetAll(model.Rows,true);
        model.Exclude(added.Path);
        var excluded=ScanComparison.Compare(model.Capture(root,sample),next,token);
        check("F4.2 exclusions cover both snapshots",excluded.AfterCount==2 && excluded.AfterBytes==420 && excluded.AddedCount==0);
        var previous=excluded.Prepare(true,token);
        model.Rows[1].Chosen=false;
        model.Rows[1].Chosen=true;
        check("F4.4 changed selection invalidates prepared results",!model.TryApply(previous,root,token));
        previous=ScanComparison.Compare(model.Capture(root,sample),next,token).Prepare(true,token);
        model.Exclude(first.Path);
        check("F4.4 exclusions invalidate prepared results",!model.TryApply(previous,root,token));
        var reset=ScanComparison.Compare(model.Capture(root,sample),next,token);
        check("F4.3 start over keeps exclusions only",model.TryApply(reset.Prepare(false,token),root,token) &&
            model.Total==100 && model.SelectedSize=="0 B" && model.Hidden==2);
        var lost=first with {Path=Path.Combine(root,"missing.tmp")};
        var older=stable with {Size=101};
        var before=new Preview([lost,older],0);
        var after=new Preview([older],0);
        var other=new ReviewModel();
        other.Reset(before);
        other.SetAll(other.Rows,true);
        var gone=ScanComparison.Compare(other.Capture(root,before),after,token);
        check("F4.2 independently confirmed absent path",gone.CanApply && gone.Delta==-300 &&
            gone.Changes.Any(d=>d.Kind==ChangeKind.Missing && d.Before==lost));
        check("F4.3 recheck after dialog rejects newer data",gone.KeepCount==1 &&
            other.TryApply(gone.Prepare(true,token),root,token) && other.SelectedSize=="0 B");
        var clear=new Preview([],0);
        other.Reset(clear);
        var empty=ScanComparison.Compare(other.Capture(root,clear),clear,token);
        check("F4.2 empty baseline can compare",empty.CanApply && empty.KeepCount==0 && empty.Changes.Length==0);
        try { report.Prepare(true,canceled); check("F4.4 canceled recheck",false); }
        catch (OperationCanceledException) { check("F4.4 canceled recheck",true); }
        try { ScanComparison.Compare(snapshot,next,canceled); check("F4.4 canceled comparison",false); }
        catch (OperationCanceledException) { check("F4.4 canceled comparison",true); }
    }
}
