using LocalSweep;
using System.Reflection;
using System.IO;
using System.Windows.Controls;
using System.Windows;

internal static class ParityMaintenanceChecks
{
    internal static async Task Run(string directory,Action<string,bool> check)
    {
        var window=typeof(MaintenanceWindow);
        var flags=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
        check("optimize.batch: GUI exposes run checked tasks",window.GetField("RunBatch",flags)!=null);
        check("clean.node: independent advanced entry",window.GetField("CacheOptions",flags)!=null);
        check("clean.delivery: verified removals accepted",
            MaintenanceCommand.Parse("delivery-clear","delivery-clear:2:2:91").State=="Completed");
        check("clean.delivery: one fixed UAC action",
            MaintenanceElevation.Supports(new("delivery-clear","Test","","",true,true)));
        var choices=OwnerCache.Choices();
        check("clean.node: isolated unselected irreversible actions",choices.Select(i=>i.Id).SequenceEqual(["npm","pnpm","delivery-clear"])
            && choices.All(i=>i.Changes && !i.CanBatch && MaintenanceWindow.Confirmation(i).Contains("無法復原")));
        var excludes=new Exclusions();
        excludes.Add(Path.Combine(directory,"keep"));
        check("clean.delivery: missing or nonempty exclusion snapshot blocks",
            OwnerCache.Restriction(DeliveryCache.Id,excludes,true)!=null &&
            OwnerCache.Restriction(DeliveryCache.Id,null,true)!=null &&
            OwnerCache.Restriction(DeliveryCache.Id,new(),false)==null);
        check("clean.node: read only never prompts or invokes owner", (await MaintenanceService.RunCacheAsync(
            "npm",new(),false,_=>throw new InvalidOperationException(),default)).State=="Blocked");
        check("clean.delivery: reject malformed quantities and partial receipt",
            new[]{"delivery-clear:2:3:21","delivery-clear:0:0:0","delivery-clear:2:2:0",
                "delivery-clear:2:1:40","delivery-clear:1:1:8:extra"}.All(r=>DeliveryCache.Parse(r).State=="Unknown"));
        var a=new DeliveryCache.Entry("A1",1,false,30);
        var b=a with {Key="B2"};
        var old=new DeliveryCache.Plan(directory,[a,b]);
        bool Invalid(DeliveryCache.Plan plan)
        {
            try { DeliveryCache.Validate(plan); return false; } catch(InvalidDataException) { return true; }
        }
        check("clean.delivery: duplicate or blank IDs refused",
            Invalid(new(directory,[a,a with {Key="a1"}])) && Invalid(new(directory,[a with {Key=""}])));
        var cmd=DeliveryCache.Command(directory,a);
        check("clean.delivery: explicit ID, status guard, no broad fallback",
            !cmd.UseShellExecute && cmd.Environment["LS_FILE_ID"]=="A1" && cmd.ArgumentList[^1].Contains("deletePinned=$false")
            && cmd.ArgumentList[^1].Contains("fileId=[string]$id") && cmd.ArgumentList[^1].Contains("Status -ne 1")
            && !DeliveryCache.Command().ArgumentList[^1].Contains("Invoke-CimMethod"));
        var sent=new List<string>();
        Task<string> Send(DeliveryCache.Entry entry,CancellationToken token)
        {
            sent.Add(entry.Key);return Task.FromResult("submitted");
        }
        foreach(var changed in new[]{a with {Key="C3"},a with {Pinned=true},a with {Status=2},a with {Bytes=29}})
        {
            var state=await DeliveryCache.SubmitAsync(old,_=>Task.FromResult(new DeliveryCache.Plan(directory,[changed,b])),Send,default);
            check("clean.delivery: swapped, pinned, sharing or resized blocked "+changed,state.State=="Blocked" && sent.Count==0);
        }
        int reads=0;
        var later=a with {Key="X"};
        var receipt=await DeliveryCache.SubmitAsync(old,_=>Task.FromResult(new DeliveryCache.Plan(directory,
            reads++==0 ? [a,b,later] : [later])),Send,default);
        check("clean.delivery: only confirmed IDs submitted and measured",sent.SequenceEqual(["A1","B2"]) &&
            receipt is { State:"Completed",Evidence:"delivery-clear:2:2:60"});
        sent.Clear();
        reads=0;
        receipt=await DeliveryCache.SubmitAsync(old,_=>Task.FromResult(reads++==0 ? old : new(directory,[b])),
            (entry,ct)=>entry==a ? Send(entry,ct) : Task.FromResult("changed"),default);
        check("clean.delivery: late pin stops and reports partial",receipt is {State:"Unknown",Evidence:"delivery-clear:2:1:30"}
            && sent.SequenceEqual(["A1"]));

        var dns=new MaintenanceItem("dns","DNS","","",true,true);
        var diag=new MaintenanceItem("startup","Startup","","",false,false);
        var results=new List<string>();
        foreach(var state in new[]{"Cancelled","Unknown","Failed","Blocked","Completed"})
        {
            results.Clear();sent.Clear();
            await MaintenanceBatch.RunAsync([dns,diag],(item,_)=>
            {
                sent.Add(item.Id);
                return Task.FromResult(new MaintenanceResult(item.Id,state,null,"test"));
            },(_,r)=>results.Add(r.State),default);
            check("optimize.batch: next task after "+state,results.Count==2 && (state=="Completed"
                ? sent.SequenceEqual(["dns","startup"]) : sent.SequenceEqual(["dns"]) && results[1]=="Blocked"));
        }
        using var stop=new CancellationTokenSource();
        sent.Clear();results.Clear();
        await MaintenanceBatch.RunAsync([dns,diag],(item,_)=>
        {
            sent.Add(item.Id);stop.Cancel();
            return Task.FromResult(new MaintenanceResult(item.Id,"Completed",0,"test"));
        },(_,r)=>results.Add(r.State),stop.Token);
        check("optimize.batch: cancel between tasks preserves success",sent.SequenceEqual(["dns"]) &&
            results.SequenceEqual(["Completed","Blocked"]));
        foreach(var unsafeItem in choices.Append(dns with {Id="sfc"}).Append(dns))
        {
            sent.Clear();
            await MaintenanceBatch.RunAsync([dns,unsafeItem],(item,_)=>
            {
                sent.Add(item.Id);throw new InvalidOperationException();
            },(_,_)=>{},default);
            check("optimize.batch: rejects reserved or duplicate "+unsafeItem.Id,sent.Count==0);
        }
    }

