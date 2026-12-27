using System.IO;
using LocalSweep;

internal static class ReviewChecks
{
    internal static async Task Run(Preview sample,string root,string blocked,Action<string,bool> check)
    {
        var model = new ReviewModel();
        var first = sample.Items[0];
        var second = sample.Items[1];
        var now = DateTime.UtcNow;
        void Select(params Candidate[] files)
        {
            model.Reset(new Preview(files,0));
            model.SetAll(model.Rows,true);
        }
        Select(first,second);
        var page = model.CurrentReview;
        check("P1 list includes every selected path",page.Entries.Select(e=>e.Row.File).SequenceEqual(sample.Items));
        check("P1 filter by parent of duplicate file names",page.Filter("SUB") is [{Row.File.Size:300}]);
        check("P1 show rule root without unrelated ancestors",page.Entries[1].Location==@"…\Temp");
        check("P1 filter name, category and empty result", page.Filter("OLD.tmp").Length==2 &&
            page.Filter("試暫",first.Rule.Category).Length==2 && page.Filter("missing").Length==0 && page.Total==400);
        check("P1 ascending size",page.Filter("",order:ReviewOrder.Smallest) is [{Row.File.Size:100},{Row.File.Size:300}]);
        check("P2 original and confirmed bytes separate",page.Total==400 && page.MatchedBytes==null && page.AttentionBytes==null);
        FileState State(Candidate file) => Revalidator.Inspect(file,root,now);
        check("P2 matching file",State(first)==FileState.Matched);
        check("P2 changed metadata",State(first with {Size=299})==FileState.Changed);
        check("P2 creation or last write independently changed",State(first with {Created=first.Created.AddSeconds(1)})==FileState.Changed
            && State(first with {Modified=first.Modified.AddSeconds(1)})==FileState.Changed);
        check("P2 missing",State(first with {Path=Path.Combine(root,"missing.tmp")})==FileState.Missing);
        check("P2 skip sibling",State(first with {Path=Path.Combine(blocked,"outside.tmp")})==FileState.Skipped);
        check("P2 original scope narrower than rule",Revalidator.Inspect(second,Path.GetDirectoryName(first.Path)!,now)==FileState.Skipped);
        check("P2 original rule extension",State(first with {Rule=first.Rule with {Extensions=[".log"]}})==FileState.Skipped);
        check("P2 seven day cutoff",Revalidator.Inspect(first,root,first.Created.AddDays(7))==FileState.Skipped);
        string protectedPath = Path.Combine(blocked,"inside","old.tmp");
        var protectedFile = first with {Path=protectedPath,Rule=first.Rule with {Root=Path.GetDirectoryName(blocked)!}};
        check("P2 system ancestor skipped",Revalidator.Inspect(protectedFile,blocked,now)==FileState.Skipped);

        // Vary the scan snapshot, never the actual files.
        Select(first with {Modified=first.Modified.AddDays(2)},second);
        var pending = model.BeginReview();
        var result = await Revalidator.VerifyAsync(pending.Entries.Select(e=>e.Row.File).ToArray(),root,null,default);
        check("P2 batch returns matched bytes only for unchanged rows",
            model.TryComplete(pending,result,default) && model.CurrentReview is {Total:400,MatchedBytes:100,AttentionBytes:300,MatchedCount:1});
        page = model.CurrentReview;
        var observed = result[0].Current;
        check("F4.1 actual timestamps and size kept with finding",observed==first);
        check("F4.1 review details retain that batch",
            ReferenceEquals(page.Entries[0].Observation,result[0]));
        check("F4.1 missing metadata is not zero",
            Revalidator.Observe(first with {Path=Path.Combine(root,"missing.tmp")},root,now)
                is {State:FileState.Missing,Current:null,Reason.Length:>0});
        check("P1 sort and status intersect",page.Filter("",order:ReviewOrder.Newest)[0].Row.File.Size==300
            && page.Filter("",order:ReviewOrder.Oldest)[0].Row.File.Size==100
            && page.Filter("sub",first.Rule.Category,FileState.Changed) is [{Row.File.Size:300}]
            && page.Filter("sub",null,FileState.Matched).Length==0 && model.CurrentReview==page);
        check("P3 cannot replay",!model.TryComplete(pending,result,default));
        pending = model.BeginReview();
        model.Rows[0].Chosen=false;
        model.Rows[0].Chosen=true;
        check("P3 request invalid after deselect and reselect",!model.TryComplete(pending,result,default)
            && model.CurrentReview.MatchedBytes==null);
        pending = model.BeginReview();
        var canceled = new CancellationToken(true);
        check("P3 canceled after worker completes",!model.TryComplete(pending,result,canceled)
            && model.CurrentReview is {Total:400,MatchedBytes:null});
        try { await Revalidator.VerifyAsync(sample.Items,root,null,canceled); check("P3 worker cancellation",false); }
        catch(OperationCanceledException) { check("P3 worker cancellation",true); }
        check("P3 no partial or mismatched batch",!model.TryComplete(model.BeginReview(),[result[0]],default)
            && !model.TryComplete(model.BeginReview(),[result[1],result[0]],default));
        pending = model.BeginReview();
        model.Exclude(first.Path);
        check("P3 exclusion rejects stale batch",!model.TryComplete(pending,result,default) && model.CurrentReview.Total==100);
        model.Restore(first.Path);
        check("P3 restore without auto-check",model.CurrentReview.Total==100 && model.CurrentReview.MatchedBytes==null);
        pending = model.BeginReview();
        model.Reset(sample);
        check("P3 rescan rejects results",!model.TryComplete(pending,[result[1]],default) && model.CurrentReview.Entries.Length==0);
        Select(second);
        pending = model.BeginReview();
        check("P2 unavailable never counts as matched",model.TryComplete(pending,[new(second,FileState.Unknown)],default)
            && model.CurrentReview is {MatchedBytes:0,AttentionBytes:100,MatchedCount:0});
        var zero = first with {Size=0};
        Select(zero);
        check("P2 verified zero is not pending",model.TryComplete(model.BeginReview(),[new(zero,FileState.Matched)],default)
            && model.CurrentReview is {MatchedCount:1,MatchedBytes:0,AttentionBytes:0});
    }
}
