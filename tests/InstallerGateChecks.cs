using System.Reflection;
using System.Text.Json;
using LocalSweep;
using Microsoft.Win32;

internal static class InstallerGateChecks
{
    private const string Code="{E06201DA-978F-458A-844A-21DE42E6BC89}";
    private static readonly AppEntry Entry=new(RegistryHive.LocalMachine,RegistryView.Registry64,Code,
        "Aster Editor","Aster Labs","3.0.0",WindowsInstaller:true);
    private static readonly RemovalItem Item=new(Entry.Name,"HKLM64/"+Code,Entry.Source,Entry.Version,
        Entry.Publisher,"",null,"MSI"){Registration=Entry,Command="private",QuietCommand="private-quiet"};
    private static readonly RemovalCatalog Original=new([Item]);
    private const BindingFlags Instance=BindingFlags.Instance|BindingFlags.NonPublic;

    // Leave the original dispatch path intact when running against a build without the probe.
    private static void Set(object target,string name,Delegate value) =>
        target.GetType().GetProperty(name,Instance)?.SetValue(target,value);

    private sealed class Clock : TimeProvider,ITimer
    {
        internal TimeSpan Elapsed;
        internal readonly List<TimeSpan> Delays=[];
        public override long TimestampFrequency=>TimeSpan.TicksPerSecond;
        public override long GetTimestamp()=>Elapsed.Ticks;
        public override ITimer CreateTimer(TimerCallback callback,object? state,TimeSpan dueTime,TimeSpan period)
        {
            if (Delays.Count>=300 || dueTime<=TimeSpan.Zero) throw new InvalidOperationException();
            Delays.Add(dueTime);
            Elapsed+=dueTime;
            callback(state);
            return this;
        }
        public bool Change(TimeSpan dueTime,TimeSpan period)=>throw new NotSupportedException();
        public void Dispose() { }
        public ValueTask DisposeAsync()=>ValueTask.CompletedTask;
    }

    private sealed class Scenario
    {
        internal readonly Clock Time=new();
        internal readonly List<string> Progress=[];
        internal readonly List<string> Events=[];
        internal RemovalCatalog Current=Original;
        internal AppPresence Product=AppPresence.Present;
        internal int Sent,Exit;
        internal readonly RemovalFlow Flow;

        internal Scenario(Func<Scenario,bool?> probe)
        {
            Flow=new((_,_)=>{Events.Add("read");return Sent==0 ? Current : new([]);},
                _=>{Events.Add("product");return Sent==0 ? Product : AppPresence.Missing;},
                (_,_)=>{Events.Add("launch");Sent++;return Task.FromResult(Exit);}){Clock=Time};
            Set(Flow,"InstallerBusy",(Func<bool?>)(()=>{Events.Add("probe");return probe(this);}));
            Set(Flow,"InstallerProgress",(Action<string>)Progress.Add);
        }
        internal Task<RemovalResult> Run(CancellationToken token=default) => Flow.RunAsync(Original,Item,true,token);
        internal bool Unsent(RemovalResult result) => !result.Removed && Sent==0 && Flow.Pending.IsEmpty &&
            result.Message.Contains("未送出");
    }

