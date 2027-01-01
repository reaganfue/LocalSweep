using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using LocalSweep;

internal static partial class Program
{
    private static ProcessStartInfo Setup(string path)
    {
        var start=new ProcessStartInfo(Installer){UseShellExecute=false};
        start.ArgumentList.Add("/i");
        start.ArgumentList.Add(path);
        return start;
    }

    private static void VerifyMedia()
    {
        const string baseline="702DD2D099489F6171B0571EA411AEFFDDA99F88906994F859D8B6F2FBAE8526";
        const string third="6DC822569E777D9A3ECD5FFCBC22B55600AF87E6C5D9810A64E8566CF5A4AF9F";
        const string file="LocalSweep-1.0.2-win-x64";
        string sum=Media+"SHA256SUMS.txt";
        string batch=Hash(sum);
        var lines=File.ReadAllLines(sum);
        Require(batch==File.ReadAllText(Media+"batch.sha256") && lines.Length==3 &&
            Hash(Media+"LocalSweep-1.0.0-win-x64.msi")==baseline && Hash(Media+"7z2606-x64.msi")==third,"media");
        foreach(string name in new[]{file+".msi",file+".zip","manifest.json"})
            Require(lines.Contains(Hash(Media+name).ToLowerInvariant()+"  "+name),"checksum "+name);
        using var manifest=JsonDocument.Parse(File.ReadAllText(Media+"manifest.json"));
        using var zip=ZipFile.OpenRead(Media+file+".zip");
        var files=manifest.RootElement.GetProperty("files");
        Require(zip.Entries.Count==9 && files.GetArrayLength()==9,"payload count");
        foreach(var item in files.EnumerateArray())
        {
            var entry=zip.Entries.Single(e=>e.FullName==item.GetProperty("path").GetString());
            using var stream=entry.Open();
            Require(Convert.ToHexString(SHA256.HashData(stream))==item.GetProperty("sha256").GetString(),"ZIP");
        }
        Console.WriteLine($"BATCH {batch} BASE {baseline} THIRD {third}");
    }

    // Only the pinned external MSI may run, inside the one-shot guest. Use a unique,
    // matching install folder so the production residue checks can prove ownership.
    private static async Task ThirdParty()
    {
        const string code="{23170F69-40C1-2702-2606-000001000000}";
        const string name="7-Zip 26.06 (x64 edition)";
        var folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),name);
        var executable=Path.Combine(folder,"7z.exe");
        var apps=AppsWindows.Services();
        Require(!Path.Exists(folder) && apps.ProductName(code)==null &&
            !apps.Read(default).Items.Any(x=>x.Name.StartsWith("7-Zip",StringComparison.OrdinalIgnoreCase)),"Third already present");
        // msiexec parses PROPERTY="value with spaces" itself. ArgumentList would
        // quote the entire assignment, which opens the installer help dialog.
        Require(folder==@"C:\Program Files\7-Zip 26.06 (x64 edition)" &&
            Media.Length==3 && Media[0] is >= 'D' and <= 'H' && Media[1..]==@":\","Unexpected MSI target");
        var setup=new ProcessStartInfo(Installer) {
            UseShellExecute=false,
            Arguments=$"""/i {Media}7z2606-x64.msi INSTALLDIR="{folder}" ARPINSTALLLOCATION="{folder}" /qn /norestart /l*v C:\{Run}-third-install.log"""
        };
        await RunInstaller(setup,"third-install");
        var original=await RemovalService.ListAsync(default);
        var item=original.Items.Single(x=>x.Registration?.Key==code && x.Name==name && x.Publisher=="Igor Pavlov" && x.Type=="MSI");
        Require(File.Exists(executable) && RemovalWindows.Product(item)==AppPresence.Present,"Third not installed");
        string marker=Path.Combine(folder,"LocalSweep-"+Run+".log");
        using(var output=File.Open(marker,FileMode.CreateNew)) output.Write(RandomNumberGenerator.GetBytes(257));
        string digest=Hash(marker);
        bool sent=false;
        var flow=RemovalFlow.Windows() with { Launch=async (start,token)=>
        {
            token.ThrowIfCancellationRequested();
            Require(!sent && !start.UseShellExecute && start.FileName==Installer &&
                start.Arguments=="" && start.ArgumentList.SequenceEqual(["/x",code]),"Invalid third dispatch");
            sent=true;
            await RunInstaller(start,"third-uninstall");
            return 0;
        }};
        Require(!(await flow.RunAsync(original,item,false,default)).Removed && !sent,"Third missing consent");
        var result=await flow.RunAsync(original,item,true,default);
        Require(sent && result.Removed && apps.ProductName(code)==null && !File.Exists(executable) &&
            RemovalWindows.Product(item)==AppPresence.Missing && Hash(marker)==digest,"Third removal or residual changed");
        var residue=result.Residue ?? throw new InvalidDataException("No exclusive residual: "+result.Message);
        Require(residue.Path==folder && residue.StillValid(),"Residual location");
        var spec=new TargetSpec(folder,"安裝殘留",name,true,residue.StillValid,ReviewKind.Residue);
        var proof=ScopeProof.Capture(spec,new(),default);
        var plan=CleanupExecution.Reviewed([proof]);
        plan.ConfirmExtra();
        var bin=new WindowsRecycleBin();
        var moved=await plan.RunAsync(bin,null,default);
        Require(moved.Rows.Single().CanRestore && !Directory.Exists(folder),"Residual receipt");
        var restored=await CleanupExecution.Restore(moved)!.RunAsync(bin,null,default);
        Require(restored.Count(Outcome.Restored)==1 && Hash(marker)==digest,"Residual restore");
    }
}