    internal static async Task Windows(MaintenancePreview data,Action<string,bool> check,Action<string,Window> save)
    {
        var calls=new List<string>();
        bool approve=false;
        var view=new MaintenanceWindow(true,()=>data,(item,_,_)=>
        {
            calls.Add(item.Id);
            return Task.FromResult(new MaintenanceResult(item.Id,"Cancelled",null,"測試取消"));
        }) { CacheExclusions=new(),ConfirmBatch=message=>approve && message.Contains("DNS") && message.Contains("ARP") };
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            view.Show();
            async Task Ready()
            {
                while(!view.CacheOptions.IsEnabled || view.Tasks.Items.Count==0) await Task.Delay(20,timeout.Token);
                view.UpdateLayout();
            }
            await Ready();
            static void Click(Button button)=>button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var dns=data.Items.Single(i=>i.Id=="dns");
            var arp=data.Items.Single(i=>i.Id=="arp");
            void Choose(MaintenanceItem row)
            {
                view.Tasks.ScrollIntoView(row);
                view.UpdateLayout();
                var container=(ListBoxItem)view.Tasks.ItemContainerGenerator.ContainerFromItem(row);
                var box=FindBox(container) ?? throw new InvalidDataException("缺少可勾選的維護項目");
                box.SetCurrentValue(CheckBox.IsCheckedProperty,true);
                box.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
                static CheckBox? FindBox(System.Windows.DependencyObject visual)
                {
                    if(visual is CheckBox match) return match;
                    for(int i=0;i<System.Windows.Media.VisualTreeHelper.GetChildrenCount(visual);i++)
                        if(FindBox(System.Windows.Media.VisualTreeHelper.GetChild(visual,i)) is {} child) return child;
                    return null;
                }
            }
            Choose(dns); Choose(arp);
            view.Tasks.SelectedItem=dns;
            view.Tasks.ScrollIntoView(dns);
            view.UpdateLayout();
            check("optimize.batch: checked mode displaces single action",view.RunBatch.IsEnabled &&
                view.RunBatch.IsVisible && !view.Execute.IsVisible);
            save("maintenanceBatch",view);
            Click(view.RunBatch);
            check("optimize.batch: no approval no dispatch",calls.Count==0);
            approve=true;Click(view.RunBatch);
            await Ready();
            check("optimize.batch: denied elevation does not send next task",calls.SequenceEqual(["dns"]) &&
                view.CompletedResults.Select(r=>r.State).SequenceEqual(["Cancelled","Blocked"]) &&
                !view.RunBatch.IsVisible && view.Execute.IsVisible);
            Click(view.CacheOptions);await Ready();
            save("cacheEntry",view);
            check("clean.node: three cache choices",view.Tasks.Items.Count==3);
            check("clean.node: empty selection index "+view.Tasks.SelectedIndex,view.Tasks.SelectedIndex==-1);
            check("clean.node: unselected action disabled",!view.Execute.IsEnabled);
            check("clean.node: no residual batch",!view.RunBatch.IsVisible);
            check("clean.node: no residual selection "+(view.Tasks.SelectedItem as MaintenanceItem)?.Id,view.Tasks.SelectedItem==null);
            check("clean.node: explicit entry never preselects",view.Tasks.SelectedItem==null &&
                !view.Execute.IsEnabled && !view.RunBatch.IsVisible && view.Tasks.Items.Count==3);
            view.Tasks.SelectedIndex=0;
            check("clean.node: no invocation from viewing",view.Execute.IsEnabled && view.Impact.Text.Contains("無法復原")
                && calls.Count==1 && !view.RunBatch.IsVisible);
            view.Tasks.SelectedIndex=2;
            view.UpdateLayout();
            check("clean.delivery: distinct shielded action",view.Execute.IsEnabled && view.Shield.IsVisible && !view.RunBatch.IsVisible);
            save("maintenanceCaches",view);
        }
        finally {view.Close();}
    }
}
