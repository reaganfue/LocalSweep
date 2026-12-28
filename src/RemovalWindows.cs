using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace LocalSweep;

internal static class RemovalWindows
{
    private const string Root=@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
    private static readonly Regex Protected=new(
        @"^(Microsoft Windows|Windows Feature Experience Pack|Microsoft Edge|Windows Security|Microsoft Visual C\+\+|Microsoft \.NET|\.NET Desktop Runtime|Microsoft Update Health Tools|NVIDIA Graphics Driver|AMD Software|Intel.*Driver|Windows Driver Package|Microsoft\.Windows|Microsoft\.(StorePurchaseApp|DesktopAppInstaller|SecHealthUI|GetHelp|XboxGamingOverlay|GamingServices|Edge|VCLibs|UI\.Xaml|NET\.Native|WinUI|WindowsAppRuntime))",
        RegexOptions.IgnoreCase|RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);

    internal static bool ProtectedName(string name) => Protected.IsMatch(name.Trim());
    internal static bool SafeText(string text) => text.Length<=1024 &&
        !text.Any(ch=>char.IsControl(ch) || char.GetUnicodeCategory(ch)==System.Globalization.UnicodeCategory.Format);

    internal static RemovalCatalog Read(bool packages,CancellationToken token)
    {
        var source=AppsWindows.Services().Read(token);
        int errors=source.Errors;
        var entries=new List<RemovalItem>();
        foreach (var row in source.Items)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                using var hive=RegistryKey.OpenBaseKey(row.Hive,row.View);
                using var key=hive.OpenSubKey(Root+"\\"+row.Key,writable:false);
                if (key==null) { errors++; continue; }
                object? Value(string field)=>key.GetValue(field,null,RegistryValueOptions.DoNotExpandEnvironmentNames);
                string Text(string field)=>Value(field) as string ?? "";
                if (Text("DisplayName")!=row.Name || Text("Publisher")!=row.Publisher ||
                    Text("DisplayVersion")!=row.Version || (Value("WindowsInstaller") is 1)!=row.WindowsInstaller)
                {
                    errors++;
                    continue;
                }
                string command=Text("UninstallString");
                string location=Text("InstallLocation");
                string path=RemovalFolder.Normalize(location);
                bool hidden=!row.Visible || Value("SystemComponent") is not (null or 0) ||
                    Value("ParentKeyName")!=null || Regex.IsMatch(Text("ReleaseType"),"Update|Hotfix",RegexOptions.IgnoreCase) ||
                    Regex.IsMatch(row.Key,@"^KB\d+$",RegexOptions.IgnoreCase);
                string reason=hidden || Value("NoRemove") is not (null or 0) || ProtectedName(row.Name) ?
                    "系統元件或受保護的程式" :
                    !SafeText(row.Name+row.Publisher+row.Version+row.Key) || string.IsNullOrWhiteSpace(row.Publisher) ||
                    string.IsNullOrWhiteSpace(row.Version) ? "名稱、版本或發行者無法核實" :
                    command.Length==0 ? "缺少解除安裝登錄" : "";
                string id=$"{row.Hive}\\{row.View}\\{row.Key}";
                var item=new RemovalItem(row.Name,id,row.Source,row.Version,row.Publisher,path,
                    row.Bytes is >0 and <=10L*1024*1024*1024 ? row.Bytes : null,row.WindowsInstaller ? "MSI" : "EXE",reason)
                {
                    Registration=row,Hidden=hidden,Command=command,Icon=Text("DisplayIcon"),
                    UnclearLocation=location.Length!=0 && path.Length==0,
                    OwnerParent=path.Length==0 ? RemovalFolder.UncertainParent(location) : ""
                };
                if (item.CanSelect)
                {
                    if (row.WindowsInstaller)
                    {
                        if (row.Hive!=RegistryHive.LocalMachine || !Guid.TryParseExact(row.Key,"B",out var code) ||
                            code==Guid.Empty || Product(item)!=AppPresence.Present)
                            item=item with {Restriction="無法核實本機 MSI 登錄"};
                    }
                    else if (RemovalExecutable.Verify(item) is { } executable)
                        item=item with {Uninstaller=executable};
                    else item=item with {Restriction="無法核實解除程式的路徑、參數、簽章或權限"};
                }
                entries.Add(item);
            }
            catch (Exception ex) when (FileInventory.ReadFailure(ex) || ex is System.Security.SecurityException)
            {
                errors++;
            }
        }
        string? appxError=packages ? null : "未查詢套件";
        if (packages)
        {
            try { entries.AddRange(RemovalPackages.List(token)); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception ex) { appxError="無法完整讀取 AppX（"+ex.GetType().Name+"）"; }
        }
        token.ThrowIfCancellationRequested();
        return new(entries.ToArray(),errors,appxError);
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("msi.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    private static extern uint MsiGetProductInfoExW(string code,string? user,uint context,
        string property,StringBuilder value,ref uint length);

    internal static AppPresence Product(RemovalItem item)
    {
        if (!Guid.TryParseExact(item.Registration?.Key,"B",out var id) || id==Guid.Empty) return AppPresence.Unknown;
        string code=id.ToString("B").ToUpperInvariant();
        uint Read(uint context,string field,out string text)
        {
            var result=new StringBuilder(1024);
            uint length=(uint)result.Capacity;
            uint status=MsiGetProductInfoExW(code,null,context,field,result,ref length);
            text=result.ToString();
            return status;
        }
        // A machine registration is insufficient when a per-user instance could
        // shadow it. Only ERROR_UNKNOWN_PRODUCT proves an absent instance.
        const uint unknownProduct=1605,machine=4;
        if (Read(1,"InstalledProductName",out _)!=unknownProduct ||
            Read(2,"InstalledProductName",out _)!=unknownProduct) return AppPresence.Unknown;
        uint status=Read(machine,"InstalledProductName",out var name);
        if (status==unknownProduct) return AppPresence.Missing;
        return status==0 && name==item.Name && Read(machine,"VersionString",out var version)==0 &&
            version==item.Version && Read(machine,"Publisher",out var publisher)==0 && publisher==item.Publisher ?
            AppPresence.Present : AppPresence.Unknown;
    }

    internal static async Task<int> RunAsync(ProcessStartInfo start,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var process=Process.Start(start) ?? throw new IOException("無法啟動解除安裝程序。");
        await process.WaitForExitAsync(token).ConfigureAwait(false);
        return process.ExitCode;
    }
}
