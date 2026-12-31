using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Globalization;
using System.Diagnostics;

namespace LocalSweep;

internal sealed record Invocation(string Command,bool Gui,string? Path,string? Output,bool System,bool Media,bool Debug,
    bool Shaders,bool Watch,TimeSpan Interval,double Threshold,TimeSpan Window,bool Alerts,int Limit)
{
    internal bool Diagnose {get;init;}
}
internal static class CommandRouter
{
    internal const int DefaultHistoryLimit=20;
    internal static bool TryHistoryLimit(string text,out int count) =>
        int.TryParse(text,NumberStyles.None,CultureInfo.InvariantCulture,out count) && count is >=1 and <=200;

    internal static object Envelope(string command,object result,object? diagnostics=null,string? coverage=null) =>
        string.IsNullOrEmpty(coverage) ? new {command,readOnly=true,result,diagnostics} :
            new {command,readOnly=true,result,diagnostics,coverage};
    internal static object UpdateReport(UpgradeOffer? available) =>
        new {installed=UpgradeClient.Current,available};
    internal static object RemovalInstructions() => new {product=UpgradeClient.Product,version=UpgradeClient.Current,
        action="移除安裝版請使用 remove --gui，僅交給 Windows。"};

    internal const string Usage="LocalSweep.exe clean|purge [path]|installer|uninstall|analyze [path]|optimize|status|history|update|remove [--dry-run] [--json] [--debug] [--out new.json] | [--gui]  ·  clean --system --game-media --gpu-shaders  ·  clean --whitelist  ·  purge --paths  ·  uninstall --list --rescan  ·  optimize --diagnose  ·  history --limit 20  ·  status --watch --interval 2s [--proc-cpu-threshold 100 --proc-cpu-window 5m --proc-cpu-alerts=false]  ·  --version";
    [DllImport("kernel32.dll")] private static extern bool AttachConsole(uint id);
    [DllImport("kernel32.dll")] private static extern nint GetStdHandle(int handle);
    [DllImport("kernel32.dll")] private static extern uint GetFileType(nint handle);
    [DllImport("kernel32.dll")] private static extern bool WriteFile(nint handle,byte[] buffer,uint size,out uint written,nint overlapped);
    private static double Number(string raw) =>
        double.TryParse(raw,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out var n) && double.IsFinite(n)
            ? n : throw new ArgumentException("數值格式錯誤。");
    private static TimeSpan Duration(string raw)
    {
        foreach(var (unit,factor) in new[]{("ms",0.001),("s",1d),("m",60d),("h",3600d)})
            if(raw.EndsWith(unit,StringComparison.Ordinal) && Number(raw[..^unit.Length])*factor is >=0.001 and <=86400)
                return TimeSpan.FromSeconds(Number(raw[..^unit.Length])*factor);
        throw new ArgumentException("期間應為 1ms 至 24h，例如 2s。");
    }
    internal static Invocation Parse(string[] args)
    {
        if(args.Length==0) throw new ArgumentException(Usage);
        var command=args[0].ToLowerInvariant() switch { "-h"=>"--help","-v"=>"--version",var c=>c };
        if(command is not ("clean" or "purge" or "installer" or "analyze" or "uninstall" or "optimize" or "status"
            or "history" or "update" or "remove" or "--help" or "--version")) throw new ArgumentException(Usage);
        if(args.Length==2 && args[1] is "--help" or "-h") return Parse(["--help"]);
        string? path=null, output=null;
        bool watch=false,shaders=false,alerts=true;
        var interval=TimeSpan.FromSeconds(1);
        var window=TimeSpan.FromMinutes(5);
        double threshold=100;
        int limit=DefaultHistoryLimit;
        bool gui=false, readOnly=false, system=false,media=false,debug=false;
        var seen=new HashSet<string>();
        for(int i=1;i<args.Length;i++)
        {
            string value=args[i];
            string? inline=null;
            if(value.StartsWith("--") && value.IndexOf('=') is int index && index>0)
            {
                inline=value[(index+1)..];
                value=value[..index];
                if(value is not ("--limit" or "--interval" or "--proc-cpu-threshold" or "--proc-cpu-window" or "--proc-cpu-alerts"))
                    throw new ArgumentException(Usage);
            }
            string Next()=>inline ?? (i+1<args.Length ? args[++i] : throw new ArgumentException(Usage));
            if (!seen.Add(value)) throw new ArgumentException("參數重複。");
            switch(value)
            {
                case "--diagnose" when command=="optimize": readOnly=true;break;
                case "--dry-run": case "--json": readOnly=true; break;
                case "--rescan" or "--list" when command=="uninstall": readOnly=true;break;
                case "--watch" when command=="status": watch=true;readOnly=true;break;
                case "--interval" when command=="status": interval=Duration(Next());break;
                case "--proc-cpu-window" when command=="status": window=Duration(Next());break;
                case "--proc-cpu-threshold" when command=="status": threshold=Number(Next());break;
                case "--proc-cpu-alerts" when command=="status":
                    alerts=inline switch {null or "true"=>true,"false"=>false,_=>throw new ArgumentException(Usage)};
                    break;
                case "--limit" when command=="history":
                    if(!TryHistoryLimit(Next(),out limit))
                        throw new ArgumentException("紀錄筆數應為 1 至 200。");
                    readOnly=true;break;
                case "--debug": debug=true;break;
                case "--gui": gui=true;break;
                case "--system" when command=="clean": system=true;break;
                case "--media" or "--game-media" when command=="clean": media=true;break;
                case "--gpu-shaders" when command=="clean": shaders=true;break;
                case "--paths" when command=="purge": gui=true;command="paths";break;
                case "--whitelist" when command=="clean": gui=true;command="whitelist";break;
                case "--out" when i+1<args.Length:
                    output=Path.GetFullPath(args[++i]);readOnly=true;break;
                default:
                    if (path!=null || command is not ("purge" or "analyze") || value.StartsWith('-') ||
                        !Path.IsPathFullyQualified(value)) throw new ArgumentException(Usage);
                    path=value;break;
            }
        }
        if ((!watch && seen.Any(s=>s=="--interval" || s.StartsWith("--proc-cpu-"))) || (watch && output!=null))
            throw new ArgumentException(Usage);
        if ((gui && (readOnly || system || media || shaders || debug || command.StartsWith('-'))) ||
            (path!=null && command=="paths")) throw new ArgumentException("不可混用 GUI 及唯讀報告參數。");
        return new(command,gui,path,output,system,media,debug,shaders,watch,interval,threshold,window,alerts,limit)
            {Diagnose=seen.Contains("--diagnose")};
    }

