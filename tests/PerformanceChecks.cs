using System.Diagnostics;
using LocalSweep;

internal static class PerformanceChecks
{
    internal static void Run(Action<string,bool> check)
    {
        const int count=50000;
        var files=Enumerable.Range(0,count).Select(i=>new IndexedFile(
            $@"C:\Set {i%97:D2}\中文　\item-{i:D5}.bin",i*7919L%1024,DateTime.UnixEpoch)).ToArray();
        (long Min,string Query)[] filters=[(0,""),(1,"set"),(512,".bin"),(1023,""),(0,"中文　"),
            (0,"中文 "), (256,"iTeM-1"), (1024,""), (0,"")];

        // The pre-index query is the control. Include construction in both measurements.
        IndexedFile[][] Control() => filters.Select(q=>files.Where(f=>f.Size>=q.Min &&
            f.Path.Contains(q.Query,StringComparison.OrdinalIgnoreCase)).OrderByDescending(f=>f.Size)
            .ThenBy(f=>f.Path,StringComparer.OrdinalIgnoreCase).ToArray()).ToArray();
        IndexedFile[][] Filter()
        {
            var index=new SizeIndex(files);
            return filters.Select(q=>index.Large(q.Min,q.Query)).ToArray();
        }
        static (IndexedFile[][] Rows,long Allocated) Measure(string name,Func<IndexedFile[][]> run)
        {
            var timer=Stopwatch.StartNew();
            long start=GC.GetAllocatedBytesForCurrentThread();
            var rows=run();
            long bytes=GC.GetAllocatedBytesForCurrentThread()-start;
            timer.Stop();
            Console.WriteLine($"PERF {name} 50000 rows, 9 queries: {timer.Elapsed.TotalMilliseconds:F2} ms, {bytes} B");
            return (rows,bytes);
        }
        _=Control();
        _=Filter();
        var before=Measure("control",Control);
        var after=Measure("index",Filter);
        check("PERF full result, case, blanks, exact threshold, zero and deterministic path ties",
            before.Rows.Zip(after.Rows).All(pair=>pair.First.SequenceEqual(pair.Second)) &&
            after.Rows[0].Length==count && after.Rows[3].All(f=>f.Size==1023) &&
            after.Rows[4].Length==count && after.Rows[5].Length==0 && after.Rows[7].Length==0);
        check("PERF repeated filtering allocates less than sorting each response",after.Allocated<before.Allocated);
        var index=new SizeIndex(files);
        _=index.Large(0,"");
        long start=GC.GetAllocatedBytesForCurrentThread();
        var copy=files.ToArray();
        long copyBytes=GC.GetAllocatedBytesForCurrentThread()-start;
        start=GC.GetAllocatedBytesForCurrentThread();
        var reset=index.Large(0,"");
        long resetBytes=GC.GetAllocatedBytesForCurrentThread()-start;
        GC.KeepAlive(copy);
        Console.WriteLine($"PERF clearing search: {resetBytes} B, one result array: {copyBytes} B");
        check("PERF clearing search needs only the returned array, no new sort keys",
            reset.Length==count && resetBytes<=copyBytes);
        reset[0]=files[0];
        check("PERF a returned array cannot mutate subsequent results",
            index.Large(0,"").SequenceEqual(before.Rows[0]));
        var canceled=new CancellationToken(true);
        bool Stopped(string query)
        {
            try { index.Large(0,query,canceled); }
            catch (OperationCanceledException ex) when (ex.CancellationToken==canceled) { return true; }
            return false;
        }
        check("PERF cancellation discards both path search and reset",
            Stopped("item") && Stopped(""));
    }
}
