using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;

namespace LocalSweep;

internal sealed record StatusDrive(string Root,string? Format,long? TotalBytes,long? FreeBytes,bool System)
{
    public double? UsedPercent => TotalBytes>0 && FreeBytes>=0 && FreeBytes<=TotalBytes
        ? 100d*(TotalBytes-FreeBytes)/TotalBytes : null;
}

internal sealed record StatusPower(bool? Online,bool? Battery,int? Percent,bool? Charging,int? SecondsLeft);
internal sealed record StatusProcess(int Id,string Name,double? CpuPercent,long WorkingSetBytes);
internal sealed class CpuWatch(double threshold,TimeSpan duration)
{
    private Dictionary<(int Id,long Start),TimeSpan> high=[];
    internal string[] Check(IEnumerable<(int Id,long? Start,string Name,double? Cpu)> processes,TimeSpan now)
    {
        var alerts=new List<string>();
        var current=new Dictionary<(int,long),TimeSpan>();
        foreach(var p in processes)
        {
            if(p.Start is not long start || !(p.Cpu>threshold)) continue;
            var key=(p.Id,start);
            current[key]=high.GetValueOrDefault(key,now);
            if(now-current[key]>=duration)
                alerts.Add($"{p.Name} (PID {p.Id}) 持續高於 {threshold:N1}% CPU");
        }
        high=current;
        return alerts.ToArray();
    }
}
internal sealed record StatusNetwork(string Name,double? ReceiveBytesPerSecond,double? SendBytesPerSecond);
internal sealed record StatusSnapshot(DateTimeOffset CollectedAt,string Platform,long UptimeSeconds,
    double? CpuPercent,double?[] LogicalCpuPercent,long? TotalMemoryBytes,long? AvailableMemoryBytes,
    IReadOnlyList<StatusDrive> Drives,double? ReadBytesPerSecond,double? WriteBytesPerSecond,
    StatusPower Power,IReadOnlyList<StatusNetwork> Network,int? ProcessCount,
    IReadOnlyList<StatusProcess> Processes,IReadOnlyList<string> Warnings)
{
    // Rank both views from the same sample before discarding the other processes.
    public IReadOnlyList<StatusProcess> Processes { get; } = Processes.OrderByDescending(p=>p.CpuPercent)
        .ThenByDescending(p=>p.WorkingSetBytes).Take(5).ToArray();
    public StatusProcess? TopMemoryProcess { get; } = Processes.Where(p=>p.Id>0 && p.WorkingSetBytes>0)
        .MaxBy(p=>p.WorkingSetBytes);
    public string? MemoryDiagnosis => MemoryPercent>88 && TopMemoryProcess is { } leader
        ? $"記憶體用量偏高。取樣中工作集最大的是 {leader.Name}（PID {leader.Id}），佔 {leader.WorkingSetBytes/1048576d:N1} MiB。"
        : null;
    public double? MemoryPercent => TotalMemoryBytes>0 && AvailableMemoryBytes>=0 && AvailableMemoryBytes<=TotalMemoryBytes
        ? 100d*(TotalMemoryBytes-AvailableMemoryBytes)/TotalMemoryBytes : null;
    public int? HealthScore => StatusSampler.Score(CpuPercent,MemoryPercent,
        Drives.FirstOrDefault(d=>d.System)?.UsedPercent,ReadBytesPerSecond+WriteBytesPerSecond,UptimeSeconds);
    public string HealthBasis => "CPU、記憶體、系統磁碟用量、磁碟讀寫及開機時間，不含硬體壽命。";
}

internal static class StatusSampler
{
    private sealed record ProcessSample(int Id,string Name,long WorkingSet,long? Start,TimeSpan? Cpu);
    private sealed record Adapter(string Name,long Received,long Sent);

    // Keep the workload thresholds comparable to the Windows status monitor.
    // Never substitute a zero for an unavailable score input.
    internal static int? Score(double? cpu,double? memory,double? disk,double? ioBytes,long uptimeSeconds)
    {
        if (cpu is not (>=0 and <=100) || memory is not (>=0 and <=100) || disk is not (>=0 and <=100) ||
            ioBytes is not (>=0 and <double.PositiveInfinity) || uptimeSeconds<0) return null;
        static double Penalty(double value,int idle,int busy,double weight) =>
            value<=idle ? 0 : value>busy ? weight*(value-idle)/(100-idle) : weight*.5*(value-idle)/(busy-idle);
        return (int)Math.Clamp(100-Penalty(cpu.Value,50,85,30)-Penalty(memory.Value,70,88,25)-
            Penalty(disk.Value,80,93,20)-Math.Clamp((ioBytes.Value/1048576-50)/10,0,10)-
            (uptimeSeconds>14*86400 ? 3 : uptimeSeconds>7*86400 ? 1 : 0),0,100);
    }

