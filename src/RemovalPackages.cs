using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LocalSweep;

internal static class RemovalPackages
{
    // Invoke a fixed, system-supplied module in a profile-free process. The
    // package identity is data in the child environment, never script text.
    private const string Query="""
        $ErrorActionPreference='Stop'
        $ProgressPreference='SilentlyContinue'
        [Console]::OutputEncoding=[Text.UTF8Encoding]::new($false)
        Import-Module "$PSHOME\Modules\Appx\Appx.psd1" -ErrorAction Stop
        function Get-VerifiedPackage($p) {
            if ($p.IsBundle -ne $false -or $p.IsFramework -ne $false -or
                $p.IsResourcePackage -ne $false -or $p.NonRemovable -ne $false -or
                $p.IsDevelopmentMode -ne $false -or "$($p.SignatureKind)" -ne 'Store' -or
                "$($p.Status)" -ne 'Ok') { return $false }
            try {
                $xml=Appx\Get-AppxPackageManifest -Package $p.PackageFullName -ErrorAction Stop
                $node=$xml.SelectSingleNode("/*[local-name()='Package']/*[local-name()='Properties']")
                if ($null -eq $node) { return $false }
                $external=$node.SelectNodes("*[local-name()='AllowExternalContent']")
                return $external.Count -eq 0 -or ($external.Count -eq 1 -and $external[0].InnerText.Trim() -in 'false','0')
            } catch { return $false }
        }
        $packages=@(Appx\Get-AppxPackage -PackageTypeFilter Main -ErrorAction Stop)
        """;

    private const string ListScript=Query+"\n"+"""
        $records=@(foreach ($p in $packages) {
            [pscustomobject]@{
                Name=[string]$p.Name
                Full=[string]$p.PackageFullName
                Family=[string]$p.PackageFamilyName
                Version=[string]$p.Version
                Publisher=[string]$p.Publisher
                Location=[string]$p.InstallLocation
                Allowed=(Get-VerifiedPackage $p)
            }
        })
        [Console]::WriteLine((ConvertTo-Json -InputObject $records -Compress))
        """;

    private const string RemoveScript=Query+"\n"+"""
        $targets=@($packages | Where-Object { $_.PackageFamilyName -ceq $env:LOCALSWEEP_FAMILY })
        if ($targets.Count -ne 1 -or $targets[0].PackageFullName -cne $env:LOCALSWEEP_PACKAGE -or
            -not (Get-VerifiedPackage $targets[0])) { exit 2 }
        Appx\Remove-AppxPackage -Package $targets[0].PackageFullName -ErrorAction Stop
        exit 0
        """;

    private static ProcessStartInfo Start(string command)
    {
        string folder=Path.Combine(Environment.SystemDirectory,@"WindowsPowerShell\v1.0");
        var start=new ProcessStartInfo(Path.Combine(folder,"powershell.exe"))
        {
            UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=Environment.SystemDirectory
        };
        start.Environment["PSModulePath"]=Path.Combine(folder,"Modules");
        foreach (var arg in new[]{"-NoLogo","-NoProfile","-NonInteractive","-EncodedCommand",
            Convert.ToBase64String(Encoding.Unicode.GetBytes(command))}) start.ArgumentList.Add(arg);
        return start;
    }

    internal static bool Valid(RemovalItem item)
    {
        if (item.Type!="AppX" || !item.CanSelect || RemovalWindows.ProtectedName(item.Name) ||
            !Regex.IsMatch(item.Id,@"\A[A-Za-z0-9.-]+_[0-9.]+_(x86|x64|arm|arm64|neutral)__[a-z0-9]{13}\z") ||
            item.Publisher.Length==0 || !RemovalWindows.SafeText(item.Publisher)) return false;
        var parts=item.Id.Split('_');
        return parts[0]==item.Name && parts[1]==item.Version && parts[0]+"_"+parts[4]==item.Family &&
            item.Path.Equals(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                "WindowsApps",item.Id),StringComparison.OrdinalIgnoreCase);
    }

    internal static ProcessStartInfo Remove(RemovalItem item)
    {
        if (!Valid(item)) throw new InvalidDataException();
        var start=Start(RemoveScript);
        start.Environment["LOCALSWEEP_PACKAGE"]=item.Id;
        start.Environment["LOCALSWEEP_FAMILY"]=item.Family;
        return start;
    }

    internal static RemovalItem[] List(CancellationToken token)
    {
        var start=Start(ListScript);
        start.RedirectStandardOutput=true;
        start.StandardOutputEncoding=Encoding.UTF8;
        token.ThrowIfCancellationRequested();
        using var child=Process.Start(start) ?? throw new IOException();
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromMinutes(1));
        var output=child.StandardOutput.ReadToEndAsync(limit.Token);
        child.WaitForExitAsync(limit.Token).GetAwaiter().GetResult();
        string text=output.GetAwaiter().GetResult();
        if (child.ExitCode!=0) throw new IOException();
        using var json=JsonDocument.Parse(text);
        var records=new List<RemovalItem>();
        foreach (var row in json.RootElement.EnumerateArray())
        {
            token.ThrowIfCancellationRequested();
            string Field(string key)=>row.GetProperty(key).GetString() ?? throw new InvalidDataException();
            var item=new RemovalItem(Field("Name"),Field("Full"),"本帳戶 · Microsoft Store",Field("Version"),
                Field("Publisher"),RemovalFolder.Normalize(Field("Location")),null,"AppX"){Family=Field("Family")};
            if (item.Family=="" || item.Name=="" || item.Id=="") throw new InvalidDataException();
            records.Add(Valid(item) && row.GetProperty("Allowed").GetBoolean() ? item :
                item with {Restriction="受保護或無法核實的套件"});
        }
        return records.ToArray();
    }
}
