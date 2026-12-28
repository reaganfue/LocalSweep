using LocalSweep;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;

internal static class CategoryWindowChecks
{
    private static IEnumerable<T> Controls<T>(DependencyObject parent) where T:FrameworkElement
    {
        for (int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++)
        {
            var child=VisualTreeHelper.GetChild(parent,i);
            if (child is T match) yield return match;
            foreach (var nested in Controls<T>(child)) yield return nested;
        }
    }

    internal static async Task Run(Action<bool,string> require,Action<ButtonBase> click,Action<string,Window> save)
    {
        string root=Directory.CreateDirectory(Path.GetFullPath(Path.Combine("artifacts","categories",
            Guid.NewGuid().ToString("N")))).FullName;
        using var self=System.Diagnostics.Process.GetCurrentProcess();
        var when=DateTime.UtcNow.AddDays(-100);
        Rule Sample(string group,string category,string name,int size,RuleAccess access=RuleAccess.Recycle,string owner="")
        {
            string dir=Directory.CreateDirectory(Path.Combine(root,category)).FullName;
            string file=Path.Combine(dir,name);
            File.WriteAllBytes(file,new byte[size]);
            File.SetCreationTimeUtc(file,when);
            File.SetLastWriteTimeUtc(file,when);
            return new(dir,category,access switch
            {
                RuleAccess.Confirm=>"下次使用可能需要重新編譯。",
                RuleAccess.AnalyzeOnly=>"更新可能尚未安裝完成。",
                _=>"網頁快取，之後可能需要重新下載。"
            }) { Id=name, Group=group, Access=access, Owners=owner, Impact=Impact.Rebuildable };
        }
        Rule[] rules=[
            Sample("瀏覽器","Chrome 快取","index",300),
            Sample("瀏覽器","Firefox 快取","entries",180),
            Sample("瀏覽器","Edge 快取","cache.data",240,owner:self.ProcessName),
            Sample("Windows","Windows Update 下載","package.cab",160,RuleAccess.AnalyzeOnly),
            Sample("顯示卡","NVIDIA 著色器快取","shader.log",120,RuleAccess.Confirm)
        ];
        string[] Snapshot()=>Directory.GetFiles(root,"*",SearchOption.AllDirectories).Order().Select(path=>
            $"{path}|{File.GetCreationTimeUtc(path).Ticks}|{File.GetLastWriteTimeUtc(path).Ticks}|{Convert.ToHexString(File.ReadAllBytes(path))}").ToArray();
        var before=Snapshot();
        var bin=new TestBin();
        var win=new MainWindow(new Scanner(rules),bin);
        T Get<T>(string key,FrameworkElement? view=null) where T:FrameworkElement =>
            (view??win).FindName(key) as T ?? throw new InvalidDataException("Missing "+key);
        void Press(string name,FrameworkElement? owner=null)=>click(Get<Button>(name,owner));
        async Task Wait()
        {
            var busy=Get<FrameworkElement>("BusyPanel");
            for(int i=0;i<400 && busy.IsVisible;i++) await Task.Delay(25);
            require(!busy.IsVisible,"F7.7 operation settled");
            win.UpdateLayout();
        }
        void Modal(Button button,Action<Window> inspect)
        {
            Exception? error=null;
            bool seen=false;
            var task=win.Dispatcher.InvokeAsync(()=>
            {
                var dialog=win.OwnedWindows.Cast<Window>().SingleOrDefault();
                try
                {
                    if (dialog==null) throw new InvalidDataException("Missing modal");
                    dialog.UpdateLayout();
                    inspect(dialog);
                    seen=true;
                }
                catch(Exception ex) { error=ex; }
                finally { if (dialog?.IsVisible==true) dialog.Close(); }
            },DispatcherPriority.ContextIdle);
            click(button);
            if (!seen) {task.Abort();throw error ?? new InvalidDataException("Dialog not shown");}
        }
        try
        {
            win.Show();
            Get<TextBox>("Target").Text=root;
            Press("StartScan");
            await Wait();
            Press("NavPreview");
            win.UpdateLayout();
            string Display(string name)=>Get<TextBlock>(name).Text;
            var tree=Get<TreeView>("CategoryTree");
            var list=Get<ListBox>("PreviewList");
            var browser=tree.Items.Cast<CategoryNode>().Single(g=>g.Name=="瀏覽器");
            var branch=(TreeViewItem)tree.ItemContainerGenerator.ContainerFromItem(browser);
            branch.IsExpanded=true;
            win.UpdateLayout();
            var group=Controls<CheckBox>(tree).Single(b=>b.DataContext==browser);
            var chrome=browser.Children.Single(c=>c.Name=="Chrome 快取");
            var child=Controls<CheckBox>(tree).Single(b=>b.DataContext==chrome);
            require(tree.Items.Count==3 && browser.Children.Length==3 && list.Items.Count==5 &&
                Display("IdentifiedSize")=="1000 B" && Display("ActionableSize")=="600 B" &&
                Display("AnalysisOnlySize")=="160 B" && Display("HeldSize")=="240 B" &&
                Display("SelectedSize")=="0 B","F7.6 distinct capacities, initially clear");
            require(Controls<CheckBox>(tree).Count(c=>c.Name=="CategoryCheck" && !c.IsEnabled)==2 &&
                Controls<CheckBox>(list).Any(c=>c.Name=="ChooseFile" && !c.IsEnabled),"F7.6 analysis and held checkboxes disabled");
            click(child);
            win.UpdateLayout();
            require(group.IsChecked==null && child.IsChecked==true && Display("SelectedSize")=="300 B",
                "F7.6 child reflects partial group");
            save("categories7",win);
            click(group);
            require(Display("SelectedSize")=="480 B" && group.IsChecked==true,"F7.6 group skips live owner");
            branch.IsSelected=true;
            win.UpdateLayout();
            require(list.Items.Count==3 && Display("IdentifiedSize")=="1000 B","F7.6 group filter leaves totals intact");
            Modal(Controls<Button>(list).First(b=>b.Name=="ShowDetails" && b.DataContext is CandidateRow {File.CanSelect:false}),
                dialog=>
                {
                    require(Get<TextBlock>("AccessNote",dialog).Text.Contains("重新掃描"),"F7.6 blocked detail includes remedy");
                    save("held7",dialog);
                });
            var leaf=(TreeViewItem)branch.ItemContainerGenerator.ContainerFromItem(chrome);
            leaf.IsSelected=true;
            win.UpdateLayout();
            require(list.Items.Count==1 && Display("SelectedSize")=="480 B","F7.6 leaf filter preserves other checks");
            Press("ClearSelected");
            Press("SelectVisible");
            require(Display("SelectedSize")=="300 B","F7.6 select only current leaf");
            Get<ComboBox>("Categories").SelectedIndex=0;
            Press("SelectVisible");
            require(Display("SelectedSize")=="600 B","F7.6 select all skips held and analysis");
            win.Width=920;
            win.Height=620;
            save("categoriesCompact7",win);
            Press("NavSimulation");
            var page=Get<UserControl>("Simulation");
            require(Get<Button>("RunSimulation",page).IsEnabled && Get<TextBlock>("SelectedBytes",page).Text=="600 B",
                "F7.7 simulation receives eligible selection");
            win.UpdateLayout();
            Press("RunSimulation",page);
            await Wait();
            Press("Deep",page);
            Get<TextBox>("Query",page).Text="index";
            var prepare=Get<Button>("PrepareCleanup",page);
            foreach (var accept in new[]{false,true})
                Modal(prepare,dialog=>
                {
                    var yes=Get<Button>("Accept",dialog);
                    var extra=Get<CheckBox>("ExtraConsent",dialog);
                    require(!yes.IsEnabled && extra.IsVisible && extra.IsChecked==false &&
                        Get<ListBox>("Files",dialog).Items.Count==3,"F7.4 hidden GPU diagnostic requires new consent");
                    var standard=Get<CheckBox>("Acknowledge",dialog);
                    DpiChecks.Resize(dialog,accept?144:192,544,430,require);
                    var decline=Get<Button>("Decline",dialog);
                    require(decline.IsCancel && !yes.IsDefault && DpiChecks.Inside(dialog,decline) &&
                        DpiChecks.Inside(dialog,extra) && DpiChecks.Inside(dialog,standard),
                        "F12 scaled consent and cancel remain reachable");
                    standard.IsChecked=true;
                    require(!yes.IsEnabled,"F7.4 general consent insufficient");
                    extra.IsChecked=true;
                    standard.IsChecked=false;
                    require(!yes.IsEnabled,"F7.4 extra consent alone insufficient");
                    standard.IsChecked=true;
                    require(yes.IsEnabled && bin.Calls.Count==0,"F7.4 separate approvals required each time");
                    require(DpiChecks.Inside(dialog,yes),"F12 scaled confirmation reachable only after both approvals");
                    if (!accept) save("consent192",dialog);
                    save("consent7",dialog);
                    Press(accept?"Accept":"Decline",dialog);
                });
            await Wait();
            require(bin.Calls.Count==3 && bin.Calls.Sum(i=>i.File.Size)==600 &&
                bin.Calls.Single(i=>i.Name=="shader.log").Confirmed,"F7.7 only confirmed eligible set reaches mock");
            require(before.SequenceEqual(Snapshot()),"F7.7 files unchanged after category flow");
        }
        finally {win.Close();}
    }
}
