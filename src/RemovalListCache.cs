namespace LocalSweep;

// This in-process snapshot is for opening the list only. Never use it for
// authorization, dispatch, post-removal checks, CLI reports or residue safety.
internal sealed class RemovalListCache(TimeProvider clock)
{
    internal static RemovalListCache Shared { get; }=new(TimeProvider.System);
    internal sealed record Snapshot(RemovalCatalog Catalog,DateTimeOffset CapturedAt);
    private readonly object gate=new();
    private Snapshot? snapshot;
    private long generation,started;
    private DateTimeOffset lastSeen;

    internal long Invalidate()
    {
        lock(gate)
        {
            snapshot=null;
            return ++generation;
        }
    }

    internal Snapshot? Store(long scan,RemovalCatalog catalog)
    {
        lock(gate)
        {
            if(scan!=generation || catalog.Errors!=0 || catalog.AppxError!=null) return null;
            started=clock.GetTimestamp();
            lastSeen=clock.GetUtcNow();
            return snapshot=new(catalog,lastSeen);
        }
    }

    internal Snapshot? Read()
    {
        lock(gate)
        {
            if(snapshot==null) return null;
            var now=clock.GetUtcNow();
            var limit=TimeSpan.FromHours(24);
            if(now<lastSeen || now-snapshot.CapturedAt>=limit || clock.GetElapsedTime(started)>=limit)
                snapshot=null;
            lastSeen=now;
            return snapshot;
        }
    }
}
