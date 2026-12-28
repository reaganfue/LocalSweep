using System.IO;

namespace LocalSweep;

// Batches are limited to one volume. Record the two observations, never infer them from file sizes.
internal sealed record DriveReading(string Drive,long? Before,long? After,DateTime? BeforeUtc,DateTime? AfterUtc)
{
    public long? Difference=>Before>=0 && After>=0 ? After-Before : null;
    internal static string Change(long? difference)=>difference is long diff && diff!=long.MinValue ?
        (diff>0 ? "+" : diff<0 ? "−" : "")+Units.Format(Math.Abs(diff)) : "未知";
    internal static string Reading(long? value,DateTime? date)=>
        (value>=0 ? Units.Format(value.Value) : "未知")+"（"+(date?.ToLocalTime().ToString("MM/dd HH:mm:ss") ?? "時間未知")+"）";
    internal string Times=>$"作業前 {Reading(Before,BeforeUtc)}　作業後 {Reading(After,AfterUtc)}";
    internal string Summary=>$"{Drive} 可用空間變化　{Change(Difference)}\n{Times}";
    internal static long? Read(IRecycleBin bin,string root)
    {
        try { return bin.FreeSpace(root) is long bytes && bytes>=0 ? bytes : null; }
        catch(Exception) { return null; } // An unavailable metric cannot invalidate a receipt.
    }
}

internal sealed record ExecutionRow(WorkItem Item, BinResult Result)
{
    public string Name => Item.Name;
    public string Path => Item.File.Path;
    public string Amount => Item.Amount;
    public string Note => Result.Note;
    public bool CanRestore => Result is {State:Outcome.Recycled, Receipt.Consumed:false};
    public string Status => Result.State switch
    {
        Outcome.Recycled => CanRestore ? "已回收" : "已回收 · 已處理",
        Outcome.Restored => "已復原",
        Outcome.Failed => "失敗",
        Outcome.Unknown => "結果不明",
        Outcome.Skipped => "已略過",
        _ => "未執行"
    };
    public string Ink => Result.State switch
    {
        Outcome.Recycled or Outcome.Restored => "#08735F",
        Outcome.Unknown or Outcome.Failed => "#AE2944",
        _ => "#895317"
    };
}

internal sealed record ExecutionReport(string Root, CleanupPolicy Policy, bool Restoring,
    ExecutionRow[] Rows, DateTime Finished, long? Before, long? After, bool Canceled)
{
    public string Label => $"{Finished.ToLocalTime():MM/dd HH:mm:ss}　{(Restoring?"復原":"回收")} · {Policy.Name}　{Rows.Length:N0} 個";
    public string? RescanNote { get; set; }
    internal DateTime? BeforeUtc {get;init;}
    internal DateTime? AfterUtc {get;init;}
    internal DriveReading Space=>new(Path.GetPathRoot(Root) ?? Root,Before,After,BeforeUtc,AfterUtc);
    internal bool DeepScan { get; init; }
    internal int Count(Outcome state) => Rows.Count(r=>r.Result.State==state);
    internal long Amount => Rows.Where(r=>r.Result.State is Outcome.Recycled or Outcome.Restored).Sum(r=>r.Item.File.Size);
    internal long? Difference => Space.Difference;
    internal bool Uncertain => Rows.Any(r=>r.Result.State==Outcome.Unknown);
}

internal sealed class CleanupExecution
{
    internal string Root { get; }
    internal CleanupPolicy Policy { get; }
    internal bool DeepScan { get; private init; }
    internal bool Restoring => Items[0].Restore!=null;
    internal IReadOnlyList<WorkItem> Items { get; }
    internal int Sensitive { get; }
    internal int ExtraCount => Restoring ? 0 : Items.Count(i=>i.File.Rule.Access==RuleAccess.Confirm);
    private bool confirmed;
    internal void ConfirmExtra() => confirmed=true;
    private readonly Exclusions excluded;
    private readonly Func<bool>? stillCurrent;
    private int started;

    private CleanupExecution(string root,CleanupPolicy policy,WorkItem[] items,Exclusions exclusions,int sensitive,
        Func<bool>? current=null)
    {
        Root=root;
        Policy=policy;
        Items=Array.AsReadOnly(items);
        excluded=exclusions;
        Sensitive=sensitive;
        stillCurrent=current;
    }

    internal static CleanupExecution? Prepare(ReviewModel model,string root,CleanupPlan? plan,int index)
    {
        if (plan?.CompletedAt==null || model.LastSimulation!=plan || model.SimulationRoot!=root ||
            index<0 || index>=plan.Options.Length) return null;
        var selected=plan.Options[index];
        var items=plan.Rows.Where(row=>row.SkipReason(selected.Policy,selected.Cutoff)==null)
            .Select(row=>new WorkItem(row.File,ImpactNote:row.ImpactLabel+"　·　"+row.Explanation)).ToArray();
        return items.Length==0 ? null : new(root,selected.Policy,items,model.CopyExclusions(),selected.WarningCount,
            ()=>model.LastSimulation==plan && model.SimulationRoot==root) { DeepScan=model.DeepScan };
    }

