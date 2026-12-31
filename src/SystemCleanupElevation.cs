using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32.SafeHandles;

namespace LocalSweep;

// Descriptive scan facts only. A ticket is never a ScopeProof or a recovery receipt.
internal sealed record SystemCleanupTarget(string Path,string Rule,string Root,FileIdentity Parent,
    FileIdentity Identity,long Size,DateTime Created,DateTime Modified,FileAttributes Attributes,string? Tree)
{
    internal bool Eligible(Exclusions excluded)
    {
        if(Identity.Index==0 || Parent.Index==0 || Parent.Volume!=Identity.Volume || Size<0 ||
            Rule is not {Length:>0 and <=128} || Created.Kind!=DateTimeKind.Utc || Modified.Kind!=DateTimeKind.Utc ||
            !Scanner.Old(Created,Modified,DateTime.UtcNow) ||
            (Attributes&(FileInventory.Skip|FileAttributes.ReadOnly))!=0 ||
            Attributes.HasFlag(FileAttributes.Directory)!=(Tree!=null) ||
            (Tree!=null && (Tree.Length!=64 || !Tree.All(char.IsAsciiHexDigit))) ||
            (Rule=="extra.ota")!=(Tree!=null)) return false;
        return Canonical(Path) && Canonical(Root) && Path.Length>Root.Length && Scanner.Within(Path,Root) &&
            !ProtectedPaths.IsSensitiveTree(Path) && !excluded.Matches(Path) &&
            !excluded.ContainsDescendant(Path,directory:Tree!=null) &&
            !ProtectedPaths.NoReadRoots.Any(p=>Scanner.Within(p,Path));
    }

    private static bool Canonical(string text)
    {
        if(text is not {Length:>3 and <=32767} || text.Any(c=>char.GetUnicodeCategory(c)==UnicodeCategory.Format)) return false;
        var one=new Exclusions();
        return one.Add(text)==null && one.Entries[0]==text;
    }
}

internal sealed record SystemCleanupRequest(Guid Ticket,SystemCleanupTarget Target,string[] Excluded,string[] NoRead);
internal sealed record SystemCleanupReply(Guid Ticket,SystemCleanupTarget Target,string State,long? RecycledBytes=null);

// One instance is shared by every real window for the lifetime of the parent.
internal sealed class SystemCleanupSession(
    Func<SystemCleanupRequest,Action,CancellationToken,Task<SystemCleanupReply>> send)
{
    internal static readonly SystemCleanupSession Current=new(SystemCleanupElevation.LaunchAsync);
    private int running;
    private volatile bool uncertain;
    internal bool Locked=>uncertain;

    internal async Task<string> RunAsync(SystemCleanupTarget target,Exclusions excluded,CancellationToken token)
    {
        if(Interlocked.CompareExchange(ref running,1,0)!=0) return "Blocked";
        bool permitted=false;
        string Indeterminate()
        {
            uncertain=true;
            return "Unknown";
        }
        try
        {
            if(uncertain || !target.Eligible(excluded)) return "Blocked";
            token.ThrowIfCancellationRequested();
            var request=new SystemCleanupRequest(Guid.NewGuid(),target,excluded.Entries,ProtectedPaths.NoReadRoots);
            var reply=await send(request,()=>
            {
                if(permitted) throw new InvalidOperationException();
                token.ThrowIfCancellationRequested();
                permitted=true;
            },token);
            if(reply.Ticket!=request.Ticket || reply.Target!=target) throw new InvalidDataException();
            if(!permitted)
                return reply.State=="Cancelled" && reply.RecycledBytes==null ? "Cancelled" : "Blocked";
            return reply.State switch
            {
                "Recycled" when reply.RecycledBytes==target.Size=>"Recycled",
                "Failed" when reply.RecycledBytes==null=>"Failed",
                _=>Indeterminate()
            };
        }
        catch(Exception ex)
        {
            if(permitted) return Indeterminate();
            return token.IsCancellationRequested || ex is Win32Exception {NativeErrorCode:1223} ? "Cancelled" : "Blocked";
        }
        finally { Volatile.Write(ref running,0); }
    }
}

