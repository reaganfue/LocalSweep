using System.Diagnostics;

namespace LocalSweep;

// The worker reads immutable file snapshots. Only the window publishes a finished batch.
public sealed class DryRunService
{
    private readonly string root;
    private readonly ReviewSummary source;
    private readonly Exclusions excluded;

    internal DryRunService(string root, ReviewSummary source, Exclusions excluded)
    {
        this.root=root;
        this.source=source;
        this.excluded=excluded;
    }

    public Task<DryRunResult> RunAsync(IProgress<int>? progress, CancellationToken token) =>
        Task.Run(()=>Run(progress,token),token);

    private DryRunResult Run(IProgress<int>? progress, CancellationToken token)
    {
        var now=DateTime.UtcNow;
        var entries=(ReviewEntry[])source.Entries.Clone();
        var timer=Stopwatch.StartNew();
        for (int pass=0;pass<2;pass++)
        {
            var usage=new UsageGuard();
            for (int i=0;i<entries.Length;i++)
            {
                token.ThrowIfCancellationRequested();
                var row=entries[i];
                // An earlier failure cannot be erased by the file reappearing in pass two.
                if (pass==0 || row.State==FileState.Matched)
                {
                    var file=row.Row.File;
                    var finding=excluded.Matches(file.Path)
                        ? new Finding(file,FileState.Skipped,null,false,"此路徑已排除。")
                        : Revalidator.Observe(file,root,now,usage);
                    entries[i]=row with {State=finding.State,Observation=finding};
                }
                if (timer.ElapsedMilliseconds>=100 || i+1==entries.Length)
                {
                    progress?.Report(pass*entries.Length+i+1);
                    timer.Restart();
                }
            }
        }
        token.ThrowIfCancellationRequested();
        var verified=new ReviewSummary(entries,DateTime.UtcNow);
        var plan=new CleanupPlan(verified,excluded,now,true,token);
        token.ThrowIfCancellationRequested();
        return new(root,source,verified,plan);
    }
}

public sealed class DryRunResult
{
    internal DryRunResult(string root, ReviewSummary source, ReviewSummary verified, CleanupPlan plan)
    {
        Root=root;
        Source=source;
        Verified=verified;
        Plan=plan;
    }
    internal string Root { get; }
    internal ReviewSummary Source { get; }
    internal ReviewSummary Verified { get; }
    public CleanupPlan Plan { get; }
}

public sealed partial class ReviewModel
{
    public CleanupPlan? LastSimulation { get; private set; }
    internal string? SimulationRoot { get; private set; }
    internal Exclusions CopyExclusions() => exclusions.Copy();

    public DryRunService PrepareDryRun(string scope) => new(scope,CurrentReview,exclusions.Copy());

    public bool TryPublish(DryRunResult result, string scope, CancellationToken token)
    {
        if (token.IsCancellationRequested || result.Root!=scope || pending!=null ||
            result.Source!=CurrentReview || result.Source.Entries.Length==0) return false;
        summary=result.Verified;
        LastSimulation=result.Plan;
        SimulationRoot=scope;
        return true;
    }
}
