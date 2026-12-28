using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json;
using LocalSweep;
using Microsoft.Win32;

internal static class RemovalChecks
{
    internal static void Run(Action<string,bool> check)
    {
        var assembly=typeof(AppEntry).Assembly;
        var service=assembly.GetType("LocalSweep.RemovalService");
        var window=assembly.GetType("LocalSweep.AdvancedAppsWindow");
        const BindingFlags api=BindingFlags.NonPublic|BindingFlags.Static;
        check("U15 native read-only inventory API",service?.GetMethod("ListAsync",api)!=null);
        check("U15 guarded guest MSI dispatch",service?.GetMethod("RemoveGuestMsiAsync",api)!=null);
        check("U15 native batch UI",window?.GetMethod("InitializeComponent")!=null);
        check("L15 separate consent via application residue handoff",
            window?.GetProperty("SelectedResidue",BindingFlags.NonPublic|BindingFlags.Instance)?.PropertyType.Name=="RemovalResidue");

        const string code="{00112233-4455-6677-8899-AABBCCDDEEFF}";
        var registration=new AppEntry(RegistryHive.LocalMachine,RegistryView.Registry64,code,"Aster Editor",
            "Aster Labs","3.0.0","20260205",2048,true);
        var app=new RemovalItem(registration.Name,"HKLM64/"+code,registration.Source,registration.Version,
            registration.Publisher,"",registration.Bytes,"MSI"){Registration=registration,Command="DO_NOT_DISPATCH"};
        var other=app with {Id="other",Name="Different [1]",SizeBytes=6000,Registration=registration with {Key="other"}};
        var catalog=new RemovalCatalog([app,other]);
        check("U15 sorted size, name and multiword literal filters",
            catalog.Search("",0)[0]==other && catalog.Search("",1)[0]==app &&
            catalog.Search("Labs   [1]",0).SequenceEqual([other]));
        check("U15 JSON discloses neither registration commands nor internal proof",
            !JsonSerializer.Serialize(catalog).Contains("DO_NOT_DISPATCH") &&
            !JsonSerializer.Serialize(catalog).Contains("Registration"));
        var runtime=registration with {Name="Microsoft Visual C++ 2015 Runtime"};
        var inventoryMsi=new AppInventory([runtime]);
        var legacy=new AppServices(_=>inventoryMsi,_=>runtime.Name,_=>{},RuleRoots.Current);
        check("U15 classic path blocks shared runtime",legacy.Uninstall(inventoryMsi,runtime,true,default)==AppDispatch.Settings);
        check("U15 preview shows method",JsonSerializer.Serialize(app).Contains("Windows Installer"));
        var collision=app with {Id="HKCU/"+code,Hidden=true,Registration=registration with {Hive=RegistryHive.CurrentUser}};
        check("U15 duplicate hidden product and partial registry both fail closed",
            !new RemovalCatalog([app,collision]).Current(app) && !new RemovalCatalog([app],1).Current(app));
        check("U15 server without store still supports independently verified MSI",
            new RemovalCatalog([app],0,"Unavailable").Current(app));
        check("U15 updated or vanished review identity cannot be substituted",
            !catalog.Current(app with {Command="changed"}) && !catalog.Current(app with {Version="4.0.0"}));

        int count=0;
        ProcessStartInfo? sent=null;
        var after=new RemovalCatalog([]);
        var flow=new RemovalFlow((_,_)=>count==0 ? catalog : after,
            _=>count==0 ? AppPresence.Present : AppPresence.Missing,
            (start,_)=>{count++;sent=start;return Task.FromResult(0);});
        RemovalResult Run(RemovalFlow runner,bool consent=true,CancellationToken token=default)
        {
            count=0;
            sent=null;
            return runner.RunAsync(catalog,app,consent,token).GetAwaiter().GetResult();
        }
        var lost=flow with {Pending=new(),Launch=(_,_)=>{count++;throw new TimeoutException();}};
        Run(lost);
        Run(lost);
        check("U15 unknown launch cannot be retried",count==0);
        check("U15 dry run and pre-cancel dispatch nothing",!Run(flow,false).Removed && count==0 &&
            !Run(flow,true,new CancellationToken(true)).Removed && count==0);
        check("U15 stale review and unverifiable machine product do not launch",
            !Run(flow with {Read=(_,_)=>new([app with {Command="changed"}])}).Removed && count==0 &&
            !Run(flow with {Product=_=>AppPresence.Unknown}).Removed && count==0);
        check("U15 successful MSI exact system path and argument vector, read back once",
            Run(flow).Removed && count==1 && sent is {UseShellExecute:false,Arguments:"",Verb:""} &&
            sent.FileName==Path.Combine(Environment.SystemDirectory,"msiexec.exe") &&
            sent.ArgumentList.SequenceEqual(["/x",code]));
        check("U15 zero exit with present registration or unresolved product is not removal",
            !Run(flow with {Pending=new(),Read=(_,_)=>catalog}).Removed && count==1 &&
            !Run(flow with {Pending=new(),Product=_=>count==0 ? AppPresence.Present : AppPresence.Unknown}).Removed && count==1);
        check("U15 user decline, uncertain launch and loss after send do not retry",
            !Run(flow with {Launch=(_,_)=>{count++;return Task.FromResult(1602);}}).Removed && count==1 &&
            !Run(flow with {Pending=new(),Launch=(_,_)=>{count++;throw new IOException();}}).Removed && count==1 &&
            !Run(flow with {Pending=new(),Launch=(_,_)=>{count++;throw new OperationCanceledException();}}).Removed && count==1);

        string programs=Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string folder=Path.Combine(programs,app.Name);
        string file=Path.Combine(folder,"unins000.exe");
        check("U15 only known interactive vendor switches and exact local uninstallers",
            RemovalExecutable.Parse($"\"{file}\"",folder)==(file,"") &&
            RemovalExecutable.Parse($"\"{file}\" /uninstall",folder)==(file,"/uninstall") &&
            RemovalExecutable.Parse($"\"{folder}\\Uninstall Aster Editor.exe\"",folder)!=null);
        check("U15 no shell, quiet mode, URI, traversal, alternate path or arbitrary argument",
            new[]{"cmd.exe /c exit","steam://uninstall/1234",$"\"{file}\" /s",$"\"{file}\" && exit",
                $"\"{folder}\\..\\unins000.exe\"",$"\"{folder}\\repair.exe\"",$"\"{file}\" --uninstall more"}
            .All(command=>RemovalExecutable.Parse(command,folder)==null));
        const string full="Aster.Mobile_1.0.0.0_x64__abcdefghijklm";
        var store=new RemovalItem("Aster.Mobile",full,"Store","1.0.0.0","CN=Aster",
            Path.Combine(programs,"WindowsApps",full),null,"AppX"){Family="Aster.Mobile_abcdefghijklm"};
        var inventory=new RemovalCatalog([store]);
        count=0;
        sent=null;
        var packages=flow with {Read=(_,_)=>count==0 ? inventory : after};
        var result=packages.RunAsync(inventory,store,true,default).GetAwaiter().GetResult();
        check("U15 current account package identity is data and never script text",
            result.Removed && sent!=null && count==1 && !sent.UseShellExecute &&
            sent.Environment["LOCALSWEEP_PACKAGE"]==full && sent.Environment["LOCALSWEEP_FAMILY"]==store.Family &&
            sent.FileName==Path.Combine(Environment.SystemDirectory,@"WindowsPowerShell\v1.0\powershell.exe") &&
            sent.ArgumentList.All(arg=>!arg.Contains(full)));
        check("U15 missing package evidence, duplicate family and protected identities refused",
            !new RemovalCatalog([store],0,"error").Current(store) &&
            !new RemovalCatalog([store,store with {Id="another"}]).Current(store) &&
            !RemovalPackages.Valid(store with {Id=full+";bad"}) &&
            !RemovalPackages.Valid(store with {Family="different"}) &&
            RemovalWindows.ProtectedName("Microsoft.XboxGamingOverlay") &&
            RemovalWindows.ProtectedName("Microsoft Windows") && RemovalWindows.ProtectedName("Microsoft Edge"));

        var install=app with {Path=folder};
        check("L15 installation requires matching name and trusted direct parent",
            RemovalFolder.Allowed(install) && !RemovalFolder.Allowed(install with {Path=programs}) &&
            !RemovalFolder.Allowed(install with {Path=Path.Combine(programs,"Common Files"),Name="Common Files"}) &&
            !RemovalFolder.Allowed(install with {Path=Path.Combine(programs,"Wrong")}) &&
            RemovalFolder.Normalize(@"C:\Foo\..\Data")=="" && RemovalFolder.Normalize(@"\\server\Foo")=="");
        check("L15 hidden owners, parent, child and incomplete source keep folder",
            RemovalFolder.Exclusive(new([install]),folder,install) &&
            !RemovalFolder.Exclusive(new([install,collision with {Path=programs}]),folder,install) &&
            !RemovalFolder.Exclusive(new([install,collision with {Path=Path.Combine(folder,"Child")}]),folder,install) &&
            !RemovalFolder.Exclusive(new([],0,"missing packages"),folder,null));
        check("L15 normalize ordinary separators but retain malformed owner branches",
            RemovalFolder.Normalize(folder.Replace('\\','/'))==folder &&
            RemovalFolder.Normalize(folder+"\\malformed?")=="" &&
            RemovalFolder.Normalize(folder+" ")=="");
        var uncertain=collision with {UnclearLocation=true,OwnerParent=RemovalFolder.UncertainParent(folder+"\\bad?")};
        check("L15 unresolved owners keep ambiguous parents and unrelated known branches stay independent",
            !RemovalFolder.Exclusive(new([uncertain]),folder,null) &&
            !RemovalFolder.Exclusive(new([uncertain with {OwnerParent=""}]),folder,null) &&
            RemovalFolder.Exclusive(new([uncertain]),folder+" Separate",null));
        var first=new RemovalResidue(@"C:\Program Files\A","A",()=>true);
        check("L15 multi-select requires a single volume",
            AdvancedAppsWindow.OneVolume([first,first with {Path=@"c:\Program Files\B"}]) &&
            !AdvancedAppsWindow.OneVolume([first,first with {Path=@"D:\Program Files\B"}]) &&
            !AdvancedAppsWindow.OneVolume([]));
        CheckFolder(check);
    }

    private static void CheckFolder(Action<string,bool> check)
    {
        var path=Path.GetFullPath(Path.Combine("artifacts","apps18-residue",Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(path);
        File.WriteAllText(Path.Combine(path,"setup.log"),"fixture");
        var folder=new RemovalFolder(path,FileIdentity.Read(path,directory:true)!.Value,Directory.GetCreationTimeUtc(path));
        check("L15 stale identity denied even with the same path",folder.Safe(new([]),default) &&
            !(folder with {Identity=default}).Safe(new([]),default));
        Directory.CreateDirectory(Path.Combine(path,"logs","saves"));
        check("L15 refuse game and unknown content even below logs",!folder.Safe(new([]),default));
    }
}