    internal static Task<StatusSnapshot> SnapshotAsync(CancellationToken token) => Sample(token,null);
    internal static Task<StatusSnapshot> Sample(CancellationToken token,CpuWatch? watch) =>
        Task.Run(async () =>
        {
            var warnings=new HashSet<string>();
            var processes=Processes(warnings,token,out _);
            var adapters=Adapters(warnings,token);
            token.ThrowIfCancellationRequested();
            using var counters=new StatusCounters();
            var start=Stopwatch.GetTimestamp();
            await Task.Delay(500,token).ConfigureAwait(false);
            var (cpu,cores,read,write)=counters.Finish();
            var latest=Adapters(warnings,token);
            double networkSeconds=Stopwatch.GetElapsedTime(start).TotalSeconds;
            var network=latest.Select(pair=>
            {
                adapters.TryGetValue(pair.Key,out var prev);
                return new StatusNetwork(pair.Value.Name,Rate(prev?.Received,pair.Value.Received,networkSeconds),
                    Rate(prev?.Sent,pair.Value.Sent,networkSeconds));
            }).ToList();
            var fresh=Processes(warnings,token,out var count);
            double seconds=Stopwatch.GetElapsedTime(start).TotalSeconds;
            var measured=fresh.Values.Select(p=>
            {
                processes.TryGetValue(p.Id,out var old);
                var diff=old?.Start!=null && old.Start==p.Start ? p.Cpu-old.Cpu : null;
                double? use=diff>=TimeSpan.Zero ? 100*diff.Value.TotalSeconds/seconds : null;
                return new StatusProcess(p.Id,p.Name,use,p.WorkingSet);
            }).ToArray();
            if(watch!=null)
                warnings.UnionWith(watch.Check(measured.Select(p=>(p.Id,fresh[p.Id].Start,p.Name,p.CpuPercent)),
                    TimeSpan.FromMilliseconds(Environment.TickCount64)));
            var memory=StatusCounters.Memory();
            var power=StatusCounters.Power();
            var drives=Drives(warnings,token);
            if (cpu==null || cores.Any(value=>value==null)) warnings.Add("部分 CPU 計數器無法讀取");
            if (memory.Total==null) warnings.Add("無法讀取記憶體");
            if (power.Online==null) warnings.Add("電源來源不明");
            if (network.Count==0) warnings.Add("沒有可取樣的連線");
            if (read==null || write==null) warnings.Add("磁碟活動計數器無法讀取");
            if (measured.Length==0) warnings.Add("程序資料不足");
            token.ThrowIfCancellationRequested();
            return new StatusSnapshot(DateTimeOffset.Now,RuntimeInformation.OSDescription,Environment.TickCount64/1000,
                cpu,cores,memory.Total,memory.Available,drives,read,write,power,network,count,measured,warnings.ToArray());
        },token);

    internal static double? Rate(long? previous,long current,double seconds) =>
        previous>=0 && current>=previous && seconds>0 && double.IsFinite(seconds) ? (current-previous)/seconds : null;

    private static bool Unavailable(Exception ex) => ex is IOException or UnauthorizedAccessException or
        Win32Exception or InvalidOperationException or NotSupportedException or System.Security.SecurityException;

    internal static List<StatusDrive> Drives(HashSet<string> warnings,CancellationToken token)
    {
        var drives=new List<StatusDrive>();
        var system=Path.GetPathRoot(Environment.SystemDirectory);
        try
        {
            foreach (var drive in DriveInfo.GetDrives())
            {
                token.ThrowIfCancellationRequested();
                bool primary=drive.Name.Equals(system,StringComparison.OrdinalIgnoreCase);
                try
                {
                    if (drive.DriveType!=DriveType.Fixed) continue;
                    drives.Add(new(drive.Name,drive.DriveFormat,drive.TotalSize,drive.TotalFreeSpace,primary));
                }
                catch (Exception ex) when (Unavailable(ex))
                {
                    drives.Add(new(drive.Name,null,null,null,primary));
                    warnings.Add($"無法讀取 {drive.Name} 容量");
                }
            }
        }
        catch (Exception ex) when (Unavailable(ex)) { warnings.Add("無法列舉磁碟"); }
        if (!drives.Any(d=>d.System)) warnings.Add("缺少系統磁碟");
        return drives.OrderByDescending(d=>d.System).ToList();
    }

    private static Dictionary<string,Adapter> Adapters(HashSet<string> warnings,CancellationToken token)
    {
        var result=new Dictionary<string,Adapter>();
        try
        {
            foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
            {
                token.ThrowIfCancellationRequested();
                if (adapter.NetworkInterfaceType==NetworkInterfaceType.Loopback || adapter.OperationalStatus!=OperationalStatus.Up) continue;
                try
                {
                    var stats=adapter.GetIPStatistics();
                    result[adapter.Id]=new(adapter.Name,stats.BytesReceived,stats.BytesSent);
                }
                catch (Exception ex) when (Unavailable(ex)) { warnings.Add("部分網路介面無法讀取"); }
            }
        }
        catch (Exception ex) when (Unavailable(ex)) { warnings.Add("無法列舉網路介面"); }
        return result;
    }

    private static Dictionary<int,ProcessSample> Processes(HashSet<string> warnings,CancellationToken token,out int? count)
    {
        var result=new Dictionary<int,ProcessSample>();
        Process[] all;
        try { all=Process.GetProcesses(); }
        catch (Exception ex) when (Unavailable(ex)) { warnings.Add("無法列舉程序"); count=null; return result; }
        count=all.Length;
        try
        {
            foreach (var p in all)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    if (p.Id==0) continue;
                    var item=new ProcessSample(p.Id,p.ProcessName,p.WorkingSet64,null,null);
                    result[p.Id]=item;
                    result[p.Id]=item with { Start=p.StartTime.ToFileTimeUtc(),Cpu=p.TotalProcessorTime };
                }
                catch (Exception ex) when (Unavailable(ex)) { warnings.Add("程序排行略過無權限或已結束的取樣"); }
            }
        }
        finally { foreach (var p in all) p.Dispose(); }
        return result;
    }
}
