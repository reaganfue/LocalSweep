using System.IO;
using LocalSweep;

internal static class SimulationChecks
{
    private sealed class ProgressProbe(Action<int> step) : IProgress<int>
    {
        public void Report(int value) => step(value);
    }

    internal static async Task VerifyAsync(Action<string,bool> check)
    {
        var folder=Directory.CreateDirectory(Path.GetFullPath(Path.Combine("artifacts","probe",Guid.NewGuid().ToString("N")))).FullName;
        var rule=Scanner.StandardRules().Single(r=>r.Category=="Chrome 快取") with {Root=folder,Owners="",LockPath=null};
        var file=Path.Combine(folder,"entry");
        File.WriteAllBytes(file,new byte[15]);
        var then=DateTime.UtcNow.AddDays(-95);
        File.SetCreationTimeUtc(file,then);
        File.SetLastWriteTimeUtc(file,then);
        var item=new Candidate(file,15,File.GetLastWriteTimeUtc(file),rule){Created=File.GetCreationTimeUtc(file)};
        var model=new ReviewModel();
        model.Reset(new Preview([item],0));
        model.SetAll(model.Rows,true);
        var probe=new ProgressProbe(i=>{if(i==1) File.SetLastWriteTimeUtc(file,then.AddDays(1));});
        var request=model.PrepareDryRun(folder);
        var report=await request.RunAsync(probe,CancellationToken.None);
        check("F5.4 final pass rejects still-eligible file changed between passes",
            report.Plan.BlockedCount==1 && report.Plan.Options[2].Bytes==0 &&
            report.Plan.Rows[0].Explanation.Contains("已變更"));
        var canceled=new CancellationToken(true);
        check("F5.4 wrong scope and canceled result cannot publish",!model.TryPublish(report,folder+"2",default)
            && !model.TryPublish(report,folder,canceled) && model.LastSimulation==null);
        check("F5.5 publish once, review agrees with final state",model.TryPublish(report,folder,default)
            && model.CurrentReview is {MatchedCount:0,Total:15,Entries:[{State:FileState.Changed}]}
            && model.LastSimulation==report.Plan && !model.TryPublish(report,folder,default));
        using var stop=new CancellationTokenSource();
        try
        {
            await model.PrepareDryRun(folder).RunAsync(new ProgressProbe(_=>stop.Cancel()),stop.Token);
            check("F5.4 cancel between passes",false);
        }
        catch(OperationCanceledException)
        {
            check("F5.4 cancel between passes",model.LastSimulation==report.Plan);
        }
        var next=await model.PrepareDryRun(folder).RunAsync(null,default);
        var pending=model.BeginReview();
        model.AbandonReview(pending);
        check("F5.4 ordinary recheck invalidates even on cancel",model.LastSimulation==null &&
            !model.TryPublish(next,folder,default));
        next=await model.PrepareDryRun(folder).RunAsync(null,default);
        model.Exclude(folder);
        model.Restore(folder);
        model.SetAll(model.Rows,true);
        check("F5.4 exclude restore reselect rejects in-flight report",!model.TryPublish(next,folder,default));
        next=await model.PrepareDryRun(folder).RunAsync(null,default);
        model.Rows[0].Chosen=false;
        model.Rows[0].Chosen=true;
        check("F5.4 selection change rejects result",!model.TryPublish(next,folder,default));
        var missing=item with {Path=Path.Combine(folder,"absent")};
        model.Reset(new Preview([missing],0));
        model.SetAll(model.Rows,true);
        var absent=await model.PrepareDryRun(folder).RunAsync(null,default);
        check("F5.5 missing item keeps original bytes and explanation",absent.Plan.Total==15
            && absent.Plan.Rows[0].Explanation.Contains("已不存在") && absent.Plan.Options.All(o=>o.Count==0));
    }

