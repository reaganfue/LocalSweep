using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Win32.SafeHandles;

namespace LocalSweep;

// One instance, one identified peer, one consent and one result. No commands,
// scripts, file paths or permissions are accepted from the command line.
internal static class MaintenanceElevation
{
    internal const string Switch="--maintenance-one";
    private const string Prefix="LocalSweep.Maintenance.";
    private const int MaxBytes=16384;
    internal sealed record Request(string Id,string? Volume,int Parent,Guid Ticket);

    [DllImport("kernel32.dll")]
    internal static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe,out uint id);
    [DllImport("kernel32.dll")]
    internal static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe,out uint id);
    [DllImport("kernel32.dll")]
    internal static extern bool PeekNamedPipe(SafePipeHandle pipe,IntPtr buffer,uint size,IntPtr read,
        out uint available,IntPtr remaining);

    private static bool Disk(string id) => id is "optimize" or ['r','e','t','r','i','m','-',>= 'A' and <= 'Z'];
    private static string VolumeName(Guid id) => @"\\?\Volume"+id.ToString("B")+@"\";
    private static string? Encode(string? volume) =>
        volume is {Length:49} && Guid.TryParseExact(volume.AsSpan(10,38),"B",out var id) &&
        id!=Guid.Empty && VolumeName(id).Equals(volume,StringComparison.OrdinalIgnoreCase) ? id.ToString("N") : null;

    internal static bool Supports(MaintenanceItem item) => item.Admin && (Disk(item.Id) ?
        item.NeedsPower && Encode(item.Volume)!=null :
        ((item.Id is "dism" or "dns" or "arp" or "sfc") || item.Id==DeliveryCache.Id && item.Changes) &&
        item.Volume==null && !item.NeedsPower);

    internal static Request? Parse(string[] args)
    {
        if (args is not [Switch,var id,var volume,var pid,var key] ||
            !int.TryParse(pid,NumberStyles.None,CultureInfo.InvariantCulture,out int parent) || parent<=0 ||
            !Guid.TryParseExact(key,"N",out var ticket) || ticket==Guid.Empty) return null;
        if (Disk(id))
            return Guid.TryParseExact(volume,"N",out var disk) && disk!=Guid.Empty ?
                new(id,VolumeName(disk),parent,ticket) : null;
        return (id is "dism" or "dns" or "arp" or "sfc" or DeliveryCache.Id) && volume=="-" ? new(id,null,parent,ticket) : null;
    }

    internal static ProcessStartInfo LaunchInfo(string exe,MaintenanceItem item,Guid ticket)
    {
        if (!Supports(item) || !Path.IsPathFullyQualified(exe) ||
            !Path.GetFileName(exe).Equals("LocalSweep.exe",StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException();
        return new(exe)
        {
            UseShellExecute=true,Verb="runas",WorkingDirectory=Environment.SystemDirectory,
            ArgumentList={Switch,item.Id,Encode(item.Volume) ?? "-",Environment.ProcessId.ToString(CultureInfo.InvariantCulture),ticket.ToString("N")}
        };
    }

    internal static NamedPipeServerStream Open(Guid ticket,bool systemCleanup=false)
    {
        using var user=WindowsIdentity.GetCurrent();
        var acl=new PipeSecurity();
        acl.AddAccessRule(new(new SecurityIdentifier(WellKnownSidType.NetworkSid,null),PipeAccessRights.FullControl,AccessControlType.Deny));
        acl.AddAccessRule(new(user.User!,PipeAccessRights.FullControl,AccessControlType.Allow));
        if(!systemCleanup)
            acl.AddAccessRule(new(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid,null),
                PipeAccessRights.ReadWrite|PipeAccessRights.CreateNewInstance|PipeAccessRights.Synchronize,AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create((systemCleanup ? SystemCleanupElevation.Prefix : Prefix)+ticket.ToString("N"),PipeDirection.InOut,1,
            PipeTransmissionMode.Byte,PipeOptions.Asynchronous|PipeOptions.FirstPipeInstance,4096,4096,acl);
    }

    internal static NamedPipeClientStream Client(Guid ticket,bool systemCleanup=false) =>
        new(".",(systemCleanup ? SystemCleanupElevation.Prefix : Prefix)+ticket.ToString("N"),
        PipeDirection.InOut,PipeOptions.Asynchronous,TokenImpersonationLevel.Anonymous);

    internal static async Task<MaintenanceResult> RequestAsync(MaintenanceItem item,CancellationToken token)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            var ticket=Guid.NewGuid();
            var start=LaunchInfo(Environment.ProcessPath!,item,ticket);
            using var channel=Open(ticket);
            using var child=await Task.Run(()=>Process.Start(start),token).ConfigureAwait(false);
            if (child==null) throw new InvalidOperationException();
            using var wait=CancellationTokenSource.CreateLinkedTokenSource(token);
            wait.CancelAfter(TimeSpan.FromSeconds(30));
            var ready=channel.WaitForConnectionAsync(wait.Token);
            var exited=child.WaitForExitAsync(wait.Token);
            if (await Task.WhenAny(ready,exited).ConfigureAwait(false)!=ready && !ready.IsCompletedSuccessfully)
                throw new IOException();
            await ready.ConfigureAwait(false);
            wait.Cancel();
            return await ReceiveAsync(channel,child.Id,item.Id,token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is Win32Exception {NativeErrorCode:1223} || token.IsCancellationRequested)
        {
            return new(item.Id,"Cancelled",null,"已取消授權，沒有執行。");
        }
        catch (Exception)
        {
            return new(item.Id,"Blocked",null,"無法建立這一項的管理員連線，未送出工作。請確認從 LocalSweep.exe 啟動。");
        }
    }

    private static async Task<byte> Signal(Stream stream,CancellationToken token)
    {
        byte[] data=new byte[1];
        await stream.ReadExactlyAsync(data,token).ConfigureAwait(false);
        return data[0];
    }

    internal static async Task<MaintenanceResult> ReceiveAsync(NamedPipeServerStream pipe,int child,string id,CancellationToken token)
    {
        bool authorized=false;
        try
        {
            if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle,out var peer) || peer!=child)
                throw new InvalidDataException();
            using var limit=CancellationTokenSource.CreateLinkedTokenSource(token);
            limit.CancelAfter(TimeSpan.FromMinutes(5));
            byte ready=await Signal(pipe,limit.Token).ConfigureAwait(false);
            if (ready==1)
            {
                limit.Token.ThrowIfCancellationRequested();
                // After the first possible write of the permit, losing the pipe
                // can no longer prove that the operation did not start.
                authorized=true;
                await pipe.WriteAsync(new byte[]{1},limit.Token).ConfigureAwait(false);
                limit.CancelAfter(TimeSpan.FromMinutes(125));
            }
            else if (ready!=0) throw new InvalidDataException();
            var size=new byte[4];
            await pipe.ReadExactlyAsync(size,limit.Token).ConfigureAwait(false);
            int count=BitConverter.ToInt32(size);
            if (count is <=0 or >MaxBytes) throw new InvalidDataException();
            var payload=new byte[count];
            await pipe.ReadExactlyAsync(payload,limit.Token).ConfigureAwait(false);
            var result=JsonSerializer.Deserialize<MaintenanceResult>(payload);
            if (result==null || result.Id!=id || string.IsNullOrWhiteSpace(result.Detail) ||
                result.State is not ("Blocked" or "Cancelled" or "Unknown" or "Completed" or "Failed") ||
                (!authorized && result.State is not ("Blocked" or "Cancelled")) ||
                (result.State=="Completed" && !Complete(result))) throw new InvalidDataException();
            return result;
        }
        catch (Exception)
        {
            if (authorized) return new(id,"Unknown",null,"已送出授權，未取得完整結果。系統工作可能仍在執行，請核對 Windows 記錄，勿重送。");
            return token.IsCancellationRequested ? new(id,"Cancelled",null,"已取消等待，未送出工作。") :
                new(id,"Blocked",null,"無法核對管理員連線或等待逾時，未送出工作。");
        }
    }

    private static bool Complete(MaintenanceResult result) => result.ExitCode==0 && result.Evidence!=null &&
        (result.Id switch
        {
            "arp"=>result.Evidence=="netsh:0",
            "sfc"=>result.Evidence is "sfc:repaired" or "sfc:clear",
            _=>MaintenanceCommand.Parse(result.Id,result.Evidence).State=="Completed"
        });

    internal static async Task RespondAsync(Stream pipe,MaintenanceResult result,CancellationToken token)
    {
        byte[] bytes=JsonSerializer.SerializeToUtf8Bytes(result);
        if (bytes.Length>MaxBytes) throw new InvalidDataException();
        await pipe.WriteAsync(BitConverter.GetBytes(bytes.Length),token);
        await pipe.WriteAsync(bytes,token);
    }

    internal static MaintenanceItem? Match(Request request,MaintenancePreview data) =>
        data.Administrator ? data.Items.SingleOrDefault(i=>i.Id==request.Id && Supports(i) &&
            string.Equals(i.Volume,request.Volume,StringComparison.OrdinalIgnoreCase) &&
            MaintenanceService.Restriction(i,true,data.Administrator,data.ExternalPower)==null) : null;

    // A blocking system message box could outlive a cancelled parent request.
    internal static bool Ask(MaintenanceItem item,NamedPipeClientStream pipe,CancellationToken token,
        Action<Window>? onShown=null)
    {
        bool Connected() => !token.IsCancellationRequested &&
            PeekNamedPipe(pipe.SafePipeHandle,IntPtr.Zero,0,IntPtr.Zero,out var available,IntPtr.Zero) && available==0;
        if (!Connected()) return false;
        var window=new Window
        {
            Title="LocalSweep · 單項管理員授權",Width=485,SizeToContent=SizeToContent.Height,
            ResizeMode=ResizeMode.NoResize,WindowStartupLocation=WindowStartupLocation.CenterScreen,
            FontSize=15,ShowInTaskbar=true
        };
        var cancel=new Button { Content="取消",IsCancel=true,IsDefault=true,MinWidth=90,Padding=new(12,7,12,7) };
        var accept=new Button { Content=item.Changes ? "執行這項變更" : "執行這項診斷",
            Padding=cancel.Padding,Margin=new(10,0,0,0) };
        var buttons=new StackPanel {Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,
            Children={cancel,accept}};
        window.Content=new StackPanel { Margin=new(24), Children={
            new TextBlock {Text=MaintenanceWindow.Confirmation(item),TextWrapping=TextWrapping.Wrap,
                LineHeight=23,Margin=new(0,0,0,20)},buttons}};
        accept.Click+=(_,_)=>window.DialogResult=Connected();
        window.Loaded+=(_,_)=>{ cancel.Focus(); onShown?.Invoke(window); };
        var timer=new DispatcherTimer {Interval=TimeSpan.FromMilliseconds(250)};
        timer.Tick+=(_,_)=>{ if (!Connected()) window.DialogResult=false; };
        timer.Start();
        try { return window.ShowDialog()==true; }
        finally { timer.Stop(); }
    }

    internal static async Task<int> RunOnceAsync(string[] args)
    {
        if (Parse(args) is not {} request || request.Parent==Environment.ProcessId) return 2;
        using var owner=Process.GetProcessById(request.Parent);
        if (owner.MainModule?.FileName is not {} path ||
            !path.Equals(Environment.ProcessPath,StringComparison.OrdinalIgnoreCase)) return 2;
        using var pipe=Client(request.Ticket);
        using var limit=new CancellationTokenSource(TimeSpan.FromMinutes(5));
        await pipe.ConnectAsync(10000,limit.Token);
        if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle,out var host) || host!=request.Parent || owner.HasExited) return 2;
        var data=await Task.Run(MaintenanceService.Preview,limit.Token);
        if(request.Id==DeliveryCache.Id && data.Administrator)
        {
            // No cache paths or IDs are accepted from the caller. Only the administrator
            // sees and approves the snapshot that this one process can submit.
            bool consent=false;
            var delivery=await MaintenanceService.RunCacheAsync(request.Id,new Exclusions(),true,
                prompt=>Ask(prompt,pipe,limit.Token),limit.Token,async ()=>
                {
                    consent=true;
                    await pipe.WriteAsync(new byte[]{1},limit.Token);
                    if(await Signal(pipe,limit.Token)!=1 || owner.HasExited) return false;
                    limit.CancelAfter(TimeSpan.FromMinutes(125));
                    return true;
                });
            if(!consent) await pipe.WriteAsync(new byte[]{0},limit.Token);
            await RespondAsync(pipe,delivery,limit.Token);
            return 0;
        }
        var item=Match(request,data);
        bool confirmed=item!=null && Ask(item,pipe,limit.Token);
        await pipe.WriteAsync(new byte[]{confirmed ? (byte)1 : (byte)0},limit.Token);
        MaintenanceResult result;
        if (confirmed)
        {
            if (await Signal(pipe,limit.Token)!=1 || owner.HasExited) return 2;
            limit.CancelAfter(TimeSpan.FromMinutes(125));
            result=await MaintenanceService.RunSelectedAsync(item!.Id,item.Volume,true,true,limit.Token);
        }
        else result=item==null ? new(request.Id,"Blocked",null,"管理員權限、磁碟或電源條件不符，請重新整理。") :
            new(request.Id,"Cancelled",null,"已取消確認，沒有執行。");
        await RespondAsync(pipe,result,limit.Token);
        return 0;
    }
}