    internal static CleanupExecution Reviewed(IReadOnlyList<ScopeProof> proofs)
    {
        if (proofs.Count==0) throw new InvalidOperationException("尚未核准任何項目。");
        var paths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var drive=proofs[0].File.Path[..3];
        foreach(var proof in proofs)
            if (!paths.Add(proof.File.Path) || !proof.File.Path.StartsWith(drive,StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("請分磁碟處理，勿重複選取。");
        foreach (var path in paths)
            for (string? p=Path.GetDirectoryName(path);p!=null;p=Path.GetDirectoryName(p))
                if (paths.Contains(p)) throw new InvalidOperationException("請勿同時勾選上層目錄及其內容。");
        var root=proofs[0].File.Rule.Root;
        while (!paths.All(p=>Scanner.Within(p,root))) root=Path.GetDirectoryName(root)!;
        return new(root,new CleanupPolicy("進階清理",0,Impact.Preserve),
            proofs.Select(p=>new WorkItem(p.File){Proof=p}).ToArray(),new Exclusions(),0);
    }

    internal static CleanupExecution? Restore(ExecutionReport report,ExecutionRow? only=null)
    {
        var files=report.Rows.Where(row=>row.CanRestore && (only==null || ReferenceEquals(row,only)))
            .Select(row=>row.Item with {Restore=row.Result.Receipt}).ToArray();
        return files.Length==0 ? null : new(report.Root,report.Policy,files,new Exclusions(),0) { DeepScan=report.DeepScan };
    }

    // One apartment per batch. A running Shell operation must settle before the next request.
    internal Task<ExecutionReport> RunAsync(IRecycleBin bin,IProgress<int>? progress,CancellationToken token)
    {
        if (Interlocked.Exchange(ref started,1)!=0) throw new InvalidOperationException("這份確認清單已使用。");
        if (stillCurrent?.Invoke()==false || (ExtraCount>0 && !confirmed))
        {
            string reason=ExtraCount>0 && !confirmed ? "尚未確認本批項目的額外影響。" : "清單已變更，請重新演練。";
            var rows=Items.Select(i=>new ExecutionRow(i,new(Outcome.NotStarted,reason))).ToArray();
            return Task.FromResult(new ExecutionReport(Root,Policy,Restoring,rows,DateTime.UtcNow,null,null,false) { DeepScan=DeepScan });
        }
        var completion=new TaskCompletionSource<ExecutionReport>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread=new Thread(()=>
        {
            try { completion.SetResult(Run(bin,progress,token)); }
            catch (Exception ex) { completion.SetException(ex); }
        }) { IsBackground=true, Name="LocalSweep Shell" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }

    private ExecutionReport Run(IRecycleBin bin,IProgress<int>? progress,CancellationToken token)
    {
        long? before=DriveReading.Read(bin,Root);
        var beforeUtc=DateTime.UtcNow;
        var results=new ExecutionRow[Items.Count];
        bool uncertain=false, canceled=false;
        for (int i=0;i<Items.Count;i++)
        {
            var item=Items[i];
            if (uncertain || token.IsCancellationRequested)
            {
                canceled|=!uncertain;
                results[i]=new(item,new(Outcome.NotStarted,uncertain?"前一筆結果不明，已停止。":"已取消後續操作。"));
                continue;
            }
            BinResult result;
            try
            {
                result=Apply(bin,item,token);
                if ((result.State==Outcome.Recycled && (Restoring || result.Receipt==null)) ||
                    (result.State==Outcome.Restored && !Restoring))
                    result=BinResult.Uncertain();
                if(result.State==Outcome.Recycled) item.Proof?.Recycled();
            }
            catch (Exception ex)
            {
                result=BinResult.Uncertain($"作業異常（0x{ex.HResult:X8}），請核對原路徑及回收筒。");
            }
            if (item.Restore!=null && result.State is Outcome.Restored or Outcome.Unknown)
                item.Restore.Consumed=true;
            results[i]=new(item,result);
            uncertain=result.State==Outcome.Unknown;
            canceled|=result.State==Outcome.NotStarted && token.IsCancellationRequested;
            progress?.Report(i+1);
        }
        long? after=DriveReading.Read(bin,Root);
        var afterUtc=DateTime.UtcNow;
        return new(Root,Policy,Restoring,results,afterUtc,before,after,canceled)
            { DeepScan=DeepScan,BeforeUtc=beforeUtc,AfterUtc=afterUtc };
    }

    private BinResult Apply(IRecycleBin bin, WorkItem item, CancellationToken token)
    {
        var file=item.File;
        static BinResult Skip(string reason)=>new(Outcome.Skipped,reason);
        if (file.Identity==null || !Scanner.Within(file.Path,Root) || !Scanner.Within(file.Path,file.Rule.Root))
            return Skip("無法確認原始檔案身分或範圍。");
        if (item.Restore!=null)
        {
            if (item.Restore.Consumed) return Skip("復原憑據已使用。");
        }
        else if (item.Proof is { } proof)
        {
            try
            {
                if (!confirmed || !ReferenceEquals(proof.File,file) ||
                    FileIdentity.Read(file.Rule.Root,directory:true) is not { } parent || !proof.Current(parent,token))
                    return Skip("項目身分、內容、排除範圍或核准條件已變動。");
            }
            catch(OperationCanceledException) when (token.IsCancellationRequested)
            {
                return new(Outcome.NotStarted,"已取消最後核對，尚未移動。");
            }
        }
        else
        {
            var now=DateTime.UtcNow;
            var finding=Revalidator.Observe(file,Root,now);
            if (finding.State!=FileState.Matched)
                return Skip(finding.State==FileState.Changed ? "檔案身分、大小或時間已變更。" : finding.Reason);
            var entry=new ReviewEntry(new CandidateRow(file,(_,_)=>{}),finding.State) { Observation=finding };
            var reason=CleanupPolicy.Classify(entry,excluded.Matches(file.Path)).SkipReason(Policy,now.AddDays(-Policy.Days));
            if (reason!=null) return Skip(reason);
        }
        if (token.IsCancellationRequested) return new(Outcome.NotStarted,"已取消。");
        return bin.Apply(item with { Confirmed=confirmed },token);
    }
}
