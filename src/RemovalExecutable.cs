using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using System.Text.RegularExpressions;

namespace LocalSweep;

internal sealed record RemovalExecutable(IndexedFile File,string Switch,string Digest)
{
    internal bool Matches(FileStream input)
    {
        bool matches=Convert.ToHexString(SHA256.HashData(input))==Digest;
        FileIdentity.VerifyIndexed(input,File);
        return matches;
    }

    // No PATH search, shell, variables, arbitrary arguments or silent switches.
    internal static (string File,string Switch)? Parse(string command,string folder)
    {
        if (folder.Length==0 || !RemovalWindows.SafeText(command)) return null;
        var match=Regex.Match(command.Trim(),
            """\A(?:"([^"]+)"|([^\s"]+))(?: +(/uninstall|--uninstall|-uninstall))?\z""",
            RegexOptions.IgnoreCase|RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
        if (!match.Success) return null;
        string file=match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value;
        string leaf=Path.GetFileName(file);
        if (!file.Equals(folder+"\\"+leaf,StringComparison.OrdinalIgnoreCase) ||
            !Regex.IsMatch(leaf,@"\A(unins[0-9]{3}|uninstall(?: [\p{L}\p{N} ._()-]+)?)\.exe\z",
                RegexOptions.IgnoreCase|RegexOptions.CultureInvariant|RegexOptions.NonBacktracking)) return null;
        return (file,match.Groups[3].Value);
    }

    internal static string SignatureRestriction(string? signer,string publisher)
    {
        if (string.IsNullOrEmpty(signer)) return "無法驗證解除程式的可信簽章，請使用 Windows 設定。";
        return signer.Equals(publisher,StringComparison.OrdinalIgnoreCase) ? "" :
            "解除程式的簽章與登錄發行者不符，請使用 Windows 設定。";
    }

    internal static RemovalExecutable? Verify(RemovalItem item) => Verify(item,out _);

    internal static RemovalExecutable? Verify(RemovalItem item,out string restriction)
    {
        restriction="無法核實解除程式的路徑或命令格式，請使用 Windows 設定。";
        try
        {
            if (item.Registration is not {WindowsInstaller:false} registration ||
                !RemovalFolder.Allowed(item,true)) return null;
            if (Parse(item.Command,item.Path) is not { } target)
            {
                // Only diagnose a rejected argument. Never dispatch the prefix.
                if (RemovalWindows.SafeText(item.Command))
                {
                    var prefix=Regex.Match(item.Command.Trim(),"""\A(?:"[^"]+"|[^\s"]+) +""",RegexOptions.NonBacktracking);
                    if (prefix.Success && Parse(prefix.Value,item.Path)!=null)
                        restriction="解除程式含未核准的參數，只支援互動式解除安裝，請使用 Windows 設定。";
                }
                return null;
            }
            using var user=WindowsIdentity.GetCurrent();
            restriction="請以一般權限開啟 LocalSweep，或使用 Windows 設定。";
            if (new WindowsPrincipal(user).IsInRole(WindowsBuiltInRole.Administrator)) return null;
            restriction="無法核實解除程式的位置、檔案身分或大小，請使用 Windows 設定。";
            if (!FileInventory.AllowedFolder(item.Path) || FileIdentity.Inspect(target.File) is not { } file ||
                file.Size is <=0 or >256L*1024*1024) return null;
            using var stream=FileIdentity.OpenIndexed(file);
            restriction=SignatureRestriction(Signer(file.Path),registration.Publisher);
            if (restriction.Length!=0) return null;
            restriction="缺少解除程式的識別資訊或配套資料檔，請使用 Windows 設定。";
            var info=FileVersionInfo.GetVersionInfo(file.Path);
            bool inno=Regex.IsMatch(Path.GetFileName(file.Path),@"^unins\d{3}\.exe$",RegexOptions.IgnoreCase);
            if (inno && FileIdentity.Inspect(Path.ChangeExtension(file.Path,".dat"))==null) return null;
            if (!inno && !new[]{info.FileDescription,info.OriginalFilename,info.ProductName}
                .Any(value=>value?.Contains("uninstall",StringComparison.OrdinalIgnoreCase)==true)) return null;
            var digest=Convert.ToHexString(SHA256.HashData(stream));
            FileIdentity.VerifyIndexed(stream,file);
            restriction="";
            return new(file,target.Switch,digest);
        }
        catch (Exception ex) when (FileInventory.ReadFailure(ex) || ex is CryptographicException or
            System.ComponentModel.Win32Exception or System.Security.SecurityException or InvalidOperationException)
        {
            restriction="無法完整讀取或核實解除程式，請使用 Windows 設定。";
            return null;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TrustFile
    {
        internal uint Size;
        internal nint Path,Handle,Subject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TrustData
    {
        internal uint Size;
        internal nint Policy,Sip;
        internal uint Ui,Revocation,Choice;
        internal nint File;
        internal uint Action;
        internal nint State,Url;
        internal uint Flags,Context;
        internal nint Signature;
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("wintrust.dll",ExactSpelling=true)]
    private static extern int WinVerifyTrust(nint window,ref Guid action,ref TrustData data);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("wintrust.dll",ExactSpelling=true)]
    private static extern nint WTHelperProvDataFromStateData(nint state);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("wintrust.dll",ExactSpelling=true)]
    private static extern nint WTHelperGetProvSignerFromChain(nint provider,uint index,int counter,uint counterIndex);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("wintrust.dll",ExactSpelling=true)]
    private static extern nint WTHelperGetProvCertFromChain(nint signer,uint index);

    internal static string? Signer(string path)
    {
        var verify=new Guid("00AAC56B-CD44-11D0-8CC2-00C04FC295EE");
        var file=new TrustFile{Size=(uint)Marshal.SizeOf<TrustFile>()};
        var data=new TrustData
        {
            Size=(uint)Marshal.SizeOf<TrustData>(),Ui=2,Choice=1,Action=1,
            Flags=0x1000 // WTD_CACHE_ONLY_URL_RETRIEVAL
        };
        try
        {
            file.Path=Marshal.StringToCoTaskMemUni(path);
            data.File=Marshal.AllocHGlobal((int)file.Size);
            Marshal.StructureToPtr(file,data.File,false);
            if (WinVerifyTrust(-1,ref verify,ref data)!=0 || data.State==0) return null;
            var provider=WTHelperProvDataFromStateData(data.State);
            var signer=provider==0 ? 0 : WTHelperGetProvSignerFromChain(provider,0,0,0);
            var leaf=signer==0 ? 0 : WTHelperGetProvCertFromChain(signer,0);
            // CRYPT_PROVIDER_CERT begins with cbStruct and an aligned PCCERT_CONTEXT.
            if (leaf==0 || Marshal.ReadInt32(leaf)<2*IntPtr.Size) return null;
            var context=Marshal.ReadIntPtr(leaf,IntPtr.Size);
            if (context==0) return null;
            using var cert=new X509Certificate2(context);
            return cert.GetNameInfo(X509NameType.SimpleName,false);
        }
        finally
        {
            if (data.State!=0)
            {
                data.Action=2;
                WinVerifyTrust(-1,ref verify,ref data);
            }
            Marshal.FreeHGlobal(data.File);
            Marshal.FreeCoTaskMem(file.Path);
        }
    }
}