    internal static async Task<object> Report(Invocation request,LocalArchive store,CancellationToken token,
        Func<string[]>? defaultProjects=null,Func<string,CancellationToken,Task<MaintenanceResult>>? diagnosticRead=null,
        Action<string>? reportCoverage=null)
    {
        if(request.Gui) throw new InvalidOperationException("請由視窗啟動。");
        var cmd=request.Command;
        if(cmd=="--help") return new{Usage};
        if(cmd=="--version") return new{version=UpgradeClient.Current.ToString()};
        if(cmd=="status") return await StatusSampler.SnapshotAsync(token);
        if(cmd=="history") return store.History().Take(request.Limit).ToArray();
        if(cmd=="uninstall")
        {
            var rules=store.Warning==null ? Exclusions.Parse(store.Options.Exclusions,allowPatterns:true) : null;
            return await RemovalService.ListAsync(token,rules);
        }
        if(cmd=="optimize" && request.Diagnose) return await MaintenanceDiagnosis.RunAsync(token,diagnosticRead);
        if(cmd=="optimize") return MaintenanceService.Preview();
        if(cmd=="update") return UpdateReport(await UpgradeClient.CheckAsync(token));
        if(cmd=="remove") return RemovalInstructions();
        if(cmd=="analyze")
        {
            if(request.Path==null) return Volume.Read().ToArray();
            var result=await new Scanner().ScanAsync(request.Path,token);
            return result.Disk ?? throw new IOException(result.DiskError ?? "磁碟分析失敗。");
        }
        if(store.Warning!=null) throw new InvalidDataException(store.Warning);
        var excluded=Exclusions.Parse(store.Options.Exclusions,allowPatterns:true);
        int mode=cmd=="purge"?1:cmd=="installer"?2:0;
        string[] roots=mode!=1 ? [""] : request.Path!=null ? [request.Path] : store.Options.Projects;
        if(roots.Length==0) roots=(defaultProjects ?? ExtendedSearch.DefaultProjects)();
        var options=new ExtendedOptions(Shaders:request.Shaders){Excluded=excluded};
        if(mode==1)
        {
            var inventory=ProjectInventory.Read(roots,options,token);
            reportCoverage?.Invoke(inventory.Coverage);
            return inventory.Report();
        }
        return ExtendedSearch.Filter(roots.SelectMany(root=>ExtendedSearch.Find(mode,root,request.System,request.Media,token,options)),excluded)
            .Select(i=>new{i.Path,i.Category,i.Reason,i.Directory,i.Hold}).ToArray();
    }