internal static class SystemCleanupElevation
{
    internal const string Switch="--system-cleanup-one";
    internal const string Prefix="LocalSweep.SystemCleanup.";
    private const int MaxBytes=1024*1024;
    private static readonly JsonSerializerOptions Wire=new()
    {
        MaxDepth=8,AllowDuplicateProperties=false,RespectNullableAnnotations=true,
        RespectRequiredConstructorParameters=true,UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow
    };

    internal static (int Parent,Guid Ticket)? Parse(string[] args) =>
        args is [Switch,var pid,var key] && int.TryParse(pid,NumberStyles.None,CultureInfo.InvariantCulture,out int parent) &&
        parent>0 && parent!=Environment.ProcessId && Guid.TryParseExact(key,"N",out var ticket) && ticket!=Guid.Empty ?
            (parent,ticket) : null;

    internal static ProcessStartInfo LaunchInfo(string exe,Guid ticket)
    {
        if(ticket==Guid.Empty || !Path.IsPathFullyQualified(exe) ||
            !Path.GetFileName(exe).Equals("LocalSweep.exe",StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException();
        return new(exe)
        {
            UseShellExecute=true,Verb="runas",WorkingDirectory=Environment.SystemDirectory,
            ArgumentList={Switch,Environment.ProcessId.ToString(CultureInfo.InvariantCulture),ticket.ToString("N")}
        };
    }

    [DllImport("kernel32.dll")]
    private static extern SafeProcessHandle OpenProcess(uint access,bool inherit,uint pid);
    [DllImport("advapi32.dll")]
    private static extern bool OpenProcessToken(SafeProcessHandle process,uint access,out SafeAccessTokenHandle token);
    [DllImport("advapi32.dll")]
    private static extern bool GetTokenInformation(SafeAccessTokenHandle token,int kind,IntPtr buffer,int length,out int required);

    internal static bool SamePeer(int expected,uint actual,string? selfSid,string? peerSid) =>
        expected>0 && expected==actual && !string.IsNullOrEmpty(selfSid) && selfSid==peerSid;

    internal static bool SameUser(Process expected,uint actual)
    {
        if(expected.Id!=actual || expected.HasExited) return false;
        using var process=OpenProcess(0x1000,false,actual); // PROCESS_QUERY_LIMITED_INFORMATION
        if(process.IsInvalid || !OpenProcessToken(process,8,out var token)) return false; // TOKEN_QUERY
        using(token)
        using(var self=WindowsIdentity.GetCurrent())
        {
            // TOKEN_USER starts with the pointer to the SID, followed by attributes.
            const int size=256;
            var buffer=Marshal.AllocHGlobal(size);
            try
            {
                return GetTokenInformation(token,1,buffer,size,out _) &&
                    SamePeer(expected.Id,actual,self.User?.Value,new SecurityIdentifier(Marshal.ReadIntPtr(buffer)).Value) &&
                    !expected.HasExited;
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
    }

    internal static async Task WriteAsync<T>(Stream pipe,T value,CancellationToken token)
    {
        var payload=JsonSerializer.SerializeToUtf8Bytes(value,Wire);
        if(payload.Length is <=0 or >MaxBytes) throw new InvalidDataException();
        await pipe.WriteAsync(BitConverter.GetBytes(payload.Length),token);
        await pipe.WriteAsync(payload,token);
    }

    internal static async Task<T> ReadAsync<T>(Stream pipe,CancellationToken token) where T:class
    {
        byte[] length=new byte[4];
        await pipe.ReadExactlyAsync(length,token);
        int count=BitConverter.ToInt32(length);
        if(count is <=0 or >MaxBytes) throw new InvalidDataException();
        byte[] payload=new byte[count];
        await pipe.ReadExactlyAsync(payload,token);
        return JsonSerializer.Deserialize<T>(payload,Wire) ?? throw new InvalidDataException();
    }

    internal static async Task<SystemCleanupReply> LaunchAsync(SystemCleanupRequest request,Action permit,CancellationToken token)
    {
        var info=LaunchInfo(Environment.ProcessPath!,request.Ticket);
        using var pipe=MaintenanceElevation.Open(request.Ticket,true);
        using var child=await Task.Run(()=>Process.Start(info),token).ConfigureAwait(false) ?? throw new IOException();
        using var wait=CancellationTokenSource.CreateLinkedTokenSource(token);
        wait.CancelAfter(TimeSpan.FromSeconds(30));
        var ready=pipe.WaitForConnectionAsync(wait.Token);
        var exited=child.WaitForExitAsync(wait.Token);
        if(await Task.WhenAny(ready,exited).ConfigureAwait(false)!=ready && !ready.IsCompletedSuccessfully)
            throw new IOException();
        await ready.ConfigureAwait(false);
        wait.Cancel();
        if(!MaintenanceElevation.GetNamedPipeClientProcessId(pipe.SafePipeHandle,out uint peer) || !SameUser(child,peer))
            throw new InvalidDataException();
        return await ExchangeAsync(pipe,request,permit,token).ConfigureAwait(false);
    }

    internal static async Task<SystemCleanupReply> ExchangeAsync(Stream pipe,SystemCleanupRequest request,
        Action permit,CancellationToken token)
    {
        await WriteAsync(pipe,request,token);
        var first=await ReadAsync<SystemCleanupReply>(pipe,token);
        if(first.Ticket!=request.Ticket || first.Target!=request.Target || first.RecycledBytes!=null)
            throw new InvalidDataException();
        if(first.State is "Blocked" or "Cancelled") return first;
        if(first.State!="Ready") throw new InvalidDataException();
        token.ThrowIfCancellationRequested();
        // A cancelled or failed write may still have reached the helper.
        permit();
        await pipe.WriteAsync(new byte[]{1},token);
        return await ReadAsync<SystemCleanupReply>(pipe,token);
    }

    // The child is single use. Apply all session no-read paths before opening
    // settings, consulting known folders or looking at the requested item.
    internal static CleanupExecution? Prepare(SystemCleanupRequest request,Guid ticket,bool administrator,
        Func<RuleRoots> roots,Func<string[]> saved,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(!administrator || ticket==Guid.Empty || ticket!=request.Ticket) return null;
        foreach(string path in Exclusions.Parse(request.NoRead,allowPatterns:false,requireCanonicalOrder:true).Entries)
            if(!ProtectedPaths.NoRead(path) && ProtectedPaths.AddNoRead(path)!=null) return null;
        var excluded=Exclusions.Parse(request.Excluded,allowPatterns:true,requireCanonicalOrder:true);
        if(!request.Target.Eligible(excluded)) return null;
        // A narrow pattern can match the text of a broader one. Merge by key only.
        excluded.Include(Exclusions.Parse(saved(),allowPatterns:true));
        if(!request.Target.Eligible(excluded)) return null;
        var proof=ExtendedRules.RevalidateSystem(request.Target,roots(),excluded,administrator,token);
        return proof==null ? null : CleanupExecution.Reviewed([proof]);
    }

    private static string[] SavedExclusions()
    {
        var archive=new LocalArchive();
        if(ProtectedPaths.NoRead(archive.Root) ||
            ProtectedPaths.NoReadRoots.Any(p=>Scanner.Within(p,archive.Root))) throw new InvalidDataException();
        archive.Load();
        return archive.Warning==null ? archive.Options.Exclusions : throw new InvalidDataException();
    }

    internal static bool Confirm(CleanupExecution order,Func<bool> connected,Action<ConfirmWindow>? shown=null)
    {
        if(!connected() || order.Items.Count!=1 || order.ExtraCount!=1 || order.Restoring) return false;
        var window=new ConfirmWindow(order)
        {
            ShowInTaskbar=true,WindowStartupLocation=WindowStartupLocation.CenterScreen
        };
        window.Title=window.TitleText.Text="管理員確認回收此項";
        window.Description.Text="僅授權下列這一項。下次需重新掃描與授權。";
        window.Warning.Text="只移至 Windows 資源回收筒，仍可能占用空間。如詢問永久刪除請取消。"+
            "主視窗沒有復原憑據，復原請直接到 Windows 資源回收筒核對。";
        window.Loaded+=(_,_)=>shown?.Invoke(window);
        var timer=new DispatcherTimer {Interval=TimeSpan.FromMilliseconds(250)};
        timer.Tick+=(_,_)=>{ if(!connected()) window.DialogResult=false; };
        timer.Start();
        try {return window.ShowDialog()==true && connected();}
        finally {timer.Stop();}
    }

    internal static SystemCleanupReply Result(SystemCleanupRequest request,ExecutionReport report)
    {
        var target=request.Target;
        SystemCleanupReply Unknown()=>new(request.Ticket,target,"Unknown");
        if(report.Restoring || report.Rows is not [var row] || row.Item.Proof is not {} proof ||
            !ReferenceEquals(proof.File,row.Item.File) || !proof.MatchesSystemItem(target)) return Unknown();
        if(row.Result.State is Outcome.Skipped or Outcome.Failed or Outcome.NotStarted && row.Result.Receipt==null)
            return new(request.Ticket,target,"Failed");
        // WindowsRecycleBin already verified the Shell callback, source absence
        // and recycled object. Only report the count for that exact live receipt.
        if(row.Result.State!=Outcome.Recycled ||
            row.Result.Receipt is not {Consumed:false,ItemId.Length:>0} receipt ||
            !ReferenceEquals(receipt.Original,proof.File) || receipt.Parent!=target.Parent ||
            !receipt.BinPath.StartsWith(target.Path[..3]+@"$Recycle.Bin\",StringComparison.OrdinalIgnoreCase) ||
            !Path.GetFileName(receipt.BinPath).StartsWith("$R",StringComparison.OrdinalIgnoreCase)) return Unknown();
        return new(request.Ticket,target,"Recycled",target.Size);
    }

    internal static async Task<int> RunOnceAsync(string[] args)
    {
        if(Parse(args) is not {} command || !ExtendedRules.Administrator()) return 2;
        using var owner=Process.GetProcessById(command.Parent);
        if(owner.MainModule?.FileName is not {} exe ||
            !exe.Equals(Environment.ProcessPath,StringComparison.OrdinalIgnoreCase)) return 2;
        using var pipe=MaintenanceElevation.Client(command.Ticket,true);
        using var limit=new CancellationTokenSource(TimeSpan.FromMinutes(5));
        await pipe.ConnectAsync(10000,limit.Token);
        if(!MaintenanceElevation.GetNamedPipeServerProcessId(pipe.SafePipeHandle,out uint peer) || !SameUser(owner,peer))
            return 2;
        bool Connected()=>!limit.IsCancellationRequested && !owner.HasExited &&
            MaintenanceElevation.PeekNamedPipe(pipe.SafePipeHandle,IntPtr.Zero,0,IntPtr.Zero,out uint n,IntPtr.Zero) && n==0;
        var request=await ReadAsync<SystemCleanupRequest>(pipe,limit.Token);
        if(request.Ticket!=command.Ticket) return 2;
        var order=await Task.Run(()=>Prepare(request,command.Ticket,ExtendedRules.Administrator(),
            ()=>RuleRoots.Current,SavedExclusions,limit.Token),limit.Token);
        var ready=order!=null && Confirm(order,Connected);
        await WriteAsync(pipe,new SystemCleanupReply(command.Ticket,request.Target,
            ready ? "Ready" : order==null ? "Blocked" : "Cancelled"),limit.Token);
        if(!ready) return 0;
        var permit=new byte[1];
        await pipe.ReadExactlyAsync(permit,limit.Token);
        if(permit[0]!=1 || !Connected()) return 2;
        limit.CancelAfter(TimeSpan.FromMinutes(30));
        // Recheck the original scope, settings and identity after the human pause.
        // Never replace the proof that the user saw with a later snapshot.
        var fresh=await Task.Run(()=>Prepare(request,command.Ticket,ExtendedRules.Administrator(),
            ()=>RuleRoots.Current,SavedExclusions,limit.Token),limit.Token);
        var reply=fresh==null ? new SystemCleanupReply(request.Ticket,request.Target,"Failed") :
            Result(request,await order!.RunAsync(new WindowsRecycleBin(),null,limit.Token));
        await WriteAsync(pipe,reply,limit.Token);
        return 0;
    }
}
