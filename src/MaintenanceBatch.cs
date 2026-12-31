namespace LocalSweep;

// A plan contains only explicitly checked tasks from this window's current snapshot.
// Individual tasks retain all of the single-task checks, including elevation.
internal static class MaintenanceBatch
{
    internal static bool Allows(string id) => id is "startup" or "disk-health" or "windows-update" or "delivery"
        or "dism" or "dns" or "arp" or "optimize" or ['r','e','t','r','i','m','-',>= 'A' and <= 'Z'];

    internal static async Task RunAsync(MaintenanceItem[] selected,
        Func<MaintenanceItem,CancellationToken,Task<MaintenanceResult>> execute,
        Action<MaintenanceItem,MaintenanceResult> record,CancellationToken token)
    {
        var tasks=selected.ToArray();
        bool stopped=tasks.Any(i=>!Allows(i.Id)) || tasks.DistinctBy(i=>i.Id).Count()!=tasks.Length;
        foreach(var item in tasks)
        {
            if(stopped || token.IsCancellationRequested)
            {
                record(item,new(item.Id,"Blocked",null,"批次已停止，未送出此項。"));
                continue;
            }
            MaintenanceResult outcome;
            try
            {
                outcome=await execute(item,token);
                if(outcome.Id!=item.Id) throw new InvalidOperationException();
            }
            catch(Exception)
            {
                outcome=new(item.Id,"Unknown",null,"未取得對應結果，請先核對系統紀錄。");
            }
            record(item,outcome);
            stopped=outcome.State!="Completed";
        }
    }
}