    internal static void Run(Action<string,bool> check)
    {
        var now = new DateTime(2026,5,6,12,0,0,DateTimeKind.Utc);
        var rules = Scanner.StandardRules();
        Rule RuleFor(string category) => rules.Single(r=>r.Category==category);
        Candidate FileOf(string category,string name,long size,int days)
        {
            var rule = RuleFor(category);
            return new(Path.Combine(rule.Root,name),size,now.AddDays(-days),rule) { Created=now.AddDays(-days) };
        }
        ReviewModel Select(params Candidate[] files)
        {
            var model = new ReviewModel();
            model.Reset(new Preview(files,0));
            model.SetAll(model.Rows,true);
            return model;
        }
        var chrome = FileOf("Chrome 快取","index",10,91);
        var temp = FileOf("使用者暫存","a.tmp",20,31);
        var dump = FileOf("錯誤傾印","trace.dmp",40,8);
        var chosen = Select(chrome,temp,dump,chrome);
        var estimate = chosen.Estimate(now);
        check("F5.3 all selected paths yield 10/30/70 bytes without duplicates",estimate.Total==70 &&
            estimate.Options[0].Bytes==10 && estimate.Options[1].Bytes==30 && estimate.Options[2].Bytes==70);
        check("F5.1 both timestamps strictly older than 90 days",estimate.AsOf==now &&
            estimate.Options[0].Count==1 && estimate.Options[1].Count==2);
        check("F5.2 crash dumps get explicit preserve warning",estimate.Rows[2].ImpactLabel=="建議保留"
            && estimate.Options[2].WarningCount==1 && estimate.Options[1].WarningCount==0);
        foreach (var (index,days) in new[]{(0,90),(1,30),(2,7)})
        {
            var threshold=now.AddDays(-days);
            var older=threshold.AddTicks(-1);
            bool Included(DateTime c,DateTime m) => Select(chrome with {Created=c,Modified=m})
                .Estimate(now).Options[index].Count==1;
            check($"F5.1 {days} days strict, independent creation and modification",
                !Included(older,threshold) && !Included(threshold,older) && Included(older,older) &&
                !Included(older,threshold.AddTicks(1)) && !Included(default,older));
        }
        foreach (var (name,expected) in new[]{
            ("使用者暫存",Impact.Confirm),("錯誤傾印",Impact.Preserve),("DirectX 快取",Impact.Rebuildable),
            ("Chrome 快取",Impact.Rebuildable),("Edge 快取",Impact.Rebuildable),
            ("Chrome 程式碼快取",Impact.Rebuildable),("Edge 程式碼快取",Impact.Rebuildable),
            ("npm 日誌",Impact.Preserve),("pip 下載快取",Impact.Confirm),
            ("pip 套件快取",Impact.Confirm),("NuGet 快取",Impact.Confirm)})
            check("F5.2 impact "+name,RuleFor(name).Impact==expected);
        var diagnostic=Select(FileOf("Chrome 快取","error.LoG",5,95),
            FileOf("使用者暫存","test.LOG",6,95),FileOf("DirectX 快取","debug.DmP",7,95)).Estimate(now);
        check("F5.2 preserve overrides cache and temporary rule", diagnostic.Rows.All(r=>r.Impact==Impact.Preserve)
            && diagnostic.Options.Select(o=>o.Bytes).SequenceEqual(new long[]{0,0,18}));
        var blocked=Select(chrome with {Rule=new Rule("X","Chrome 快取","未知")}).Estimate(now);
        check("F5.2 unknown rule cannot borrow category name", blocked.BlockedCount==1 && blocked.Options.All(o=>o.Count==0));
        var conflict=chrome with {Size=25};
        foreach(var pair in new[]{Select(chrome,conflict),Select(conflict,chrome)})
        {
            var plan=pair.Estimate(now);
            check("F5.3 conflicting metadata cannot win by order",plan.Total==25 && plan.BlockedCount==1 &&
                plan.Rows.Single().Explanation.Contains("衝突") && plan.Options.All(o=>o.Count==0));
        }
        var sameName=Select(chrome,FileOf("Edge 快取","index",0,101),
            FileOf("Chrome 快取","INDEX",30,101)).Estimate(now);
        check("F5.3 ordinal paths keep distinct names and zero byte files",sameName.Options[0] is {Count:3,Bytes:40}
            && sameName.Options[0].Categories.Single(c=>c.Name=="Edge 快取") is {Count:1,Bytes:0,Share:0});
        var empty=Select().Estimate(now);
        check("F5.3 empty plan",empty.Total==0 && empty.Options.All(o=>o is {Count:0,Bytes:0,Categories.Length:0}));
        var pending=chosen.BeginReview();
        var mixed=new Finding[]{new(chrome,FileState.Matched),new(temp,FileState.Changed,temp,true,"仍符合"),
            new(dump,FileState.Missing),new(chrome,FileState.Unknown)};
        check("F5.2 changed eligible and conflicting status fail closed",chosen.TryComplete(pending,mixed,default)
            && chosen.Estimate(now) is {BlockedCount:3,Rows:[_,{Explanation:var reason},_]} && reason.Contains("已變更"));
        chosen.Exclude(chrome.Path);
        check("F5.3 fresh plan respects exclusion",chosen.Estimate(now) is {Total:60,Rows.Length:2});
    }
}
