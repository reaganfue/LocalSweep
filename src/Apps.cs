using System.Diagnostics;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Security;
using Microsoft.Win32;

namespace LocalSweep;

internal sealed record AppEntry(RegistryHive Hive,RegistryView View,string Key,string Name,
    string Publisher="",string Version="",string Installed="",long? Bytes=null,bool WindowsInstaller=false)
{
    public string Amount => Bytes is long size ? Units.Format(size) : "未知";
    public string PublisherLabel => string.IsNullOrWhiteSpace(Publisher) ? "發行者未知" : Publisher;
    public string VersionLabel => string.IsNullOrWhiteSpace(Version) ? "版本未知" : Version;
    public string DateLabel => DateOnly.TryParseExact(Installed,"yyyyMMdd",CultureInfo.InvariantCulture,
        DateTimeStyles.None,out var date) ? date.ToString("yyyy/MM/dd",CultureInfo.InvariantCulture) : "日期未知";
    public string Source => Hive==RegistryHive.CurrentUser ? "個人" :
        (View==RegistryView.Registry64 ? "本機 · 64 位登錄" : "本機 · 32 位登錄");
    public string Details => $"{Name}    {VersionLabel}\n{PublisherLabel}    {DateLabel}    {Amount}\n"+
        $"{Source}   {(Hive==RegistryHive.LocalMachine ? "HKLM" : "HKCU")}\\…\\Uninstall\\{Key}";
    internal bool Visible => !string.IsNullOrWhiteSpace(Name);
    internal bool SameRegistration(AppEntry other) => Hive==other.Hive && View==other.View &&
        Key.Equals(other.Key,StringComparison.OrdinalIgnoreCase);
}

internal enum AppOrder { Name, Size, Date, Publisher }
internal enum AppPresence { Unknown, Present, Missing }
internal enum AppDispatch { Cancelled, Stale, Settings, Installer, Failed, InstallerBusy, InstallerUnknown }

internal sealed record AppInventory(AppEntry[] Items,int Errors=0)
{
    internal AppEntry[] Search(string query,AppOrder order)
    {
        var term=query.Trim();
        bool Hit(string field) => field.Contains(term,StringComparison.OrdinalIgnoreCase);
        var names=StringComparer.CurrentCultureIgnoreCase;
        var rows=Items.Where(item=>item.Visible && (Hit(item.Name) || Hit(item.Publisher) || Hit(item.Version)));
        var sorted=order switch
        {
            AppOrder.Size=>rows.OrderByDescending(item=>item.Bytes),
            AppOrder.Date=>rows.OrderByDescending(item=>item.DateLabel=="日期未知" ? "" : item.Installed,StringComparer.Ordinal),
            AppOrder.Publisher=>rows.OrderBy(item=>item.PublisherLabel,names),
            _=>rows.OrderBy(item=>item.Name,names)
        };
        return sorted.ThenBy(item=>item.Name,names).ThenBy(item=>item.Hive).ThenBy(item=>item.View)
            .ThenBy(item=>item.Key,StringComparer.OrdinalIgnoreCase).ToArray();
    }

    internal AppPresence Presence(AppEntry selected)
    {
        if (Items.Any(item=>item.SameRegistration(selected))) return AppPresence.Present;
        if (Errors>0 || Items.Any(item=>item.Key.Equals(selected.Key,StringComparison.OrdinalIgnoreCase) ||
            item.Name.Equals(selected.Name,StringComparison.OrdinalIgnoreCase))) return AppPresence.Unknown;
        return AppPresence.Missing;
    }

    internal bool ContainsExactly(AppEntry selected) =>
        Items.Where(selected.SameRegistration).Take(2).ToArray() is [var found] && found==selected;

    // Empty or hidden registrations still count against uniqueness across scopes.
    internal bool UniqueProduct(Guid id) => Errors==0 &&
        Items.Count(item=>Guid.TryParse(item.Key,out var candidate) && id==candidate)==1;
}

internal sealed record AppServices(Func<CancellationToken,AppInventory> Read,Func<string,string?> ProductName,
    Action<ProcessStartInfo> Launch,RuleRoots Roots)
{
    internal Func<AppEntry,CancellationToken,bool>? ReserveMsi { get; init; }
    internal Action<AppEntry>? ReleaseMsi { get; init; }
    internal Func<bool?> InstallerBusy { get; init; }=static ()=>false;
    internal AppDispatch Uninstall(AppInventory original,AppEntry selected,bool confirmed,CancellationToken token)
    {
        if (!confirmed) return AppDispatch.Cancelled;
        token.ThrowIfCancellationRequested();
        if (!selected.Visible || !original.ContainsExactly(selected)) return AppDispatch.Stale;
        var current=Read(token);
        if (!current.ContainsExactly(selected)) return AppDispatch.Stale;

        ProcessStartInfo start=new("ms-settings:appsfeatures") { UseShellExecute=true };
        var action=AppDispatch.Settings;
        if (selected is {Hive:RegistryHive.LocalMachine,WindowsInstaller:true,Key.Length:38} &&
            Guid.TryParseExact(selected.Key,"B",out var id) && id!=Guid.Empty &&
            original.UniqueProduct(id) && current.UniqueProduct(id) && !RemovalWindows.ProtectedName(selected.Name))
        {
            var code=id.ToString("B").ToUpperInvariant();
            string? name;
            try { name=ProductName(code); }
            catch (Exception ex) when (ex is Win32Exception or UnauthorizedAccessException or SecurityException
                or DllNotFoundException or EntryPointNotFoundException) { name=null; }
            if (name==selected.Name && Path.IsPathFullyQualified(Environment.SystemDirectory))
            {
                token.ThrowIfCancellationRequested();
                bool? busy=InstallerGate.Probe(InstallerBusy);
                if (busy!=false) return busy==true ? AppDispatch.InstallerBusy : AppDispatch.InstallerUnknown;
                start=new(Path.Combine(Environment.SystemDirectory,"msiexec.exe")) { UseShellExecute=false };
                start.ArgumentList.Add("/x");
                start.ArgumentList.Add(code);
                action=AppDispatch.Installer;
            }
        }
        token.ThrowIfCancellationRequested();
        bool reserved=action==AppDispatch.Installer && ReserveMsi!=null;
        if (reserved && !ReserveMsi!(selected,token)) return AppDispatch.Stale;
        bool sent=false;
        try
        {
            // The Windows reservation performs a fresh inventory. Recheck
            // after that work, releasing only our own unsent reservation.
            if (reserved)
            {
                token.ThrowIfCancellationRequested();
                bool? busy=InstallerGate.Probe(InstallerBusy);
                if (busy!=false) return busy==true ? AppDispatch.InstallerBusy : AppDispatch.InstallerUnknown;
            }
            token.ThrowIfCancellationRequested();
            RemovalListCache.Shared.Invalidate();
            token.ThrowIfCancellationRequested();
            sent=true;
            Launch(start);
            return action;
        }
        catch (Exception ex) when (sent && ex is (Win32Exception or IOException or UnauthorizedAccessException
            or InvalidOperationException or SecurityException or NotSupportedException))
        {
            // A failed launch may already have reached Windows. Never retry or fall back here.
            return AppDispatch.Failed;
        }
        finally { if (reserved && !sent) ReleaseMsi?.Invoke(selected); }
    }
}