    internal static async Task Run(Action<string,bool> check)
    {
        check("R1.3 raw quiet command remains private",!JsonSerializer.Serialize(Original).Contains("private") &&
            !Item.Detail.Contains("private") && !Item.ToString().Contains("private"));
        var idle=new Scenario(_=>false);
        check("R1.3 immediate idle probes before identity and before launch without wait",
            (await idle.Run()).Removed && idle.Sent==1 && idle.Progress.Count==0 && idle.Time.Delays.Count==0 &&
            idle.Events.SequenceEqual(["probe","read","product","probe","launch","read","product"]));

        var delayed=new Scenario(s=>s.Time.Elapsed<TimeSpan.FromSeconds(4));
        var result=await delayed.Run();
        check("R1.3 busy to idle polls at 2 seconds, then rechecks and sends once",result.Removed &&
            delayed.Sent==1 && delayed.Time.Delays.SequenceEqual([TimeSpan.FromSeconds(2),TimeSpan.FromSeconds(2)]) &&
            delayed.Progress.Any(p=>p.Contains("等待") && p.Contains("取消")) &&
            delayed.Events.Take(7).SequenceEqual(["probe","probe","probe","read","product","probe","launch"]));

        using var stop=new CancellationTokenSource();
        var cancelled=new Scenario(s=>{if(s.Time.Delays.Count==1) stop.Cancel();return true;});
        result=await cancelled.Run(stop.Token);
        check("R1.3 cancelled wait performs no identity checks or dispatch",stop.IsCancellationRequested &&
            cancelled.Unsent(result) && cancelled.Events.All(e=>e=="probe"));
        var timeout=new Scenario(s=>s.Time.Elapsed<TimeSpan.FromMinutes(10));
        result=await timeout.Run();
        check("R1.3 busy until ten minutes fails closed even if idle at deadline",timeout.Unsent(result) &&
            timeout.Time.Elapsed==TimeSpan.FromMinutes(10) && timeout.Time.Delays.Count==300 &&
            result.Message.Contains("10") && timeout.Events.All(e=>e=="probe"));

        var unknown=new Scenario(_=>null);
        result=await unknown.Run();
        check("R1.3 unknown status refuses without waiting or reading",unknown.Unsent(result) &&
            unknown.Progress.Count==0 && unknown.Events.SequenceEqual(["probe"]));
        var stale=new Scenario(s=>{s.Current=new([Item with {Version="4.0"}]);return s.Time.Delays.Count==0;});
        result=await stale.Run();
        check("R1.3 changed registration during wait refuses before product check",stale.Unsent(result) &&
            stale.Time.Delays.Count==1 && !stale.Events.Contains("product"));
        var changed=new Scenario(s=>{s.Product=AppPresence.Unknown;return s.Time.Delays.Count==0;});
        result=await changed.Run();
        check("R1.3 changed product during wait refuses after fresh read",changed.Unsent(result) &&
            changed.Time.Delays.Count==1 && changed.Events.Contains("product"));
        var race=new Scenario(s=>s.Events.Contains("product"));
        result=await race.Run();
        check("R1.3 busy at launch boundary never reserves or sends",race.Unsent(result) &&
            race.Events.Contains("product") && race.Progress.Count==0);
        var late=new Scenario(_=>false){Exit=1618};
        result=await late.Run();
        var retry=await late.Run();
        check("R1.3 exit 1618 explicitly stops with pending retained and no retry",
            !result.Removed && !retry.Removed && result.Message.Contains("1618") && result.Message.Contains("忙碌") &&
            result.Message.Contains("重送") && late.Sent==1 && late.Flow.Pending.ContainsKey(Code));

        var invalid=new Scenario(_=>true);
        await invalid.Flow.RunAsync(Original,Item with {Name="changed"},true,default);
        await invalid.Flow.RunAsync(Original,Item,false,default);
        check("R1.3 no waits or dispatch without original identity and consent",invalid.Events.Count==0);
        foreach(bool? state in new bool?[]{false,true,null})
        {
            int sent=0,reserved=0;
            var list=new AppInventory([Entry]);
            var basic=new AppServices(_=>list,_=>Entry.Name,_=>sent++,RuleRoots.Current)
                {ReserveMsi=(_,_)=>{reserved++;return true;}};
            Set(basic,"InstallerBusy",(Func<bool?>)(()=>state));
            var dispatch=basic.Uninstall(list,Entry,true,default);
            check("R1.3 classic MSI "+(state?.ToString()??"unknown"),state==false ?
                dispatch==AppDispatch.Installer && sent==1 && reserved==1 :
                sent==0 && reserved==0 && dispatch.ToString()==(state==true ? "InstallerBusy" : "InstallerUnknown"));
        }

        foreach (string mode in new[]{"busy","cancel","lost"})
        {
            using var token=new CancellationTokenSource();
            int sent=0,acquired=0,released=0;
            var list=new AppInventory([Entry]);
            var basic=new AppServices(_=>list,_=>Entry.Name,_=>{sent++;throw new UnauthorizedAccessException();},
                RuleRoots.Current){ReserveMsi=(_,_)=>{acquired++;if(mode=="cancel") token.Cancel();return true;}};
            Set(basic,"InstallerBusy",(Func<bool?>)(()=>mode=="busy" && acquired>0));
            Set(basic,"ReleaseMsi",(Action<AppEntry>)(_=>released++));
            string disposition;
            try { disposition=basic.Uninstall(list,Entry,true,token.Token).ToString(); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { disposition="cancelled"; }
            check("R1.3 classic reservation after "+mode,acquired==1 && (mode=="lost" ?
                disposition=="Failed" && sent==1 && released==0 : sent==0 && released==1 &&
                disposition==(mode=="busy" ? "InstallerBusy" : "cancelled")));
        }

        var gate=typeof(RemovalFlow).Assembly.GetType("LocalSweep.InstallerGate");
        var interpret=gate?.GetMethod("Interpret",BindingFlags.Static|BindingFlags.NonPublic);
        bool? Interpret(uint state,uint controls,bool? mutex)=>(bool?)interpret?.Invoke(null,[state,controls,mutex]);
        check("R1.3 Windows Installer service, shutdown flag and existing mutex",
            Interpret(1,0,false)==false && Interpret(4,0,false)==false && Interpret(4,5,false)==true &&
            Interpret(4,0,true)==true && Interpret(2,0,false)==null && Interpret(3,0,false)==null &&
            Interpret(4,0,null)==null);
    }
}
