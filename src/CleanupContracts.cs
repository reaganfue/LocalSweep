namespace LocalSweep;

internal sealed class RecycleReceipt(byte[] itemId, string binPath, FileIdentity parent)
{
    internal byte[] ItemId { get; } = itemId;
    internal string BinPath { get; } = binPath;
    internal FileIdentity Parent { get; } = parent;
    internal Candidate? Original { get; init; }
    internal bool Consumed { get; set; }
}

internal enum Outcome { Recycled, Restored, Skipped, Failed, Unknown, NotStarted }

internal sealed record BinResult(Outcome State, string Note, RecycleReceipt? Receipt=null)
{
    internal static BinResult Uncertain(string note="無法確認結果，請檢查原路徑及資源回收筒。") =>
        new(Outcome.Unknown,note);
}

internal sealed record WorkItem(Candidate File, RecycleReceipt? Restore=null, string? ImpactNote=null)
{
    public string Name => System.IO.Path.GetFileName(File.Path);
    public string Amount => Units.Format(File.Size);
    internal bool Confirmed { get; init; }
    public string Detail => File.Rule.Category+"　·　"+(ImpactNote ?? File.Rule.Reason)+
        (Restore==null && File.Rule.Access==RuleAccess.Confirm ? "　·　需額外確認" : "");
}

// Read-only scanners never receive this capability. Tests supply only an in-memory implementation.
internal interface IRecycleBin
{
    BinResult Apply(WorkItem item, CancellationToken stop);
    long? FreeSpace(string root);
}
