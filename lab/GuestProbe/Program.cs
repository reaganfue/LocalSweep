using System.Diagnostics;
using System.IO;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using LocalSweep;
using Microsoft.Win32;

internal static partial class Program
{
    private static readonly string Media=Path.GetPathRoot(AppContext.BaseDirectory)!;
    private static readonly string Run=Environment.GetEnvironmentVariable("LOCALSWEEP_GUEST_RUN") ?? "";
    private static readonly string Installer=Path.Combine(Environment.SystemDirectory,"msiexec.exe");
    private static void Require(bool ok,string check)
    {
        if (!ok) throw new InvalidDataException(check);
    }
    private static string Hash(string file)
    {
        using var input=File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(input));
    }

    private static async Task<int> Main()
    {
        string? prior=null, projectPrior=null;
        try
        {
            Require(Guid.TryParseExact(Run,"N",out _) && new DriveInfo(Media) is
                {DriveType:DriveType.CDRom,VolumeLabel:"LOCALSWEEP"} &&
                Environment.MachineName.StartsWith("LS") && Environment.MachineName.Length==14 &&
                Environment.MachineName==File.ReadAllText(Media+"machine.txt") && Run==File.ReadAllText(Media+"run.txt") &&
                File.Exists(@"C:\LocalSweep-"+Run+".lock") && File.Exists(@"C:\LocalSweep-setup.lock") &&
                DriveInfo.GetDrives().Where(d=>d.DriveType!=DriveType.CDRom).ToArray() is
                    [{Name:@"C:\",DriveType:DriveType.Fixed,VolumeLabel:"LocalSweepLab"}] &&
                Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\BIOS","SystemManufacturer",null)
                    is string manufacturer && manufacturer.StartsWith("VMware",StringComparison.OrdinalIgnoreCase),
                "Not an authorized guest");
            const string key=@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion";
            string? edition=Registry.GetValue(key,"EditionID",null) as string;
            string? build=Registry.GetValue(key,"CurrentBuildNumber",null) as string;
            Console.WriteLine($"EDITION {edition} BUILD {build}");
            Require(edition=="EnterpriseSEval" && build=="26100","Unexpected OS");
            const string probeLock=@"C:\LocalSweep-Probe.lock";
            if (File.Exists(Media+"prior.txt"))
            {
                prior=File.ReadAllText(Media+"prior.txt");
                var priorRoot=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"LocalSweep");
                Require(Guid.TryParseExact(prior,"N",out _) && prior!=Run && File.Exists(probeLock) &&
                    File.Exists(@"C:\LocalSweep-"+prior+".lock") && File.Exists(@"C:\"+prior+"-uninstall.log") &&
                    !File.Exists(@"C:\"+prior+"-third-install.log") &&
                    (!Directory.Exists(priorRoot) || !Directory.EnumerateFileSystemEntries(priorRoot).Any()) &&
                    AppsWindows.Services().ProductName(UpgradeClient.Product)==null,"Prior state does not match");
                const string thirdLock=@"C:\LocalSweep-Probe-Third.lock";
                if (File.Exists(Media+"project-prior.txt"))
                {
                    projectPrior=File.ReadAllText(Media+"project-prior.txt");
                    Require(Guid.TryParseExact(projectPrior,"N",out _) && projectPrior!=Run && projectPrior!=prior &&
                        File.Exists(thirdLock) && File.Exists(@"C:\LocalSweep-"+projectPrior+".lock") &&
                        File.Exists(@"C:\"+projectPrior+"-third-uninstall.log") &&
                        AppsWindows.Services().ProductName("{23170F69-40C1-2702-2606-000001000000}")==null,
                        "Third-party uninstall not confirmed");
                    File.Open(@"C:\LocalSweep-Probe-Project.lock",FileMode.CreateNew).Dispose();
                }
                else File.Open(thirdLock,FileMode.CreateNew).Dispose();
            }
            else File.Open(probeLock,FileMode.CreateNew).Dispose();
        }
        catch { return 77; }

        try { VerifyMedia(); }
        catch(Exception error) { Console.WriteLine("FAIL BATCH "+error.Message); return 78; }
        int failures=0;
        async Task Check(string label,Func<Task> test)
        {
            try { await test(); Console.WriteLine("PASS "+label); }
            catch (Exception error)
            {
                failures++;
                Console.WriteLine($"FAIL {label} {error.GetType().Name} {error.HResult:X8} "+
                    Convert.ToBase64String(Encoding.UTF8.GetBytes(error.Message)));
            }
        }
        if (prior==null) await Check("MSI",InstallAndRemove);
        else
        {
            var digest=Hash(Media+"LocalSweep-1.0.2-win-x64.msi");
            Require(digest==File.ReadAllText(Media+"msi.sha256"),"MSI changed");
            Console.WriteLine("MSI "+digest);
            if (projectPrior!=null)
            {
                Console.WriteLine("CONTINUE PROJECT "+projectPrior);
                return await FinishChecks();
            }
            Console.WriteLine("CONTINUE THIRD "+prior);
        }
        if (failures!=0) return failures;
        await Check("THIRD",ThirdParty);
        if (failures!=0) return failures;
        await Check("LOCK-ACL",Refusals);
        await Check("RECYCLE-RESTORE",async ()=>
        {
            await RoundTrip(1,false,false);
            Console.WriteLine("PASS SINGLE");
            await RoundTrip(3,true,false);
            Console.WriteLine("PASS CANCEL-AFTER-ONE");
            await RoundTrip(1,false,true);
            Console.WriteLine("PASS CONFLICT");
            await RoundTrip(100,false,false);
            Console.WriteLine("PASS BATCH-100");
        });
        if (failures!=0) return failures;
        await Check("STATUS",async ()=>
        {
            var s=await StatusSampler.SnapshotAsync(default);
            Require(s.TotalMemoryBytes>0 && s.Drives.Any(d=>d.System && d.FreeBytes>0) &&
                s.CpuPercent is >=0 and <=100 && s.ProcessCount>0,"No live guest metrics");
        });
        if(failures!=0) return failures;
        foreach(var id in new[]{"disk-health","dns"})
        {
            using var stop=new CancellationTokenSource(TimeSpan.FromMinutes(3));
            var refusal=await MaintenanceService.RunAsync(id,true,false,stop.Token);
            if(refusal.State!="Blocked") return 80;
            var result=await MaintenanceService.RunAsync(id,true,true,stop.Token);
            if(result is not {State:"Completed",ExitCode:0,Evidence:not null})
            {
                Console.WriteLine("FAIL "+id+" "+result.State+" "+result.ExitCode+" "+
                    Convert.ToBase64String(Encoding.UTF8.GetBytes(result.Detail)));
                return 81;
            }
            Console.WriteLine("PASS "+id.ToUpperInvariant()+" "+result.Evidence);
        }
        var preview=MaintenanceService.Preview();
        var drive=preview.Items.Single(x=>x.Id=="optimize");
        if (preview.Drives.Count(x=>x.System)!=1 || drive.Volume==null) return 82;
        var optimized=await MaintenanceService.RunSelectedAsync("optimize",drive.Volume,true,true,default);
        if(optimized is not {State:"Completed",ExitCode:0,Evidence:"volume:Healthy"})
        {
            Console.WriteLine($"FAIL OPTIMIZE {optimized.State} {optimized.ExitCode} {optimized.Evidence}");
            return 83;
        }
        Console.WriteLine("PASS OPTIMIZE "+optimized.Evidence);
        await Check("SYSTEM",()=>Extended(false));
        if(failures!=0) return failures;
        return await FinishChecks();

        async Task<int> FinishChecks()
        {
            await Check("PROJECT",()=>Extended(true));
            if(failures!=0) return failures;
            await Check("ANALYSIS",()=>Personal(false));
            if(failures!=0) return failures;
            await Check("INSTALLER",()=>Personal(true));
            return failures;
        }
    }

    private static async Task Personal(bool installer)
    {
        var home=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var folder=Path.Combine(home,installer ? "Downloads" : "LocalSweep-"+Run);
        Directory.CreateDirectory(folder);
        string path=Path.Combine(Scanner.LocalDirectory(folder),"LocalSweep-"+Run+(installer ? ".msi" : ".txt"));
        using var stop=new CancellationTokenSource(TimeSpan.FromMinutes(3));
        TargetSpec spec;
        if(installer)
        {
            using(var copy=File.Open(path,FileMode.CreateNew,FileAccess.Write))
            using(var source=File.OpenRead(Media+"LocalSweep-1.0.2-win-x64.msi")) source.CopyTo(copy);
            File.SetCreationTimeUtc(path,DateTime.UtcNow.AddDays(-15));
            File.SetLastWriteTimeUtc(path,DateTime.UtcNow.AddDays(-15));
            spec=ExtendedSearch.Find(2,"",false,false,stop.Token).Single(s=>s.Path==path);
            Require(spec.Hold==null && Hash(path)==File.ReadAllText(Media+"msi.sha256"),"Test package unverified");
        }
        else
        {
            using(var output=File.Open(path,FileMode.CreateNew,FileAccess.Write)) output.Write(Encoding.UTF8.GetBytes(Run));
            var report=(await new Scanner().ScanAsync(folder,stop.Token)).Disk;
            var row=report?.Items.SingleOrDefault(x=>x.Path==path && !x.IsDir && x.Status=="complete");
            var file=FileIdentity.Inspect(path) ?? throw new IOException("Missing analyzed file");
            Require(row?.Size==file.Size,"Analysis differs");
            spec=MainWindow.AnalyzeTarget(file);
        }
        var digest=Hash(path);
        var proof=ScopeProof.Capture(spec,new(),stop.Token);
        var plan=CleanupExecution.Reviewed([proof]);
        plan.ConfirmExtra();
        var bin=new WindowsRecycleBin();
        var sent=await plan.RunAsync(bin,null,stop.Token);
        Require(sent.Rows.Single().CanRestore && !File.Exists(path),"Unexpected Shell receipt");
        var result=await CleanupExecution.Restore(sent)!.RunAsync(bin,null,stop.Token);
        Require(result.Count(Outcome.Restored)==1 && Hash(path)==digest,"Restored file differs");
    }

    private static async Task Extended(bool project)
    {
        var temp=project ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
            : Environment.GetFolderPath(Environment.SpecialFolder.Windows)+@"\Temp";
        var folder=Path.Combine(Scanner.LocalDirectory(temp),"LocalSweep-"+Run+"-"+Guid.NewGuid().ToString("N"));
        Require(!Directory.Exists(folder),"Unexpected fixture");
        Directory.CreateDirectory(folder);
        var target=project ? Path.Combine(folder,"node_modules") : Path.Combine(folder,"sample.tmp");
        string file=target;
        string marker=Path.Combine(folder,"package.json");
        if(project)
        {
            Directory.CreateDirectory(Path.Combine(target,"fixture"));
            File.WriteAllText(marker,"{\"name\":\"local-fixture\",\"version\":\"1.0.0\"}");
            File.WriteAllText(Path.Combine(target,"fixture","package.json"),"{\"name\":\"fixture\",\"version\":\"1.0.0\"}");
            file=Path.Combine(target,"fixture","index.js");
        }
        File.WriteAllText(file,"// "+Guid.NewGuid().ToString());
        foreach(var path in Directory.EnumerateFiles(folder,"*",SearchOption.AllDirectories))
        {
            File.SetCreationTimeUtc(path,DateTime.UtcNow.AddDays(-120));
            File.SetLastWriteTimeUtc(path,DateTime.UtcNow.AddDays(-120));
        }
        var hashes=Directory.EnumerateFiles(folder,"*",SearchOption.AllDirectories).ToDictionary(x=>x,Hash);
        using var stop=new CancellationTokenSource(TimeSpan.FromMinutes(5));
        var spec=ExtendedSearch.Find(project ? 1 : 0,folder,!project,false,stop.Token)
            .Single(x=>x.Path.Equals(target,StringComparison.OrdinalIgnoreCase));
        Require(spec.Hold==null && spec.Directory==project,"Target held "+spec.Hold);
        var proof=ScopeProof.Capture(spec,new(),stop.Token);
        var plan=CleanupExecution.Reviewed([proof]);
        plan.ConfirmExtra();
        var bin=new WindowsRecycleBin();
        if(!project)
        {
            var native=ShellInterop.Parse(target);
            try
            {
                var resolved=ShellInterop.PathOf(native);
                Require(FileIdentity.Read(folder,directory:true) is {} parent &&
                    WindowsRecycleBin.SameSource(resolved,plan.Items.Single(),parent),"Shell identity differs");
                Console.WriteLine("SHELL IDENTITY "+(resolved==target ? "EXACT" : "CASE"));
            }
            finally { System.Runtime.InteropServices.Marshal.ReleaseComObject(native); }
        }
        var sent=await plan.RunAsync(bin,null,stop.Token);
        var row=sent.Rows.Single();
        Require(row.CanRestore && !Path.Exists(target) && (!project || Hash(marker)==hashes[marker]),
            $"Move {row.Result.State} {bin.LastItemStatus:X8} {row.Result.Note}");
        var result=await CleanupExecution.Restore(sent)!.RunAsync(bin,null,stop.Token);
        Require(result.Count(Outcome.Restored)==1 && !row.CanRestore && hashes.All(x=>Hash(x.Key)==x.Value),
            $"Restore {result.Rows[0].Result.State} {bin.LastItemStatus:X8} {result.Rows[0].Result.Note}");
    }

    private static async Task RunInstaller(ProcessStartInfo start,string action,int expectedExit=0)
    {
        if (action!="third-install")
        {
            start.ArgumentList.Add("/qn");
            start.ArgumentList.Add("/norestart");
            start.ArgumentList.Add("/l*v");
            start.ArgumentList.Add(@"C:\"+Run+"-"+action+".log");
        }
        using var child=Process.Start(start) ?? throw new IOException("No process");
        await child.WaitForExitAsync().WaitAsync(TimeSpan.FromMinutes(4));
        Console.WriteLine($"{action} exit={child.ExitCode}");
        Require(child.ExitCode==expectedExit,action+" did not succeed");
    }

    private static async Task InstallAndRemove()
    {
        string package=Media+"LocalSweep-1.0.2-win-x64.msi";
        string digest=Hash(package);
        Require(digest==File.ReadAllText(Media+"msi.sha256"),"MSI changed");
        Console.WriteLine("MSI "+digest);
        using var json=JsonDocument.Parse(File.ReadAllText(Media+"manifest.json"));
        var manifest=json.RootElement;
        var code=Guid.ParseExact(manifest.GetProperty("productCode").GetString()!,"B").ToString("B").ToUpperInvariant();
        Require(manifest.GetProperty("version").GetString()=="1.0.2" && code==UpgradeClient.Product,"version");
        var services=AppsWindows.Services();
        var root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"LocalSweep");
        var before=services.Read(default);
        Require(!Directory.Exists(root) && before.Errors==0 && !before.Items.Any(x=>x.Name=="LocalSweep" ||
            x.Key.Equals(code,StringComparison.OrdinalIgnoreCase)) && services.ProductName(code)==null,"Existing install");
        string old=Media+"LocalSweep-1.0.0-win-x64.msi";
        const string oldCode="{3255D127-6CDC-4BE4-A182-5A5614F5D44D}";
        await RunInstaller(Setup(old),"baseline");
        Require(services.Read(default).Items.Single(x=>x.Key==oldCode).Version=="1.0.0" &&
            services.ProductName(oldCode)=="LocalSweep" && File.Exists(Path.Combine(root,"LocalSweep.exe")),"No baseline");
        await RunInstaller(Setup(package),"upgrade");
        var inventory=services.Read(default);
        var selected=inventory.Items.Single(x=>x.Key.Equals(code,StringComparison.OrdinalIgnoreCase));
        Require(selected is {Name:"LocalSweep",WindowsInstaller:true,Version:"1.0.2",Hive:RegistryHive.LocalMachine,
            View:RegistryView.Registry64} && services.ProductName(code)==selected.Name,"Invalid registration");
        var expected=manifest.GetProperty("files").EnumerateArray().Select(item=>
        {
            string file=Path.GetFullPath(item.GetProperty("path").GetString()!,root);
            Require(Scanner.Within(file,root) && new FileInfo(file).Length==item.GetProperty("length").GetInt64() &&
                Hash(file).Equals(item.GetProperty("sha256").GetString(),StringComparison.OrdinalIgnoreCase),"Install differs");
            return file;
        }).ToArray();
        Require(expected.Length==9 && Directory.GetFiles(root,"*",SearchOption.AllDirectories).Order()
            .SequenceEqual(expected.Order(),StringComparer.OrdinalIgnoreCase),"Installed set");
        Console.WriteLine("PASS INSTALLED-HASHES-9 "+code);
        Require(services.ProductName(oldCode)==null && !inventory.Items.Any(x=>x.Key==oldCode),"Old registration");
        await RunInstaller(Setup(old),"downgrade",1603);
        var log=File.ReadAllText(@"C:\"+Run+"-downgrade.log");
        Require(log.Contains("NEWERPRODUCT") && log.Contains("A newer LocalSweep version is already installed."),
            "Installer did not confirm the downgrade block");
        Require(services.ProductName(oldCode)==null && services.Read(default).Presence(selected)==AppPresence.Present &&
            manifest.GetProperty("files").EnumerateArray().All(entry=>
                Hash(Path.Combine(root,entry.GetProperty("path").GetString()!))==entry.GetProperty("sha256").GetString()),
            "Downgrade altered installation");
        Console.WriteLine("PASS UPGRADE");
        using (var app=Process.Start(new ProcessStartInfo(Path.Combine(root,"LocalSweep.exe")){UseShellExecute=false})!)
        {
            for(int i=0;i<100 && !app.HasExited && app.MainWindowHandle==0;i++) { await Task.Delay(300); app.Refresh(); }
            Require(!app.HasExited && app.MainWindowTitle.StartsWith("LocalSweep") && app.CloseMainWindow(),"App startup");
            await app.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30));
            Require(app.ExitCode==0,"App exit");
        }
        Console.WriteLine("PASS OFFLINE-GUI");
        Task? removal=null;
        var guarded=services with {Launch=start=>
        {
            Require(removal==null && !start.UseShellExecute && start.FileName==Installer &&
                start.Arguments=="" && start.ArgumentList.SequenceEqual(["/x",code]),"Unexpected dispatch");
            removal=RunInstaller(start,"uninstall");
        }};
        Require(guarded.Uninstall(inventory,selected,false,default)==AppDispatch.Cancelled && removal==null,"Missing consent");
        // Check the classic route with a capturing delegate. Only the advanced route below can launch.
        ProcessStartInfo? intercepted=null;
        var classic=guarded with {ReserveMsi=(row,ct)=>
        {
            var current=RemovalWindows.Read(false,ct);
            return current.Items.Any(i=>i.Registration==row && current.Current(i));
        },Launch=start=>intercepted=start};
        Require(classic.Uninstall(inventory,selected,true,default)==AppDispatch.Installer &&
            intercepted?.FileName==Installer && intercepted.ArgumentList.SequenceEqual(["/x",code]) && removal==null,
            "Unexpected classic handoff");
        async Task Dispatch(ProcessStartInfo start)
        {
            guarded.Launch(start);
            await removal!;
        }
        Require(!await RemovalService.RemoveGuestMsiAsync(code,"1.0.2",false,Dispatch,default) && removal==null,"Unexpected dispatch");
        Require(await RemovalService.RemoveGuestMsiAsync(code,"1.0.2",true,Dispatch,default) && removal!=null,"MSI transition unverified");
        Require(services.Read(default).Presence(selected)==AppPresence.Missing && services.ProductName(code)==null &&
            expected.All(path=>!File.Exists(path)) && (!Directory.Exists(root) || !Directory.EnumerateFileSystemEntries(root).Any()),
            "Registration or installed content remains");
    }

    private static async Task<(CleanupExecution Order,Dictionary<string,string> Hashes)> Prepare(int count)
    {
        var temp=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Temp");
        string root=Path.Combine(Scanner.LocalDirectory(temp),"LocalSweep-"+Run+"-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var hashes=new Dictionary<string,string>();
        for (int i=0;i<count;i++)
        {
            string file=Path.Combine(root,$"Sample 測試 {i}.tmp");
            using (var stream=File.Open(file,FileMode.CreateNew)) stream.Write(RandomNumberGenerator.GetBytes(1024+i));
            var age=DateTime.UtcNow.AddDays(-120);
            File.SetCreationTimeUtc(file,age);
            File.SetLastWriteTimeUtc(file,age);
            hashes.Add(file,Hash(file));
        }
        var scan=await new Scanner().ScanAsync(root,default);
        var model=new ReviewModel();
        Require(scan.Disk!=null && scan.Preview?.Items.Length==count && scan.Preview.Items.All(x=>
            hashes.ContainsKey(x.Path) && x.Rule.Id=="user.temp"),"Unexpected scan "+scan.DiskError+" "+scan.PreviewError);
        model.Reset(scan.Preview!);
        model.SetAll(model.Rows,true);
        var dry=await model.PrepareDryRun(root).RunAsync(null,default);
        Require(model.TryPublish(dry,root,default),"Stale plan");
        var order=CleanupExecution.Prepare(model,root,model.LastSimulation,1);
        Require(order?.Items.Count==count && order.ExtraCount==0 && order.Items.All(item=>
            hashes.ContainsKey(item.File.Path) && FileIdentity.Read(item.File.Path,item.File)!=null),"Invalid plan");
        return (order!,hashes);
    }

    private static async Task Refusals()
    {
        var (order,hashes)=await Prepare(2);
        string locked=order.Items[0].File.Path;
        var denied=new FileInfo(order.Items[1].File.Path);
        var acl=denied.GetAccessControl();
        acl.AddAccessRule(new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!,FileSystemRights.ReadData,AccessControlType.Deny));
        denied.SetAccessControl(acl);
        try { File.OpenRead(denied.FullName).Dispose(); throw new IOException("ACL failed"); }
        catch (UnauthorizedAccessException) { }
        using (File.Open(locked,FileMode.Open,FileAccess.Read,FileShare.None))
        {
            var result=await order.RunAsync(new WindowsRecycleBin(),null,default);
            Require(result.Count(Outcome.Skipped)==2 && hashes.Keys.All(File.Exists),"Lock or ACL bypassed");
        }
        Require(Hash(locked)==hashes[locked],"Locked data changed");
    }

    private sealed class Progress(CancellationTokenSource stop,bool cancel) : IProgress<int>
    {
        public int Completed { get; private set; }
        public void Report(int value) { Completed=value; if (cancel && value==1) stop.Cancel(); }
    }

    private static async Task RoundTrip(int count,bool cancel,bool conflict)
    {
        var (order,hashes)=await Prepare(count);
        using var stop=new CancellationTokenSource();
        var progress=new Progress(stop,cancel);
        var bin=new WindowsRecycleBin();
        var report=await order.RunAsync(bin,progress,stop.Token);
        if (count==1 && !conflict) Console.WriteLine($"RECYCLE STATUS {bin.LastItemStatus:X8}");
        int done=cancel ? 1 : count;
        Require(report.Canceled==cancel && report.Count(Outcome.Recycled)==done && progress.Completed==done &&
            report.Count(Outcome.NotStarted)==count-done && report.Rows.Skip(done).All(r=>Hash(r.Path)==hashes[r.Path]),
            "Recycle "+report.Rows.FirstOrDefault(r=>!r.CanRestore)?.Result);
        foreach (var row in report.Rows.Take(done))
        {
            var receipt=row.Result.Receipt!;
            Require(row.CanRestore && !File.Exists(row.Path) && Hash(receipt.BinPath)==hashes[row.Path],"No receipt");
        }
        var first=report.Rows[0];
        if (conflict) File.Open(first.Path,FileMode.CreateNew).Dispose();
        var restore=CleanupExecution.Restore(report)!;
        var result=await restore.RunAsync(bin,null,default);
        if (count==1 && !conflict) Console.WriteLine($"RESTORE STATUS {bin.LastItemStatus:X8}");
        if (conflict)
        {
            Require(result.Count(Outcome.Skipped)==1 && first.CanRestore && new FileInfo(first.Path).Length==0 &&
                Hash(first.Result.Receipt!.BinPath)==hashes[first.Path],"Overwrite conflict");
            return;
        }
        Require(result.Count(Outcome.Restored)==done && CleanupExecution.Restore(report)==null &&
            report.Rows.Take(done).All(r=>!File.Exists(r.Result.Receipt!.BinPath) &&
            FileIdentity.Read(r.Path,r.Item.File)!=null && Hash(r.Path)==hashes[r.Path]),"Restore "+result.Rows[0].Result);
    }
}
