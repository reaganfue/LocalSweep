using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using Microsoft.Win32.SafeHandles;

namespace LocalSweep;

internal static class InstallerGate
{
    internal const string Busy="Windows Installer 忙碌，未送出解除安裝。請等其他安裝作業結束後重新整理再試。";
    internal const string Unknown="無法確認 Windows Installer 狀態，未送出解除安裝。請檢查 Windows 服務狀態與權限後再試。";
    private static readonly TimeSpan Timeout=TimeSpan.FromMinutes(10);
    private static readonly TimeSpan Interval=TimeSpan.FromSeconds(2);

    // A failed check cannot establish that the installer is idle.
    internal static bool? Probe(Func<bool?> read)
    {
        try { return read(); }
        catch (Exception ex) when (ex is Win32Exception or UnauthorizedAccessException or SecurityException or
            IOException or InvalidOperationException or DllNotFoundException or EntryPointNotFoundException or
            BadImageFormatException or NotSupportedException) { return null; }
    }

    internal static async Task<string?> WaitAsync(Func<bool?> read,TimeProvider clock,Action<string>? progress,
        CancellationToken token)
    {
        long start=clock.GetTimestamp();
        bool waiting=false;
        while (clock.GetElapsedTime(start)<Timeout)
        {
            token.ThrowIfCancellationRequested();
            bool? busy=Probe(read);
            token.ThrowIfCancellationRequested();
            if (clock.GetElapsedTime(start)>=Timeout) break;
            if (busy==null) return Unknown;
            if (busy==false)
            {
                if (waiting) progress?.Invoke("Windows Installer 已可使用，正在重新核對安裝資訊…");
                return null;
            }
            if (!waiting)
            {
                waiting=true;
                progress?.Invoke("Windows Installer 忙碌，尚未送出。最多等待 10 分鐘，可取消等待。");
            }
            var remaining=Timeout-clock.GetElapsedTime(start);
            if (remaining<=TimeSpan.Zero) break;
            await Task.Delay(remaining<Interval ? remaining : Interval,clock,token).ConfigureAwait(false);
        }
        token.ThrowIfCancellationRequested();
        return "等待 Windows Installer 已達 10 分鐘，未送出解除安裝。請先核對其他安裝作業，再重新掃描。";
    }

    internal static bool? Interpret(uint state,uint controls,bool? mutex)
    {
        const uint stopped=1,running=4,acceptShutdown=4;
        if (state is not (stopped or running) || state==stopped && controls!=0 || mutex==null) return null;
        return mutex.Value || (controls & acceptShutdown)!=0;
    }

    // https://learn.microsoft.com/windows/win32/msi/-msiexecute-mutex
    // Observe only. Never create, acquire or wait on the installer's mutex.
    internal static bool? WindowsBusy()
    {
        const uint connect=1,queryStatus=4,processInfo=0,synchronize=0x00100000;
        const int fileNotFound=2;
        using var manager=OpenSCManagerW(0,0,connect);
        if (manager.IsInvalid) return null;
        using var service=OpenServiceW(manager,"msiserver",queryStatus);
        if (service.IsInvalid || !QueryServiceStatusEx(service,processInfo,out var status,
            (uint)Marshal.SizeOf<ServiceStatus>(),out _)) return null;
        using var mutex=OpenMutexW(synchronize,false,@"Global\_MSIExecute");
        bool? exists=!mutex.IsInvalid ? true : Marshal.GetLastPInvokeError()==fileNotFound ? false : null;
        return Interpret(status.State,status.Controls,exists);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceStatus
    {
        public uint Type,State,Controls,Win32ExitCode,ServiceSpecificExitCode,CheckPoint,WaitHint,ProcessId,Flags;
    }

    private sealed class ServiceHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public ServiceHandle() : base(true) { }
        protected override bool ReleaseHandle()=>CloseServiceHandle(handle);
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("advapi32.dll",ExactSpelling=true)]
    private static extern ServiceHandle OpenSCManagerW(nint machine,nint database,uint access);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("advapi32.dll",ExactSpelling=true,CharSet=CharSet.Unicode)]
    private static extern ServiceHandle OpenServiceW(ServiceHandle manager,string name,uint access);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("advapi32.dll",ExactSpelling=true)]
    private static extern bool QueryServiceStatusEx(ServiceHandle service,uint info,out ServiceStatus status,
        uint size,out uint required);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("advapi32.dll",ExactSpelling=true)]
    private static extern bool CloseServiceHandle(nint handle);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll",ExactSpelling=true,CharSet=CharSet.Unicode,SetLastError=true)]
    private static extern SafeWaitHandle OpenMutexW(uint access,bool inherit,string name);
}
