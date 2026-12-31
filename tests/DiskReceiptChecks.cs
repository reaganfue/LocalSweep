using System.Diagnostics;
using System.IO;
using System.Text;
using LocalSweep;

internal static class DiskReceiptChecks
{
    internal static void Run(Action<string,bool> check)
    {
        static MaintenanceResult Parse(string text)=>MaintenanceCommand.Parse("disk-health",text);
        static string Name(string value)=>Convert.ToBase64String(Encoding.UTF8.GetBytes(value));

        var single=Parse("disk-list:1:0,Healthy,");
        check("M1.1 unnamed device still has identity and precise lab evidence",
            single is {State:"Completed",Evidence:"disk-health:1:1:0:0:0"} &&
            single.Detail.Contains("磁碟 0") && !single.Detail.Contains("備份"));
        foreach(var (label,receipt) in new (string,string)[]
        {
            ("missing number","disk-list:1:,Healthy,"),
            ("numeric alias","disk-list:2:01,Healthy,|1,Warning,"),
            ("signed number","disk-list:1:+1,Healthy,"),
            ("null in number","disk-list:1:1\0,Healthy,"),
            ("extra field","disk-list:1:1,Healthy,,"),
            ("noncanonical base64","disk-list:1:1,Healthy,Y Q=="),
            ("direction override","disk-list:1:1,Healthy,"+Name("SSD\u202e")),
            ("paragraph separator","disk-list:1:1,Healthy,"+Name("SSD\u2029Healthy")),
            ("terminal escape","disk-list:1:1,Healthy,"+Name("\u001b[2J"))
        })
            check("M1.1 reject "+label,Parse(receipt) is {State:"Unknown",Evidence:null});

        // Exercise the actual Windows PowerShell producer with a fixed in-memory source.
        // A changed entry point must fail before a process is started.
        var info=MaintenanceCommand.StartInfo(new("disk-health","","","",false,false));
        const string source=@"Storage\Get-PhysicalDisk";
        const string samples="""
            [pscustomobject]@{DeviceId='0';HealthStatus='Healthy';FriendlyName='資料碟';SerialNumber='private'}
            [pscustomobject]@{DeviceId='7';HealthStatus='Warning';FriendlyName='資料碟'}
            [pscustomobject]@{DeviceId='9';HealthStatus='Unhealthy';FriendlyName='A,B|C:$(throw)'}
            [pscustomobject]@{DeviceId='11';HealthStatus='Other';FriendlyName=$null}
            """;
        if(info.FileName!=Path.Combine(Environment.SystemDirectory,@"WindowsPowerShell\v1.0\powershell.exe") ||
            info.ArgumentList is not ["-NoLogo","-NoProfile","-NonInteractive","-Command",var script] ||
            !script.Contains("$disks=@("+source+")") || script.Contains("SerialNumber",StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Unexpected disk health command");
        info.ArgumentList[^1]=script.Replace(source,samples,StringComparison.Ordinal);
        if(info.ArgumentList[^1].Contains("Storage\\",StringComparison.OrdinalIgnoreCase) ||
            info.ArgumentList[^1].Contains("Get-PhysicalDisk",StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Disk provider was not isolated");
        using var process=Process.Start(info) ?? throw new InvalidOperationException("PowerShell did not start");
        var output=process.StandardOutput.ReadToEndAsync();
        var errors=process.StandardError.ReadToEndAsync();
        if(!process.WaitForExit(15000))
        {
            process.Kill();
            process.WaitForExit();
            throw new TimeoutException("Disk receipt fixture");
        }
        string text=output.GetAwaiter().GetResult().Trim();
        check("M1.1 PowerShell only emits device number, known status and encoded name",
            process.ExitCode==0 && string.IsNullOrWhiteSpace(errors.GetAwaiter().GetResult()) &&
            text==$"disk-list:4:0,Healthy,{Name("資料碟")}|7,Warning,{Name("資料碟")}|9,Unhealthy,{Name("A,B|C:$(throw)")}|11,Unknown,");
        var result=Parse(text);
        check("M1.1 matching model names remain distinct and unknown preserves known faults",
            result is {State:"Unknown",Evidence:"disk-health:4:1:1:1:1"} &&
            result.Detail.Contains("磁碟 0 · 健康（資料碟）") && result.Detail.Contains("磁碟 7 · 警告（資料碟）") &&
            result.Detail.Contains("磁碟 9 · 異常（A,B|C:$(throw)）") && result.Detail.Contains("磁碟 11 · 未知") &&
            result.Detail.Contains("備份"));
    }
}
