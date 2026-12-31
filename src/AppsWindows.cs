using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using Microsoft.Win32;

namespace LocalSweep;

internal static class AppsWindows
{
    private const string Uninstall=@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

    internal static AppServices Services() => new(Read,ProductName,Launch,RuleRoots.Current)
    {
        InstallerBusy=InstallerGate.WindowsBusy,
        ReleaseMsi=selected=>RemovalFlow.Session.TryRemove(selected.Key,out _),
        ReserveMsi=(selected,token)=>
        {
            var catalog=RemovalWindows.Read(false,token);
            var match=catalog.Items.SingleOrDefault(i=>i.Registration==selected);
            return match is {Type:"MSI"} && catalog.Current(match) &&
                RemovalWindows.Product(match)==AppPresence.Present && RemovalFlow.Session.TryAdd(match.Key,0);
        }
    };

    private static bool ReadError(Exception error) =>
        error is IOException or UnauthorizedAccessException or SecurityException or ArgumentException;

    internal static long? EstimatedBytes(object? value) => value switch
    {
        int size when size>=0 => 1024L*size,
        long size when size>=0 && size<=long.MaxValue/1024 => size*1024,
        _=>null
    };

    private static AppInventory Read(CancellationToken token)
    {
        var rows=new List<AppEntry>();
        int errors=0;
        RegistryView[] views=Environment.Is64BitOperatingSystem ?
            [RegistryView.Registry64,RegistryView.Registry32] : [RegistryView.Registry32];
        foreach (var hive in new[]{RegistryHive.LocalMachine,RegistryHive.CurrentUser})
        foreach (var view in views)
        {
            // WOW64 shares HKCU\Software\...\Uninstall across views.
            if (hive==RegistryHive.CurrentUser && view!=views[0]) continue;
            token.ThrowIfCancellationRequested();
            try
            {
                using var baseKey=RegistryKey.OpenBaseKey(hive,view);
                using var root=baseKey.OpenSubKey(Uninstall,writable:false);
                if (root==null) continue;
                foreach (var name in root.GetSubKeyNames())
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        using var key=root.OpenSubKey(name,writable:false);
                        if (key==null) { errors++; continue; }
                        object? ReadValue(string field) => key.GetValue(field,null,RegistryValueOptions.DoNotExpandEnvironmentNames);
                        string Text(string field) => ReadValue(field) as string ?? "";
                        rows.Add(new(hive,view,name,Text("DisplayName"),Text("Publisher"),Text("DisplayVersion"),
                            Text("InstallDate"),EstimatedBytes(ReadValue("EstimatedSize")),ReadValue("WindowsInstaller") is 1));
                    }
                    catch (Exception ex) when (ReadError(ex)) { errors++; }
                }
            }
            catch (Exception ex) when (ReadError(ex)) { errors++; }
        }
        token.ThrowIfCancellationRequested();
        return new(rows.ToArray(),errors);
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("msi.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    private static extern uint MsiGetProductInfoW(string product,string property,StringBuilder value,ref uint length);

    private static string? ProductName(string code)
    {
        var result=new StringBuilder(512);
        uint length=(uint)result.Capacity;
        return MsiGetProductInfoW(code,"InstalledProductName",result,ref length)==0 ? result.ToString() : null;
    }

    private static void Launch(ProcessStartInfo start)
    {
        // A shell URI may be handed to an existing process, returning no Process object.
        using var process=Process.Start(start);
        if (!start.UseShellExecute && process==null) throw new InvalidOperationException();
    }
}
