using System.Runtime.InteropServices;

namespace LocalSweep;

internal sealed class StatusCounters : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct CounterValue
    {
        public uint Status;
        public double Value;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryState
    {
        public uint Length, Load;
        public ulong Total, Available, PageTotal, PageAvailable, VirtualTotal, VirtualAvailable, Extended;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerState
    {
        public byte Source, Flag, Percent, Saver;
        public int SecondsLeft, FullSeconds;
    }

    [DllImport("kernel32.dll")] private static extern bool GlobalMemoryStatusEx(ref MemoryState state);
    [DllImport("kernel32.dll")] private static extern bool GetSystemPowerStatus(out PowerState state);
    [DllImport("kernel32.dll")] private static extern bool GetSystemTimes(out long idle,out long kernel,out long user);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("pdh.dll",CharSet=CharSet.Unicode)] private static extern uint PdhOpenQuery(string? source,nint data,out nint query);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("pdh.dll",CharSet=CharSet.Unicode)] private static extern uint PdhAddEnglishCounter(nint query,string path,nint data,out nint counter);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("pdh.dll")] private static extern uint PdhCollectQueryData(nint query);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("pdh.dll")] private static extern uint PdhGetFormattedCounterValue(nint counter,uint format,nint type,out CounterValue value);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("pdh.dll")] private static extern uint PdhCloseQuery(nint query);

    private nint query;
    private readonly nint read, write, total;
    private readonly nint[] cores = new nint[Environment.ProcessorCount];
    private bool primed;
    private readonly long idleStart, totalStart;

    internal StatusCounters()
    {
        if (GetSystemTimes(out idleStart,out var kernel,out var user)) totalStart=kernel+user;
        if (PdhOpenQuery(null,0,out query)!=0) { query=0; return; }
        read=Add(@"\PhysicalDisk(_Total)\Disk Read Bytes/sec");
        write=Add(@"\PhysicalDisk(_Total)\Disk Write Bytes/sec");
        total=Add(@"\Processor(_Total)\% Processor Time");
        for (int i=0;i<cores.Length;i++) cores[i]=Add($@"\Processor({i})\% Processor Time");
        primed=PdhCollectQueryData(query)==0;
    }

    private nint Add(string path) => PdhAddEnglishCounter(query,path,0,out var handle)==0 ? handle : 0;

    private double? Read(nint counter) =>
        primed && counter!=0 && PdhGetFormattedCounterValue(counter,0x200,0,out var sample)==0 &&
        sample.Status is 0 or 1 && double.IsFinite(sample.Value) && sample.Value>=0 ? sample.Value : null;

    internal (double? Cpu,double?[] Cores,double? Read,double? Write) Finish()
    {
        primed=primed && PdhCollectQueryData(query)==0;
        var cpu=Read(total);
        if (cpu==null && totalStart>0 && GetSystemTimes(out var idle,out var kernel,out var user))
        {
            long elapsed=kernel+user-totalStart, unused=idle-idleStart;
            if (elapsed>0 && unused>=0 && unused<=elapsed) cpu=100d*(elapsed-unused)/elapsed;
        }
        return (cpu,cores.Select(Read).ToArray(),Read(read),Read(write));
    }

    internal static (long? Total,long? Available) Memory()
    {
        var state=new MemoryState { Length=(uint)Marshal.SizeOf<MemoryState>() };
        return GlobalMemoryStatusEx(ref state) && state.Total is >0 and <=long.MaxValue && state.Available<=state.Total
            ? ((long)state.Total,(long)state.Available) : (null,null);
    }

    internal static StatusPower Power()
    {
        if (!GetSystemPowerStatus(out var state)) return new(null,null,null,null,null);
        bool? battery=state.Flag==255 ? null : (state.Flag & 128)==0;
        return new(state.Source switch { 0=>false, 1=>true, _=>(bool?)null },battery,
            battery==true && state.Percent<=100 ? state.Percent : null,
            battery==true ? (state.Flag & 8)!=0 : null,
            battery==true && state.SecondsLeft>=0 ? state.SecondsLeft : null);
    }

    public void Dispose()
    {
        if (query!=0) PdhCloseQuery(query);
        query=0;
    }
}
