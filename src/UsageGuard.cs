using System.ComponentModel;
using System.Diagnostics;
using System.IO;

namespace LocalSweep;

// Share process snapshots within one pass only. A later verification, dispatch or Shell callback
// always starts afresh. Probe file sharing without reading any cache contents or following links.
internal sealed class UsageGuard
{
    private readonly Dictionary<string,string?> owners = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string,string?> locks = new(StringComparer.OrdinalIgnoreCase);

    internal string? Check(Rule rule, string path)
    {
        if (rule.Owners.Length!=0)
        {
            if (!owners.TryGetValue(rule.Owners,out var reason))
                owners[rule.Owners]=reason=CheckOwners(rule.Owners);
            if (reason!=null) return reason;
        }
        if (rule.LockPath is { } marker)
        {
            if (!locks.TryGetValue(marker,out var reason))
                locks[marker]=reason=CheckLock(marker);
            if (reason!=null) return reason;
        }
        return FileIdentity.Available(path) ? null : "檔案使用中或無法確認存取狀態。請關閉相關程式後重新掃描。";
    }

    private static string? CheckOwners(string names)
    {
        try
        {
            var processes=names.Split('|');
            if (processes.Any(string.IsNullOrWhiteSpace)) return "程序名稱不完整，無法核對使用狀態。";
            foreach (var name in processes)
            {
                var active=Process.GetProcessesByName(name);
                foreach (var process in active) process.Dispose();
                if (active.Length>0) return $"{name}.exe 正在執行。請關閉相關程式後重新掃描。";
            }
            return null;
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or NotSupportedException
                                    or UnauthorizedAccessException or System.Security.SecurityException) { }
        return "無法確認相關程式是否已關閉。請稍後重新掃描。";
    }

    private static string? CheckLock(string path)
    {
        const string unknown="無法核對設定檔鎖定狀態。請關閉相關程式後重新掃描。";
        try
        {
            if (!Path.IsPathFullyQualified(path) || Path.GetFullPath(path)!=path || !char.IsAsciiLetter(path[0]) ||
                Path.GetDirectoryName(path) is not { } parent ||
                !Scanner.AllowedAncestors(parent,new Rule(parent,"",""))) return unknown;
            if ((File.GetAttributes(path)&(Scanner.Skip|FileAttributes.Directory))!=0) return unknown;
            // Firefox can leave an unlocked parent.lock after a normal exit.
            return FileIdentity.Available(path) ? null : "設定檔仍被鎖定。請關閉相關程式後重新掃描。";
        }
        catch (Exception e) when (e is DirectoryNotFoundException or FileNotFoundException) { return null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException
            or NotSupportedException or System.Security.SecurityException) { return unknown; }
    }
}
