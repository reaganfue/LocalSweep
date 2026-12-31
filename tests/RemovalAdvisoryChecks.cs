using System.IO;
using System.Reflection;
using System.Text.Json;
using LocalSweep;
using Microsoft.Win32;

internal static class RemovalAdvisoryChecks
{
    internal static void Run(Action<string,bool> check)
    {
        const BindingFlags api=BindingFlags.NonPublic|BindingFlags.Static;
        var advisory=typeof(RemovalItem).Assembly.GetType("LocalSweep.RemovalAdvisory");
        string? Note(RemovalItem item) => advisory?.GetMethod("Note",api)?.Invoke(null,[item]) as string;
        string? Preview(RemovalCatalog list,RemovalItem item) =>
            advisory?.GetMethod("Preview",api)?.Invoke(null,[list,item]) as string;
        string? Signature(string? signer) =>
            typeof(RemovalExecutable).GetMethod("SignatureRestriction",api)?.Invoke(null,[signer,"Aster Labs"]) as string;
        var quiet=typeof(RemovalItem).GetProperty("QuietCommand",BindingFlags.NonPublic|BindingFlags.Instance);
        RemovalItem WithQuiet(RemovalItem item,string command)
        {
            var copy=item with {};
            quiet?.SetValue(copy,command);
            return copy;
        }

        var registration=new AppEntry(RegistryHive.LocalMachine,RegistryView.Registry64,
            "AsterAdvisory","Aster Advisory","Aster Labs","1.2");
        string programs=Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string folder=Path.Combine(programs,registration.Name);
        string inno=Path.Combine(folder,"unins000.exe");
        string nsis=Path.Combine(folder,"uninstall.exe");
        var raw=new RemovalItem(registration.Name,"HKLM64/AsterAdvisory",registration.Source,registration.Version,
            registration.Publisher,folder,null,"EXE"){Registration=registration};
        RemovalItem Prepare(RemovalItem row) => RemovalWindows.Prepare(row,_=>throw new InvalidOperationException());
        bool Refused(RemovalItem item,string reason) => !item.CanSelect && item.Uninstaller==null &&
            item.Method=="Windows 設定" && item.Restriction.Contains(reason) && item.Restriction.Contains("Windows 設定") &&
            !item.Detail.Contains("PRIVATE_SWITCH") && !JsonSerializer.Serialize(item).Contains("PRIVATE_SWITCH");

        var silent=WithQuiet(raw,$"\"{nsis}\" /S PRIVATE_SWITCH");
        check("R1.1 quiet-only registration is explained without disclosing or dispatching it",
            Refused(Prepare(silent),"安靜") && Refused(Prepare(silent with {Command="  "}),"安靜"));
        check("R1.1 absent command and protection remain distinct from quiet-only refusal",
            Refused(Prepare(raw),"缺少") && Prepare(silent with {Hidden=true}).Restriction.Contains("受保護") &&
            Prepare(silent with {Restriction="NoRemove"}).Restriction=="NoRemove");
        foreach(var (file,args) in new[]{(inno,"/VERYSILENT"),(nsis,"/S"),(nsis,"--uninstall extra")})
        {
            var candidate=silent with {Command=$"\"{file}\" {args} PRIVATE_SWITCH"};
            check("R1.1 reject unapproved arguments "+args,Refused(Prepare(candidate),"參數") &&
                RemovalExecutable.Parse(candidate.Command,folder)==null);
        }
        var owner=silent with {Command=$"\"{inno}\" /uninstall"};
        check("R1.1 quiet data is private, participates in freshness and cannot replace the interactive command",
            RemovalExecutable.Parse(owner.Command,folder)==(inno,"/uninstall") &&
            !JsonSerializer.Serialize(new RemovalCatalog([owner])).Contains("PRIVATE_SWITCH") &&
            !new RemovalCatalog([owner]).Current(WithQuiet(owner,"changed")));
        check("R1.1 missing trust and publisher mismatch have separate Windows alternatives",
            Signature(null) is { } missing && missing.Contains("簽章") && missing.Contains("Windows 設定") &&
            Signature("Other Labs") is { } mismatch && mismatch.Contains("發行者") &&
            mismatch.Contains("Windows 設定") && mismatch!=missing && Signature("ASTER LABS")=="");

        var hidden=WithQuiet(raw with {Id="other",Hidden=true,Path="",Registration=registration with {Key="other"}},
            $"\"{folder.ToUpperInvariant()}\\helper.exe\" /quiet");
        var shared=new RemovalCatalog([owner,hidden]);
        check("R1.2 hidden quiet owner prevents exclusive capture and later handoff",
            !RemovalFolder.Exclusive(shared,folder,owner) && !RemovalFolder.Exclusive(new([hidden]),folder,null) &&
            !RemovalFolder.Exclusive(new([WithQuiet(hidden,folder.Replace('\\','/')+"/helper.exe /q")]),folder,null) &&
            RemovalFolder.Exclusive(new([WithQuiet(hidden,folder+" Extended\\helper.exe /q")]),folder,null));
        foreach(string suffix in new[]{"","\\"})
        {
            var logTarget=WithQuiet(hidden,$"helper /LogDir=\"{folder}{suffix}\"");
            check("R1.2 exact directory argument blocks handoff with trailing slash "+(suffix.Length>0),
                !RemovalFolder.Exclusive(new([logTarget]),folder,null) &&
                !RemovalFolder.Exclusive(new([WithQuiet(logTarget,"helper /LogDir="+folder+suffix)]),folder,null) &&
                RemovalFolder.Exclusive(new([WithQuiet(logTarget,$"helper /LogDir=\"{folder} Extended{suffix}\"")]),folder,null));
        }
        string slashed=folder.Replace('\\','/')+"/helper.exe";
        var plain=WithQuiet(hidden,"");
        check("R1.2 shared slash-separated interactive and icon references protect the same location",
            !RemovalFolder.Exclusive(new([plain with {Command=slashed+" /q"}]),folder,null) &&
            !RemovalFolder.Exclusive(new([plain with {Icon=slashed+",0"}]),folder,null));
        var distinct=plain with {Name="Other",Registration=plain.Registration! with {Name="Other"}};
        var interactiveAlias=WithQuiet(distinct,owner.Command);
        check("R1.1 hidden quiet alias of the exact interactive EXE is not a unique registration",
            !new RemovalCatalog([owner,interactiveAlias]).Current(owner) &&
            !new RemovalCatalog([interactiveAlias]).Absent(owner));
        var padded="  \""+inno.ToUpperInvariant()+"\"   /UNINSTALL   ";
        foreach(var equivalent in new[]{WithQuiet(distinct,padded),distinct with {Command=padded}})
        {
            check("R1.1 same EXE with accepted whitespace cannot be selected",
                !new RemovalCatalog([owner,equivalent]).Current(owner));
            check("R1.1 same EXE with accepted whitespace cannot confirm absence",
                !new RemovalCatalog([equivalent]).Absent(owner));
        }
        var different=WithQuiet(distinct,$"\"{nsis}\"  /uninstall");
        check("R1.1 distinct EXE with same argument keeps its own identity",
            new RemovalCatalog([owner,different]).Current(owner) && new RemovalCatalog([different]).Absent(owner));
        foreach(string sibling in new[]{" - Tools"," - Beta"})
        {
            var separate=WithQuiet(distinct,$"\"{folder}{sibling}\\helper.exe\" /q");
            var locations=new RemovalCatalog([owner,separate]);
            check("R1.2 quoted sibling remains separate "+sibling,
                RemovalFolder.Exclusive(locations,folder,owner) && RemovalFolder.Exclusive(new([separate]),folder,null) &&
                Preview(locations,owner)?.Contains("可能殘留")==true);
        }
        foreach(string target in new[]{folder+" -option","\""+folder+"\" -option","\""+folder+"\" /q"})
            check("R1.2 directory preceding a switch stays protected",
                !RemovalFolder.Exclusive(new([WithQuiet(distinct,"helper /LogDir="+target)]),folder,null));
        foreach(string prefix in new[]{@"%ProgramFiles%",programs+@"\.",programs+@"\Other\.."})
        {
            string candidate=prefix+@"\Aster Advisory\helper.exe";
            var alias=WithQuiet(hidden,"\""+candidate+"\" /quiet");
            var conflict=new RemovalCatalog([owner,alias]);
            check("R1.2 ambiguous owner path blocks preview and handoff "+prefix,
                !RemovalFolder.Exclusive(conflict,folder,owner) &&
                !RemovalFolder.Exclusive(new([alias]),folder,null) &&
                Preview(conflict,owner)?.Contains("沒有可預覽的獨立位置")==true &&
                RemovalFolder.Exclusive(new([WithQuiet(alias,prefix+@"\Aster Advisory Extended\helper.exe")]),folder,null));
        }
        var catalog=new RemovalCatalog([owner]);
        check("R1.2 snapshot preview is tentative and reveals only the eligible location",
            Preview(catalog,owner) is { } text && text.Contains("可能殘留") && text.Contains("位置") &&
            text.Contains(folder) && !text.Contains("PRIVATE_SWITCH") && !text.Contains("充電"));
        bool NoLocation(RemovalCatalog list,RemovalItem item) => Preview(list,item) is { } message &&
            message.Contains("沒有可預覽的獨立位置") && !message.Contains(programs);
        check("R1.2 no preview for shared, incomplete or stale records",
            NoLocation(shared,owner) && NoLocation(new([owner],1),owner) &&
            NoLocation(new([owner],0,"missing packages"),owner) && NoLocation(catalog,owner with {Version="2.0"}));
        check("R1.2 no preview for Steam, AppX, protected locations or ineligible registrations",
            new[]{owner with {Type="Steam"},owner with {Type="AppX"},owner with {Restriction="NoRemove"},
                owner with {Name="Common Files",Path=Path.Combine(programs,"Common Files")}}
            .All(item=>NoLocation(new([item]),item)));

        RemovalItem Store(string name) => new(name,name+"_1.2.3.4_x64__abcdefghijklm",
            "Store","1.2.3.4","CN=Vendor","",null,"AppX");
        bool Warns(RemovalItem item) => Note(item) is { } note && note.Contains("可能") &&
            note.Contains("充電上限") && !note.Contains('%');
        foreach(string name in new[]{"E046963F.LenovoCompanion","LenovoCompanyLimited.LenovoVantageService",
            "B9ECED6F.ASUSPCAssistant","Microsoft.SurfaceHub"})
            check("R1.1 exact package identity "+name,Warns(Store(name)) &&
                Note(Store(name+"Extra"))=="" && Note(Store(name) with {Id="Other_1.2.3.4_x64__abcdefghijklm"})=="");
        var service=raw with {Name="Lenovo Vantage Service",Publisher="Lenovo Group"};
        check("R1.1 desktop service needs both exact name and a bounded Lenovo publisher",
            Warns(service) && Warns(service with {Type="MSI",Publisher="Lenovo"}) &&
            Note(service with {Publisher="LenovoFake"})=="" && Note(service with {Name=service.Name+" Beta"})=="" &&
            Note(service with {Type="Steam"})=="" && Note(raw)=="");
    }
}
