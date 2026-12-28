using System.Diagnostics;
using System.IO;
using LocalSweep;

internal static class RuleChecks
{
    internal static async Task Run(Preview sample,string root,Action<string,bool> check)
    {
        var original=sample.Items[0];
        var source=original.Rule with { Id="sample", Impact=Impact.Rebuildable };
        var inner=source with { Id="inner",Root=Path.GetDirectoryName(original.Path)!,Access=RuleAccess.AnalyzeOnly };
        async Task<Preview> Scan(params Rule[] rules) =>
            (await new Scanner(rules,Path.Combine(root,"absent.exe")).ScanAsync(root,default)).Preview!;
        var model=new ReviewModel();
        foreach(var rules in new[] {new[]{source,inner},new[]{inner,source}})
        {
            var preview=await Scan(rules);
            model.Reset(preview);
            model.SetAll(model.Rows,true);
            check("F7.1 strictest match independent of order",preview.Items.Length==2 &&
                preview.Items[0].Rule==inner && model.Total==400 && model.SelectedSize=="100 B" &&
                model.Rows.Count(r=>r.Chosen)==1);
        }
        check("F7.1 protected overrides a wider cache",
            (await Scan(source,inner with { Access=RuleAccess.Protected })).Items is [{ Size:100 }]);
        check("F7.1 rule retention and filename scope",
            (await Scan(source with { MinDays=30 })).Items.Length==0 &&
            (await Scan(source with { TopOnly=true })).Items is [{Size:100}] &&
            (await Scan(source with { Prefix="other" })).Items.Length==0);
        check("F7.1 longer retention is independent of the extra confirmation gate",
            (await Scan(source with { MinDays=30 },inner with { Access=RuleAccess.Confirm })).Items.Length==0);
        var only=original with { Rule=inner };
        var entry=new ReviewEntry(new CandidateRow(only,(_,_)=>{}),FileState.Matched);
        check("F7.1 analyze-only cannot enter strategy or direct recheck",
            CleanupPolicy.Classify(entry,false).Impact==Impact.Blocked &&
            Revalidator.Inspect(only,root,DateTime.UtcNow)==FileState.Skipped);
        var paths=new Selection();
        paths.Set(only,true);
        check("F7.6 selection itself enforces access",paths.Count==0);
        var file=original with { Rule=source };
        var old=new Preview([file],0);
        model.Reset(old);
        model.SetAll(model.Rows,true);
        foreach(var changed in new[] { file with { Rule=source with { Id="other" } },
            file with { Rule=source with { Access=RuleAccess.Confirm } },file with { Hold="使用中" },
            file with { Rule=source with { MinDays=8 } } })
        {
            var cmp=ScanComparison.Compare(model.Capture(root,old),new([changed],0),default);
            check("F7.7 rescan drops consent on policy or availability change",
                cmp.ChangedCount==1 && cmp.KeepCount==0 && cmp.Prepare(true,default)?.Count==0);
        }
        using var self=Process.GetCurrentProcess();
        var live=source with {Owners=self.ProcessName};
        var active=await Scan(live);
        check("F7.3 live app visible, selection disabled",active.Items.Length==2 &&
            active.Items.All(f=>!f.CanSelect && !string.IsNullOrEmpty(f.Hold)));
        var parent=Path.GetDirectoryName(file.Path)!;
        var id=FileIdentity.Read(parent,directory:true)!.Value;
        check("F7.3 owner checked again by revalidator and final callback",
            Revalidator.Observe(file with {Rule=live},root,DateTime.UtcNow).State==FileState.Skipped &&
            !WindowsRecycleBin.CheckPath(new(file with {Rule=live}),parent,id));
        var gate=Path.Combine(root,"..","unused");
        check("F7.3 abnormal lock path is not evidence of idle",
            (await Scan(source with {LockPath=gate})).Items.All(f=>!f.CanSelect));
        var extra=file with {Rule=source with { Access=RuleAccess.Confirm }};
        model.Reset(new([extra],0));
        model.SetAll(model.Rows,true);
        var plan=await model.PrepareDryRun(root).RunAsync(null,default);
        check("F7.4 extra confirmation can be simulated",model.TryPublish(plan,root,default));
        var request=CleanupExecution.Prepare(model,root,model.LastSimulation,2)!;
        var bin=new TestBin();
        var denied=await request.RunAsync(bin,null,default);
        check("F7.4 no GPU dispatch on missing extra consent",bin.Calls.Count==0 && denied.Amount==0 &&
            !WindowsRecycleBin.CheckPath(new(extra),parent,id));

        var marker=Path.Combine(root,"recent.tmp");
        var monitored=source with { LockPath=marker };
        var free=await Scan(monitored);
        check("F7.3 inactive lock marker does not mean an open profile",free.Items.Length==2 && free.Items.All(f=>f.CanSelect));
        model.Reset(free);
        model.SetAll(model.Rows,true);
        var dry=await model.PrepareDryRun(root).RunAsync(null,default);
        check("F7.7 idle profile can publish",model.TryPublish(dry,root,default));
        var ready=CleanupExecution.Prepare(model,root,model.LastSimulation,2)!;
        var pending=ScanComparison.Compare(model.Capture(root,free),free,default);
        using (File.Open(marker,FileMode.Open,FileAccess.Read,FileShare.None))
        {
            var locked=await Scan(monitored);
            check("F7.3 locked marker pauses whole profile",locked.Items.Length==2 &&
                locked.Items.All(f=>!f.CanSelect && f.Hold!=null));
            var second=await model.PrepareDryRun(root).RunAsync(null,default);
            check("F7.7 profile locked after first report blocks next dry run",
                second.Plan.Options.All(option=>option.Count==0) && second.Plan.BlockedCount==2);
            check("F7.7 late lock stops retention after comparison",pending.Prepare(true,default)?.Count==0);
            var paused=await ready.RunAsync(bin,null,default);
            check("F7.7 lock after simulation blocks both dispatch and callback",
                paused.Count(Outcome.Skipped)==2 && bin.Calls.Count==0 &&
                !WindowsRecycleBin.CheckPath(ready.Items[0],parent,id));
        }
        using (File.Open(original.Path,FileMode.Open,FileAccess.Read,FileShare.None))
        {
            var locked=await Scan(source);
            check("F7.3 single file lock does not block siblings",locked.Items is [{ CanSelect:false },{ CanSelect:true }]);
        }
        check("F7.3 unreadable owner state blocks instead of claiming idle",
            (await Scan(source with { Owners="|" })).Items is [{CanSelect:false},{CanSelect:false}]);
    }
}
