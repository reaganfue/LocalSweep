using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.RegularExpressions;

namespace LocalSweep;

internal static class RemovalSteam
{
    private const RegexOptions Options=RegexOptions.IgnoreCase|RegexOptions.CultureInvariant|RegexOptions.NonBacktracking;
    private static readonly Regex Key=new(@"\ASteam App ([0-9]+)\z",Options);
    private static readonly Regex Command=new(
        """\A(?:"([^"]+)"|([^\s"]+)) +(?:"steam://uninstall/([0-9]+)"|steam://uninstall/([0-9]+))\z""",Options);
    private static readonly Regex Claim=new(@"steam://uninstall/([0-9]+)",Options);

    private static uint? Number(string digits) =>
        uint.TryParse(digits,NumberStyles.None,CultureInfo.InvariantCulture,out uint value) && value!=0 ? value : null;

    internal static uint? Id(string? key) =>
        key!=null && Key.Match(key) is {Success:true} match ? Number(match.Groups[1].Value) : null;

    // Even a malformed or hidden registration can conflict. Never use this
    // more permissive lookup to construct the command sent to the client.
    internal static IEnumerable<uint> Claims(RemovalItem other)
    {
        if (Id(other.Registration?.Key.Trim()) is uint key) yield return key;
        foreach (string value in new[]{other.Command,other.QuietCommand})
            foreach (Match match in Claim.Matches(value))
                if (Number(match.Groups[1].Value) is uint uri) yield return uri;
    }

    internal static (string File,string Uri)? Parse(RemovalItem item)
    {
        if (item.Registration is not {WindowsInstaller:false} reg || Id(reg.Key) is not uint id ||
            !RemovalWindows.SafeText(item.Command)) return null;
        var parts=Command.Match(item.Command.Trim(' '));
        if (!parts.Success || Number(parts.Groups[3].Success ? parts.Groups[3].Value : parts.Groups[4].Value)!=id)
            return null;
        string path=parts.Groups[1].Success ? parts.Groups[1].Value : parts.Groups[2].Value;
        if (RemovalFolder.Normalize(path)!=path || path.Contains('~') ||
            !Path.GetFileName(path).Equals("steam.exe",StringComparison.OrdinalIgnoreCase)) return null;
        return (path,"steam://uninstall/"+id.ToString(CultureInfo.InvariantCulture));
    }

    internal static bool TrustedPath(string path) =>
        new[]{Environment.SpecialFolder.ProgramFiles,Environment.SpecialFolder.ProgramFilesX86}
            .Select(Environment.GetFolderPath).Any(root=>root.Length>0 &&
                path.Equals(Path.Combine(root,"Steam","steam.exe"),StringComparison.OrdinalIgnoreCase));

    internal static bool Client(string? signer,string? product,string? original) =>
        signer is "Valve Corp." or "Valve Corp" or "Valve Corporation" &&
        product is "Steam" or "Steam Client" or "Steam Client Bootstrapper" &&
        (string.IsNullOrEmpty(original) || original.Equals("steam.exe",StringComparison.OrdinalIgnoreCase));

    // Verify each client once per inventory. The pre-dispatch inventory gets
    // a fresh proof, then RemovalFlow locks and hashes that file through launch.
    internal static RemovalExecutable? Verify(string path)
    {
        try
        {
            if (!TrustedPath(path) || ProtectedPaths.IsSensitiveTree(path)) return null;
            using var user=WindowsIdentity.GetCurrent();
            if (new WindowsPrincipal(user).IsInRole(WindowsBuiltInRole.Administrator) ||
                !FileInventory.AllowedFolder(Path.GetDirectoryName(path)!) ||
                FileIdentity.Inspect(path) is not {Size:>0 and <=256L*1024*1024} file) return null;
            using var stream=FileIdentity.OpenIndexed(file);
            var info=FileVersionInfo.GetVersionInfo(path);
            if (!Client(RemovalExecutable.Signer(path),info.ProductName,info.OriginalFilename)) return null;
            var digest=Convert.ToHexString(SHA256.HashData(stream));
            FileIdentity.VerifyIndexed(stream,file);
            return new(file,"",digest);
        }
        catch (Exception ex) when (FileInventory.ReadFailure(ex) || ex is CryptographicException or
            System.ComponentModel.Win32Exception or System.Security.SecurityException or InvalidOperationException)
        {
            return null;
        }
    }

    internal static void Send(ProcessStartInfo start,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        // Steam may run indefinitely or return before the confirmation dialog.
        using var client=Process.Start(start) ?? throw new IOException("無法啟動 Steam。");
    }

    internal static async Task<RemovalResult> WaitAsync(RemovalItem item,Func<CancellationToken,RemovalCatalog> read,
        TimeProvider clock,CancellationToken token)
    {
        var timeout=TimeSpan.FromMinutes(10);
        var interval=TimeSpan.FromSeconds(2);
        long start=clock.GetTimestamp();
        while (clock.GetElapsedTime(start)<timeout)
        {
            token.ThrowIfCancellationRequested();
            var catalog=read(token);
            token.ThrowIfCancellationRequested();
            var remaining=timeout-clock.GetElapsedTime(start);
            if (remaining<=TimeSpan.Zero) break;
            if (catalog.Errors!=0) return new(false,"登錄讀取不完整，請到 Steam 核對，勿重送。");
            if (catalog.Absent(item)) return new(true,"回讀確認 Steam 遊戲登錄已移除，不處理遊戲資料夾。");
            await Task.Delay(remaining<interval ? remaining : interval,clock,token).ConfigureAwait(false);
        }
        return new(false,"等待 10 分鐘仍未確認移除，請到 Steam 核對，勿重送。");
    }
}
