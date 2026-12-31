using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using LocalSweep;
using Microsoft.Win32;

internal static class InstallationSizeChecks
{
    private const long Limit=10L*1024*1024*1024;
    private static RemovalItem Desktop(string name,long? estimate)
    {
        var registration=new AppEntry(RegistryHive.LocalMachine,RegistryView.Registry64,name,name,"Aster","1.0",Bytes:estimate);
        return new(name,name,"合成桌面程式","1.0","Aster",Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),name),
            estimate is >0 and <=Limit ? estimate : null,"EXE"){Registration=registration,Command="private-"+name};
    }
    private static RemovalItem Store()
    {
        const string id="Aster.Example_1.2.3.4_x64__abcdefghijklm";
        return new("Aster.Example",id,"合成商店套件","1.2.3.4","CN=Aster",
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"WindowsApps",id),
            null,"AppX"){Family="Aster.Example_abcdefghijklm"};
    }
    private static RemovalCatalog Size(RemovalCatalog list,Exclusions? excluded,
        Func<RemovalItem,Exclusions,CancellationToken,long?> measure,CancellationToken token=default)
    {
        var method=typeof(RemovalCatalog).Assembly.GetType("LocalSweep.InstallationSizes")?
            .GetMethod("Apply",BindingFlags.Static|BindingFlags.NonPublic);
        return method?.Invoke(null,[list,excluded,token,measure]) as RemovalCatalog ?? list;
    }

    internal static void Run(Action<string,bool> check)
    {
        var estimated=Desktop("Aster Studio",Limit);
        var big=Desktop("Orchid Editor",Limit+1);
        var empty=Desktop("Pear Reader",0);
        var missing=Desktop("Maple Viewer",null);
        var store=Store();
        var list=new RemovalCatalog([estimated,big,empty,missing,store]);
        var seen=new List<string>();
        long? Measure(RemovalItem row,Exclusions excluded,CancellationToken token)
        {
            seen.Add(row.Name);
            if(row==missing) throw new UnauthorizedAccessException();
            return row==empty ? 0 : row==big ? Limit+17 : 1024;
        }
        var sized=Size(list,new(),Measure);
        var data=JsonSerializer.SerializeToElement(sized);
        var items=data.GetProperty("Items").EnumerateArray().ToArray();
        bool Has(RemovalItem item,string source,long? bytes)=>items.Any(x=>x.GetProperty("Id").GetString()==item.Id &&
            x.TryGetProperty("SizeSource",out var field) && field.GetString()==source &&
            x.GetProperty("SizeBytes").Deserialize<long?>()==bytes && x.TryGetProperty("SizeNote",out var note) &&
            !string.IsNullOrWhiteSpace(note.GetString()));
        check("R2.1 estimate through 10 GiB, larger registration and Store measured",
            seen.Count==4 && !seen.Contains(estimated.Name) && Has(estimated,"Estimated",Limit) &&
            Has(big,"Measured",Limit+17) && Has(store,"Measured",1024));
        check("R2.1 a complete empty directory differs from denied measurement",
            Has(empty,"Measured",0) && Has(missing,"Unknown",null));
        check("R2.2 size sorting and JSON agree, raw command remains private",
            sized.Search("",0).SequenceEqual([big,estimated,store,empty,missing]) &&
            items.Select(i=>i.GetProperty("Id").GetString()).SequenceEqual(sized.Search("",0).Select(x=>x.Id)) &&
            !data.GetRawText().Contains("private-"));
        check("R2.2 report never replaces dispatch identity or execution order",
            sized.Items.SequenceEqual(list.Items) && sized.Current(big) && list.Current(big) &&
            !sized.Current(big with {Command="changed"}) && !sized.Current(big with {SizeBytes=17}));
        var hidden=Desktop("Helper",null) with {Hidden=true,Path="",QuietCommand=big.Path+@"\setup.exe"};
        var shared=new RemovalCatalog([big,hidden]);
        var exclusions=new Exclusions();
        exclusions.Add(Path.Combine(big.Path,"keep"));
        seen.Clear();
        foreach(var denied in new[]{shared,new([big],1),new([big],0,"missing"),
            new([store with {Family="other"}]),new([big with {Restriction="protected"}]),
            new([big with {Type="Steam"}]),new([big with {Path=big.Path+" Other"}])})
            Size(denied,new(),Measure);
        Size(new([big]),exclusions,Measure);
        Size(new([big]),null,Measure);
        check("R2.1 shared, partial, invalid, protected, excluded and untrusted configuration never measured",
            seen.Count==0 && Has(big,"Measured",Limit+17));
        using var stop=new CancellationTokenSource();
        bool cancelled=false;
        try {Size(new([big]),new(),(_,_,_)=>{stop.Cancel();return 1;},stop.Token);}
        catch(TargetInvocationException ex) when(ex.InnerException is OperationCanceledException) {cancelled=true;}
        check("R2.1 late cancellation discards the measured result",cancelled);
        check("R2.2 existing A9 zero estimate remains distinct from missing and measured sources",
            empty.Registration!.Amount=="0 B" && missing.Registration!.Amount=="未知" &&
            new AppInventory([missing.Registration,empty.Registration]).Search("",AppOrder.Size)[0]==empty.Registration &&
            Has(empty,"Measured",0) && Has(missing,"Unknown",null));
    }

    internal static async Task Window(Action<bool,string> check,Action<string,Window> save)
    {
        var estimate=Desktop("Aster Studio",1048576);
        var big=Desktop("Orchid Editor",Limit+1);
        var unavailable=Desktop("Maple Viewer",null);
        var list=new RemovalCatalog([estimate,big,unavailable]);
        int reads=0,measurements=0;
        string? export=null;
        var flow=new RemovalFlow((_,_)=>{Interlocked.Increment(ref reads);return list;},_=>throw new InvalidOperationException(),
            (_,_)=>throw new InvalidOperationException());
        var cache=new RemovalListCache(TimeProvider.System);
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(12));
        async Task<AdvancedAppsWindow> Open(Exclusions rules)
        {
            var window=new AdvancedAppsWindow(false,flow,null){ListCache=cache,SaveReport=(_,o)=>export=JsonSerializer.Serialize(o)};
            const BindingFlags flags=BindingFlags.NonPublic|BindingFlags.Instance;
            Func<RemovalItem,Exclusions,CancellationToken,long?> measure=(item,_,_)=>{
                Interlocked.Increment(ref measurements);
                return item==big ? 3L*1024*1024*1024 : null;
            };
            window.GetType().GetProperty("SizeExclusions",flags)?.SetValue(window,rules);
            window.GetType().GetProperty("MeasureSize",flags)?.SetValue(window,measure);
            window.Show();
            while(!window.Scan.IsEnabled || window.Apps.Items.Count==0) await Task.Delay(15,stop.Token);
            window.UpdateLayout();
            return window;
        }
        var view=await Open(new());
        try
        {
            check(view.Details.Text.Contains(big.Name) && view.Details.Text.Contains("量測") &&
                view.Sort.Text.Contains("容量") && !view.Preview.IsEnabled,"R2.2 visible measured leader, no automatic selection");
            save("applicationSizes",view);
            view.Apps.SelectedIndex=1;
            check(view.Details.Text.Contains("登錄估值"),"R2.2 estimated row source");
            view.Apps.SelectedIndex=2;
            check(view.Details.Text.Contains("未知"),"R2.2 unknown row explains limits");
            view.Query.Text="Maple";
            view.ExportApps.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var items=JsonDocument.Parse(export!).RootElement.GetProperty("result").GetProperty("Items");
            check(items.GetArrayLength()==3 && items[0].GetProperty("SizeBytes").GetInt64()==3L*1024*1024*1024,
                "R2.2 export retains measured rows outside filter");
        }
        finally {view.Close();}
        var cached=await Open(new());
        try {check(reads==1 && measurements==2 && !cached.ExportApps.IsEnabled &&
            cached.Details.Text.Contains("量測"),"R2.2 same protection scope can reuse measured snapshot");}
        finally {cached.Close();}
        var excluded=new Exclusions();
        excluded.Add(big.Path);
        var refreshed=await Open(excluded);
        try {check(reads==2 && measurements==3 && refreshed.Details.Text.Contains(estimate.Name),
            "R2.2 exclusion change invalidates measured snapshot");}
        finally {refreshed.Close();}
    }
}
