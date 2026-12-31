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
        CheckSteam(check);
    }

    private static void CheckSteam(Action<string,bool> check)
    {
        var registration=new AppEntry(RegistryHive.LocalMachine,RegistryView.Registry32,"Steam App 123",
            "Aster Game","Aster Games");
        string folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),registration.Name);
        string client=Path.Combine(Directory.CreateDirectory(Path.GetFullPath(Path.Combine("artifacts",
            "steam test",Guid.NewGuid().ToString("N")))).FullName,"steam.exe");
        File.WriteAllText(client,"synthetic fixture");
        var proof=new RemovalExecutable(FileIdentity.Inspect(client)!,"steam://uninstall/123",
            Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(client))));
        var raw=new RemovalItem(registration.Name,"HKLM32/Steam App 123",registration.Source,"",
            registration.Publisher,folder,null,"EXE"){Registration=registration,
            Command=$"\"{client}\" steam://uninstall/123"};
        var item=RemovalWindows.Prepare(raw,path=>path==client ? proof : null);
        check("U15 Steam missing version allowed only with verified client",
            item is {CanSelect:true,Type:"Steam"} && item.Uninstaller==proof && item.Method.Contains(proof.Switch) &&
            !RemovalWindows.Prepare(raw,_=>null).CanSelect &&
            !RemovalWindows.Prepare(raw with {Registration=registration with {Key="Other"}},_=>proof).CanSelect);
        check("U15 Steam protected and hidden registrations remain blocked",
            !RemovalWindows.Prepare(raw with {Restriction="NoRemove"},_=>proof).CanSelect &&
            !RemovalWindows.Prepare(raw with {Hidden=true},_=>proof).CanSelect &&
            !RemovalWindows.Prepare(raw with {Name="Microsoft Windows",
                Registration=registration with {Name="Microsoft Windows"}},_=>proof).CanSelect &&
            !RemovalWindows.Prepare(raw with {Publisher="",Registration=registration with {Publisher=""}},_=>proof).CanSelect &&
            !RemovalWindows.Prepare(raw with {Registration=registration with {WindowsInstaller=true}},_=>proof).CanSelect);
        const string good=@"C:\Program Files (x86)\Steam\steam.exe";
        check("U15 Steam quoted URI and padded IDs become a single canonical URI",
            RemovalSteam.Parse(raw with {Command=$"\"{good}\" \"steam://uninstall/000123\""})==(good,proof.Switch) &&
            RemovalSteam.Parse(raw with {Command=@"C:\Steam\steam.exe steam://uninstall/123"})==
                (@"C:\Steam\steam.exe",proof.Switch));
        check("U15 Steam rejects invalid roots, redirected path, arbitrary switches and mismatched IDs",
            new[]{proof.Switch,"steam.exe "+proof.Switch,@"\\server\Steam\steam.exe "+proof.Switch,
                @"C:\temp\..\steam.exe "+proof.Switch,@"%PROGRAMFILES%\Steam\steam.exe "+proof.Switch,
                $"\"{good}\" steam://uninstall/321",$"\"{good}\" steam://uninstall/１２３",
                $"\"{good}\" steam://uninstall/123?x",$"\"{good}\" steam://run/123",
                $"\"{good}\" {proof.Switch} /quiet",$"\"{good}\" \"{proof.Switch}\" && exit",
                $"\"{good}\" \"{proof.Switch}",$"\"{good}.cmd\" {proof.Switch}"}
                .All(command=>RemovalSteam.Parse(raw with {Command=command})==null) &&
            new[]{"Steam App 0","Steam App 4294967296","Steam App +123","Steam App １２３","Other 123"}
                .All(key=>RemovalSteam.Id(key)==null));
        check("U15 Steam trusted client must be the Valve bootstrapper in a standard directory",
            RemovalSteam.TrustedPath(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                "Steam","steam.exe")) && !RemovalSteam.TrustedPath(client) &&
            RemovalSteam.Client("Valve Corp.","Steam Client Bootstrapper","Steam.exe") &&
            !RemovalSteam.Client(null,"Steam Client Bootstrapper","Steam.exe") &&
            !RemovalSteam.Client("Valve Corp. Other","Steam Client Bootstrapper","Steam.exe") &&
            !RemovalSteam.Client("Valve Corp.","SteamVR",null) &&
            !RemovalSteam.Client("Valve Corp.","Steam","other.exe"));
        var alias=item with {Id="HKCU/steam app 00123",Name="Other",Hidden=true,Type="EXE",Restriction="blocked",
            Uninstaller=null,Command="malformed",
            Registration=registration with {Key="steam app 00123",Hive=RegistryHive.CurrentUser,View=RegistryView.Registry64}};
        check("U15 Steam reserves the same AppID across views and spelling",item.Key==(alias with {Type="Steam"}).Key);
        check("U15 Steam hidden malformed alias prevents selection and a false receipt",
            !new RemovalCatalog([item,alias]).Current(item) && !new RemovalCatalog([alias]).Absent(item));
        var badUri=alias with {Registration=registration with {Key="Other"},Command="bad steam://uninstall/00123 /s"};
        check("U15 Steam malformed command claiming same game is not a clean receipt",
            !new RemovalCatalog([item,badUri]).Current(item) && !new RemovalCatalog([badUri]).Absent(item));
        var quietUri=badUri with {Command="",QuietCommand=badUri.Command};
        check("R1.1 hidden quiet-only Steam alias blocks selection and false receipt",
            !new RemovalCatalog([item,quietUri]).Current(item) && !new RemovalCatalog([quietUri]).Absent(item));
        var otherGame=quietUri with {QuietCommand="steam://uninstall/1234"};
        var self=item with {QuietCommand=item.Command};
        check("R1.1 distinct Steam ID and same-row duplicate do not block verified interactive command",
            new RemovalCatalog([self,otherGame]).Current(self) && new RemovalCatalog([otherGame]).Absent(self) &&
            RemovalSteam.Parse(self)==(client,proof.Switch) && RemovalSteam.Parse(self with {Command=""})==null);
        check("U15 Steam never offers even an otherwise eligible residue",!RemovalFolder.Allowed(item));
        int sent=0;
        var before=new RemovalCatalog([item]);
        ProcessStartInfo? launch=null;
        var runner=new RemovalFlow((_,_)=>before,_=>AppPresence.Unknown,
            (_,_)=>throw new InvalidOperationException("Steam must not wait for process exit."))
        {
            SendSteam=(start,_)=>{sent++;launch=start;},
            ReadSteam=_=>new([])
        };
        var outcome=runner.RunAsync(before,item,true,default).GetAwaiter().GetResult();
        check("U15 Steam sends once and confirms absent registration without residue",
            outcome is {Removed:true,Residue:null} && sent==1);
        check("U15 Steam direct file and exactly one canonical argument, no shell or elevation",
            launch is {UseShellExecute:false,Arguments:"",Verb:""} && launch.FileName==client &&
            launch.ArgumentList.SequenceEqual(["steam://uninstall/123"]));

        RemovalResult Run(RemovalFlow flow,CancellationToken token=default,bool consent=true) =>
            flow.RunAsync(before,item,consent,token).GetAwaiter().GetResult();
        sent=0;
        check("U15 Steam unconfirmed, canceled, stale or duplicate inventory never launches",
            !Run(runner,consent:false).Removed && !Run(runner,new(true)).Removed &&
            !Run(runner with {Read=(_,_)=>new([item with {Command="changed"}])}).Removed &&
            !Run(runner with {Read=(_,_)=>new([item,alias])}).Removed && sent==0);
        int reads=0;
        var held=runner with {Pending=new(),ReadSteam=_=>++reads==1 ? new([quietUri]) : new([],1)};
        check("R1.1 hidden quiet Steam alias keeps the receipt pending on incomplete recheck",
            !Run(held).Removed && reads==2 && sent==1 && held.Pending.ContainsKey(item.Key));
        sent=reads=0;
        var delayed=runner with {ReadSteam=_=>++reads==1 ? before : new([])};
        check("U15 Steam polls while registration remains and sends only once",
            Run(delayed).Removed && sent==1 && reads==2);
        sent=0;
        using var stop=new CancellationTokenSource();
        var canceled=runner with {Pending=new(),ReadSteam=_=>{stop.Cancel();return new([]);}};
        var moved=item with {Id=alias.Id,Registration=alias.Registration};
        var elsewhere=new RemovalCatalog([moved]);
        var retry=canceled with {Read=(_,_)=>elsewhere,ReadSteam=_=>new([])};
        check("U15 Steam cancel during receipt blocks a resend even in a new hive",
            !Run(canceled,stop.Token).Removed && !retry.RunAsync(elsewhere,moved,true,default).GetAwaiter().GetResult().Removed &&
            sent==1 && canceled.Pending.ContainsKey(item.Key));
        sent=0;
        var partial=runner with {Pending=new(),ReadSteam=_=>new([],1)};
        check("U15 Steam incomplete registry cannot confirm removal or retry",
            !Run(partial).Removed && !Run(partial).Removed && sent==1);
        sent=0;
        var clock=new SteamClock();
        var timeout=runner with {Pending=new(),Clock=clock,ReadSteam=_=>{clock.Minutes=10;return new([]);}};
        var late=Run(timeout);
        check("U15 Steam receipt at timeout is not accepted and cannot be resent",
            !late.Removed && late.Message.Contains("10") && !Run(timeout).Removed && sent==1);
        sent=0;
        var lost=runner with {Pending=new(),SendSteam=(_,_)=>{sent++;throw new IOException();}};
        check("U15 Steam lost dispatch cannot be resent",!Run(lost).Removed && !Run(lost).Removed && sent==1);
        sent=0;
        File.AppendAllText(client,"changed");
        check("U15 Steam changed client never launches",!Run(runner).Removed && sent==0);
    }

    private sealed class SteamClock : TimeProvider
    {
        internal int Minutes { get; set; }
        public override long TimestampFrequency=>TimeSpan.TicksPerSecond;
        public override long GetTimestamp()=>TimeSpan.FromMinutes(Minutes).Ticks;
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
