using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using LocalSweep;
using Microsoft.Win32;

internal static class AppsChecks
{
    private const string Code="{00112233-4455-6677-8899-AABBCCDDEEFF}";
    private static readonly AppEntry Editor=new(RegistryHive.LocalMachine,RegistryView.Registry64,
        Code,"Aster Editor","Aster Labs","4.12","20250421",2097152,true);
    private static readonly AppEntry Other=Editor with { Hive=RegistryHive.CurrentUser,Bytes=null };

    private static RuleRoots Fixtures()
    {
        var root=Path.GetFullPath(Path.Combine("artifacts","AppsChecks",Guid.NewGuid().ToString("N")));
        var paths=new RuleRoots(Path.Combine(root,"Local"),Path.Combine(root,"Roaming"),root,
            Path.Combine(root,"Windows"),Path.Combine(root,"ProgramData"));
        void Seed(string path,int bytes)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path,new byte[bytes]);
            var old=DateTime.UtcNow.AddDays(-15);
            File.SetCreationTimeUtc(path,old);
            File.SetLastWriteTimeUtc(path,old);
        }
        Seed(Path.Combine(paths.Roaming,@"Slack\Cache\store\entry"),73);
        Seed(Path.Combine(paths.Roaming,@"Slack\Cache\Preferences"),99);
        Seed(Path.Combine(paths.Roaming,@"Slack\profile"),99);
        Seed(Path.Combine(paths.Roaming,@"Unknown\Cache\file"),99);
        Seed(Path.Combine(paths.Local,@"Google\Chrome\User Data\Default\Cache\Cache_Data\cache"),91);
        Seed(Path.Combine(paths.Local,@"Google\Chrome\User Data\Default\Cache\settings"),99);
        return paths;
    }

    internal static async Task Run(Action<string,bool> check)
    {
        var personal=AppsWindows.Services().Read(default).Items.Where(x=>x.Hive==RegistryHive.CurrentUser);
        check("A9 Windows shared user keys are listed once",
            personal.GroupBy(x=>x.Key,StringComparer.OrdinalIgnoreCase).All(g=>g.Count()==1));
        check("A9 shared user registration has no inferred architecture",Other.Source=="個人");
        var single=new AppInventory([Editor]);
        var duplicate=new AppInventory([Other,Editor]);
        var browser=Editor with {Key="chrome",Name="Google Chrome",Publisher="Google",WindowsInstaller=false};
        var all=new AppInventory([Other,browser,Editor,Editor with {Name="",Key="private"}]);
        check("A9 same name across hives retains both identities, filters publisher",
            all.Search("ASTER labs",AppOrder.Name) is [var a,var b] && a.Hive!=b.Hive);
        check("A9 size sort unknown last, distinct from zero",
            duplicate.Search("",AppOrder.Size) is [{Bytes:2097152},{Amount:"未知"}] &&
            (Editor with { Bytes=0 }).Amount=="0 B");
        check("A9 filter version, exclude unnamed internal rows, no matches",
            all.Search("4.12",AppOrder.Name).Length==3 && all.Search("absent",AppOrder.Name).Length==0);
        check("A9 numeric KiB, unknown and overflow stay distinct",
            AppsWindows.EstimatedBytes(3)==3072 && AppsWindows.EstimatedBytes(0)==0 &&
            AppsWindows.EstimatedBytes(null)==null && AppsWindows.EstimatedBytes(-1)==null &&
            AppsWindows.EstimatedBytes(long.MaxValue)==null);
        var roots=Fixtures();
        var starts=new List<ProcessStartInfo>();
        int reads=0;
        AppInventory latest=single;
        var service=new AppServices(_=>{ reads++; return latest; },code=>code==Code ? Editor.Name : null,starts.Add,roots);
        check("U9 no consent never launches",service.Uninstall(single,Editor,false,default)==AppDispatch.Cancelled &&
            reads==0 && starts.Count==0);
        check("U9 recheck once, interactive system MSI, only /x and product code",
            service.Uninstall(single,Editor,true,default)==AppDispatch.Installer && reads==1 &&
            starts is [var launch] && launch.FileName==Path.Combine(Environment.SystemDirectory,"msiexec.exe") &&
            launch.ArgumentList.SequenceEqual(new[]{"/x",Code}) && launch.Arguments=="" && !launch.UseShellExecute);
        foreach (var next in new[]{new AppInventory([]),new AppInventory([Editor with { Version="5" }]),
            new AppInventory([Editor with { View=RegistryView.Registry32 }]),new AppInventory([Other])})
        {
            latest=next;
            starts.Clear();
            check("U9 changed, missing or swapped registration blocks handoff",
                service.Uninstall(single,Editor,true,default)==AppDispatch.Stale && starts.Count==0);
        }
        void Settings(string label,AppInventory original,AppEntry selected,string? msiName)
        {
            starts.Clear();
            latest=original;
            var test=service with { ProductName=_=>msiName };
            check("U9 settings only "+label,test.Uninstall(original,selected,true,default)==AppDispatch.Settings &&
                starts is [{FileName:"ms-settings:appsfeatures",UseShellExecute:true,Arguments:"",ArgumentList.Count:0}]);
        }
        Settings("duplicate scope",duplicate,Editor,Editor.Name);
        Settings("user-only registration",new([Other]),Other,Editor.Name);
        Settings("name mismatch",single,Editor,"Other editor");
        Settings("unavailable MSI identity",single,Editor,null);
        Settings("incomplete registration",new([Editor],1),Editor,Editor.Name);
        Settings("hidden same code",new([Editor,Other with { Name="" }]),Editor,Editor.Name);
        var crafted=Editor with {Key=Code+" /quiet"};
        Settings("invalid product code",new([crafted]),crafted,Editor.Name);
        Settings("non MSI",new([browser]),browser,browser.Name);
        latest=single;
        int attempts=0;
        var denied=service with {Launch=_=>{ attempts++; throw new UnauthorizedAccessException(); }};
        check("U9 launch error reported once without fallback",
            denied.Uninstall(single,Editor,true,default)==AppDispatch.Failed && attempts==1);
        check("U9 partial, present and missing remain distinct on refresh",
            new AppInventory([],1).Presence(Editor)==AppPresence.Unknown &&
            single.Presence(Editor)==AppPresence.Present && new AppInventory([]).Presence(Editor)==AppPresence.Missing);

        var caches=await Task.Run(()=>AppCaches.Scan(roots,new([browser]),default));
        check("R9 first run: only Slack leaf, no browser, profile, settings or unknown cache",
            caches is {Errors:0,Items:[{Bytes:73,Count:1}]} &&
            caches.Items[0].Path==Path.Combine(roots.Roaming,@"Slack\Cache"));
        var both=AppCaches.Scan(roots,new([]),default);
        check("R9 Chromium Cache_Data only, never its parent",both.Items.Length==2 &&
            both.Items.Any(item=>item.Path==Path.Combine(roots.Local,@"Google\Chrome\User Data\Default\Cache\Cache_Data")
                && item.Bytes==91));
        check("R9 no classification on partial inventory",AppCaches.Scan(roots,new([],1),default).Items.Length==0);
        var leaf=Path.Combine(roots.Roaming,@"Slack\Cache");
        check("R9 verify leaf again, refuse parent, incomplete or reinstalled",
            AppCaches.CanPreview(leaf,roots,new([]),default) &&
            !AppCaches.CanPreview(Path.GetDirectoryName(leaf)!,roots,new([]),default) &&
            !AppCaches.CanPreview(leaf,roots,new([],1),default) &&
            !AppCaches.CanPreview(leaf,roots,new([Editor with { Name="Slack" }]),default));
        using var cancel=new CancellationTokenSource();
        var stopped=service with { ProductName=_=>{cancel.Cancel(); return Editor.Name;} };
        starts.Clear();
        bool cancelled=false;
        try { stopped.Uninstall(single,Editor,true,cancel.Token); }
        catch (OperationCanceledException) { cancelled=true; }
        check("U9 cancellation after identity check prevents dispatch",cancelled && starts.Count==0);
    }

    internal static async Task Window(Action<bool,string> require,Action<ButtonBase> click,Action<string,Window> save)
    {
        var roots=Fixtures();
        var bin=new TestBin();
        var window=new MainWindow(new Scanner(engine:Path.Combine(roots.Profile,"absent.exe")) {Locations=roots},bin);
        try
        {
            window.Show();
            var page=window.FindName("AppsView") as AppsPage ?? throw new InvalidDataException("A9 missing AppsView");
            T Get<T>(string name) where T:FrameworkElement =>
                page.FindName(name) as T ?? throw new InvalidDataException("A9 missing "+name);
            void Press(string name)
            {
                click(Get<Button>(name));
                window.UpdateLayout();
            }
            async Task Settle()
            {
                for (int i=0;i<400 && page.IsWorking;i++) await Task.Delay(25);
                require(!page.IsWorking,"A9 read settled");
                window.UpdateLayout();
            }
            var starts=new List<ProcessStartInfo>();
            var browser=Editor with {Name="Google Chrome",Publisher="Google LLC",Version="132.0",
                Key="Chrome",Bytes=388_000_000,WindowsInstaller=false};
            AppInventory inventory=new([Editor,browser,
                new(RegistryHive.CurrentUser,RegistryView.Registry32,"audio","Aurora Audio","Aurora","2.0"),
                new(RegistryHive.LocalMachine,RegistryView.Registry64,"atlas","Atlas Studio","Atlas","3.4","20250219",874_000_000),
                new(RegistryHive.CurrentUser,RegistryView.Registry32,"note","Paper Notes","Paper","1.1","20240511",650_000_000)]);
            page.Configure(new(_=>inventory,_=>Editor.Name,starts.Add,roots));
            ((CheckBox)window.FindName("DeepMode")).IsChecked=true;
            click((Button)window.FindName("NavApps"));
            await Settle();
            var installed=Get<ListBox>("InstalledList");
            var search=Get<TextBox>("Search");
            var proceed=Get<Button>("Proceed");
            var notice=Get<TextBlock>("Notice");
            require(page.IsVisible && installed.Items.Count==5 && !proceed.IsEnabled,"A9 real navigation, no automatic selection");
            Get<ComboBox>("Sort").SelectedIndex=1;
            require(installed.Items[0] is AppEntry {Name:"Atlas Studio"} && installed.Items[4] is AppEntry {Bytes:null},
                "A9 known estimates first");
            installed.SelectedItem=Editor;
            window.UpdateLayout();
            save("apps9",window);
            search.Text="aster labs";
            require(installed.Items.Count==1 && !proceed.IsEnabled,"A9 search invalidates previous selection");
            installed.SelectedIndex=0;
            window.Width=920;
            window.Height=620;
            window.UpdateLayout();
            Press("Proceed");
            require(Get<FrameworkElement>("Confirmation").IsVisible && Get<TextBlock>("Identity").Text.Contains(Code) &&
                starts.Count==0,"U9 confirmation identifies one registry entry before dispatch");
            save("appsConfirm9",window);
            Press("Dismiss");
            require(starts.Count==0 && proceed.IsEnabled,"U9 dismiss leaves no dispatch");
            Press("Proceed");
            Press("Confirm");
            await Settle();
            require(starts is [var start] && start.ArgumentList.SequenceEqual(new[]{"/x",Code}) &&
                !proceed.IsEnabled && notice.Text.Contains("重新整理"),"U9 simulated handoff awaits refresh");
            Press("Refresh");
            await Settle();
            require(notice.Text.Contains("仍在") && starts.Count==1,"U9 program still listed, no retry");
            inventory=new([browser],1);
            Press("CacheTab");
            await Settle();
            var cache=Get<ListBox>("CacheList");
            require(cache.Items.Count==0 && !proceed.IsEnabled && notice.Text.Contains("不完整") &&
                notice.Text.Contains("無法確認"),"U9 R9 partial inventory withholds conclusion and cache");
            inventory=new([browser]);
            Press("Refresh");
            await Settle();
            var leaf=Path.Combine(roots.Roaming,@"Slack\Cache");
            require(cache.Items is [AppCache { Bytes:73 } item] && item.Path==leaf && !proceed.IsEnabled,
                "R9 first complete read recognizes only orphan leaf");
            cache.SelectedIndex=0;
            window.UpdateLayout();
            save("appsCaches9",window);
            Press("Proceed");
            await Settle();
            var busy=(FrameworkElement)window.FindName("BusyPanel");
            for (int i=0;i<400 && busy.IsVisible;i++) await Task.Delay(25);
            window.UpdateLayout();
            require(!busy.IsVisible && !page.IsVisible && ((TextBox)window.FindName("Target")).Text==leaf &&
                ((CheckBox)window.FindName("DeepMode")).IsChecked==false &&
                window.FindName("PreviewList") is ListBox { IsVisible:true,Items.Count:1 } &&
                ((TextBlock)window.FindName("SelectedSize")).Text=="0 B" && bin.Calls.Count==0 && starts.Count==1,
                "R9 single leaf reaches existing preview unchecked, no deep scan or cleanup");
        }
        finally { window.Close(); }
    }
}