    internal static async Task<int> Run(string[] args)
    {
        // A WinExe inherits handles when piped. Otherwise attach to the invoking terminal.
        if(!Console.IsOutputRedirected || Console.OpenStandardOutput()==Stream.Null)
            AttachConsole(uint.MaxValue);
        using var output=Console.OpenStandardOutput();
        async Task Emit(object body)
        {
            await JsonSerializer.SerializeAsync(output,body);
            await output.WriteAsync("\n"u8.ToArray());
            await output.FlushAsync();
        }
        try
        {
            var request=Parse(args);
            var store=new LocalArchive();
            store.Load();
            using var stop=new CancellationTokenSource(request.Watch ? Timeout.InfiniteTimeSpan : TimeSpan.FromMinutes(30));
            var started=Stopwatch.GetTimestamp();
            object? Diagnostics()=>request.Debug ? new {version=UpgradeClient.Current,at=DateTime.UtcNow,
                elapsedMs=Stopwatch.GetElapsedTime(started).TotalMilliseconds,os=RuntimeInformation.OSDescription,
                architecture=RuntimeInformation.ProcessArchitecture.ToString(),request.System,request.Media,request.Shaders,
                excluded=store.Options.Exclusions.Length,configurationWarning=store.Warning} : null;
            if(request.Watch)
            {
                var watch=request.Alerts ? new CpuWatch(request.Threshold,request.Window) : null;
                var handle=GetStdHandle(-11);
                if(handle==0 || handle==-1 || GetFileType(handle)==0) return 2;
                bool pipe=GetFileType(handle)==3;
                void Cancel(object? sender,ConsoleCancelEventArgs e) { e.Cancel=true; stop.Cancel(); }
                Console.CancelKeyPress+=Cancel;
                try
                {
                    while(!stop.IsCancellationRequested)
                    {
                        var tick=Stopwatch.GetTimestamp();
                        var sample=await StatusSampler.Sample(stop.Token,watch);
                        var row=Envelope("status",sample,Diagnostics());
                        if(pipe)
                        {
                            // Console streams ignore a broken pipe. An observer must stop when its reader closes.
                            byte[] line=Encoding.UTF8.GetBytes(JsonSerializer.Serialize(row)+"\n");
                            if(!WriteFile(handle,line,(uint)line.Length,out uint bytes,0) || bytes!=line.Length) return 0;
                        }
                        else await Emit(row);
                        var remaining=request.Interval-Stopwatch.GetElapsedTime(tick);
                        if(remaining>TimeSpan.Zero) await Task.Delay(remaining,stop.Token);
                    }
                }
                catch(OperationCanceledException) when(stop.IsCancellationRequested) { }
                finally { Console.CancelKeyPress-=Cancel; }
                return 0;
            }
            void CancelDiagnosis(object? sender,ConsoleCancelEventArgs e) { e.Cancel=true; stop.Cancel(); }
            if(request.Diagnose) Console.CancelKeyPress+=CancelDiagnosis;
            object report;
            string? coverage=null;
            try { report=await Task.Run(()=>Report(request,store,stop.Token,reportCoverage:value=>coverage=value),stop.Token); }
            finally { if(request.Diagnose) Console.CancelKeyPress-=CancelDiagnosis; }
            var response=Envelope(request.Command,report,Diagnostics(),coverage);
            if(request.Output!=null) LocalArchive.Export(request.Output,response);
            await Emit(response);
            return 0;
        }
        catch(Exception ex)
        {
            await Emit(new{error=ex.Message});
            return 2;
        }
    }
}
