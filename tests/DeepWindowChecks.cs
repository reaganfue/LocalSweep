using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using LocalSweep;

internal static class DeepWindowChecks
{
    internal static async Task Run(Action<bool,string> require,Action<ButtonBase> click,Action<string,Window> save)
    {
        var folder=Directory.CreateDirectory(Path.GetFullPath(Path.Combine("artifacts","advanced",
            Guid.NewGuid().ToString("N")))).FullName;
        string Full(string path)=>Path.Combine(folder,path);
        var roots=new RuleRoots(Full("Local"),Full("Roaming"),folder,Full("Windows"),Full("ProgramData"));
        var files=new[]{@"Local\D3DSCache\compiled.bin",@"Downloads\desktop.msix",
            @"Downloads\report.xlsx",@"project\package.json",@"project\.next\cache\webpack\build\0.pack"};
        var original=files.ToDictionary(path=>path,path=>path.EndsWith(".msix") ? InstallerChecks.Package() : new byte[120]);
        foreach (var path in files)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Full(path))!);
            File.WriteAllBytes(Full(path),original[path]);
            File.SetCreationTimeUtc(Full(path),DateTime.UtcNow.AddDays(-120));
            File.SetLastWriteTimeUtc(Full(path),DateTime.UtcNow.AddDays(-120));
        }
        var test=new TestBin();
        var win=new MainWindow(new Scanner(){Locations=roots},test);
        T Get<T>(string name,FrameworkElement? parent=null) where T:FrameworkElement =>
            (parent??win).FindName(name) as T ?? throw new InvalidDataException(name+" missing");
        void Press(string name,FrameworkElement? parent=null)=>click(Get<Button>(name,parent));
        async Task Wait()
        {
            for(int i=0;i<400 && Get<FrameworkElement>("BusyPanel").IsVisible;i++) await Task.Delay(25);
            require(!Get<FrameworkElement>("BusyPanel").IsVisible,"D8 settled");
            win.UpdateLayout();
        }
        try
        {
            win.Show();
            win.UpdateLayout();
            var extended=new ExtendedWindow(false,new(),folder,[folder]);
            try
            {
                extended.Show();
                extended.UpdateLayout();
                require(new[]{extended.Electron,extended.AI,extended.Packages,extended.VirtualDisks,extended.NvidiaOta,
                    extended.UnityLibrary}.All(item=>item.IsChecked==false) && !extended.NvidiaOta.IsEnabled &&
                    extended.ExtraFlags.IsVisible && !extended.UnityLibrary.IsVisible,"R20 expanded options start off");
                extended.SystemScope.IsChecked=true;
                require(extended.NvidiaOta.IsEnabled,"R20 OTA additionally needs system");
                extended.NvidiaOta.IsChecked=true;
                extended.SystemScope.IsChecked=false;
                require(extended.NvidiaOta.IsChecked==false && !extended.NvidiaOta.IsEnabled,"R20 system opt out clears OTA");
                save("extended20",extended);
                extended.Mode.SelectedIndex=1;
                extended.UpdateLayout();
                require(extended.UnityLibrary.IsVisible && !extended.ExtraFlags.IsVisible,"R20 Unity in project mode only");
            }
            finally {extended.Close();}
            var held=new TargetSpec(Full(@"docker_data.vhdx"),"Docker Desktop","虛擬磁碟",false,()=>false,
                ReviewKind.Storage,"由 Docker Desktop 管理。"){Cost="僅查看",InventoryBytes=2097152};
            var inventory=new ExtendedWindow(false,new(),folder,[folder],[held]);
            try
            {
                inventory.Show();
                using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(10));
                while(inventory.Results.Items.Count==0) await Task.Delay(25,timeout.Token);
                inventory.Results.SelectedIndex=0;
                click(inventory.Select);
                inventory.UpdateLayout();
                require(inventory.Guide.IsVisible && !inventory.Review.IsEnabled && inventory.Detail.Text.Contains("2 MiB") &&
                    inventory.Detail.Text.Contains("僅查看"),"R20 read-only handoff cannot be selected or submitted");
                save("inventory20",inventory);
            }
            finally {inventory.Close();}
            var option=Get<CheckBox>("DeepMode");
            require(option.IsVisible && option.IsChecked==false,"D8 opt-in default");
            Get<TextBox>("Target").Text=folder;
            option.IsChecked=true;
            Press("StartScan");
            await Wait();
            Press("NavPreview");
            win.UpdateLayout();
            var list=Get<ListBox>("PreviewList");
            require(list.Items.Count==3 && Get<TextBlock>("SelectedSize").Text=="0 B" &&
                Get<TextBlock>("PreviewNote").Text.Contains("深層"),"D8 only recognized leaves appear unchecked");
            save("deep8",win);
            Press("SelectVisible");
            int selected=list.Items.Cast<CandidateRow>().Count(row=>row.File.CanSelect);
            require(selected>=2 && Get<TextBlock>("SelectedSize").Text==Units.Format((selected-1)*120+original[files[1]].Length),
                "D8 skip held build tools");
            option.IsChecked=false;
            Press("NavSimulation");
            win.UpdateLayout();
            var plan=Get<UserControl>("Simulation");
            Press("RunSimulation",plan);
            await Wait();
            Exception? failure=null;
            bool seen=false;
            var action=win.Dispatcher.InvokeAsync(()=>
            {
                var dialog=win.OwnedWindows.Cast<Window>().SingleOrDefault();
                try
                {
                    if (dialog==null) throw new InvalidDataException("Missing confirmation");
                    seen=true;
                    var note=Get<TextBlock>("ExtraText",dialog).Text;
                    require(note.Contains("顯示卡") && note.Contains("安裝") && (selected==2 || note.Contains("專案")),
                        "I8 mixed batch discloses all impacts");
                    var yes=Get<Button>("Accept",dialog);
                    Get<CheckBox>("Acknowledge",dialog).IsChecked=true;
                    require(!yes.IsEnabled && test.Calls.Count==0,"I8 general consent insufficient");
                    Get<CheckBox>("ExtraConsent",dialog).IsChecked=true;
                    save("deepConsent8",dialog);
                    click(yes);
                }
                catch(Exception e) {failure=e;}
                finally {if (dialog?.IsVisible==true) dialog.Close();}
            },DispatcherPriority.ContextIdle);
            Press("PrepareCleanup",plan);
            if (!seen) action.Abort();
            if (failure!=null) throw failure;
            require(seen,"D8 modal for mixed batch");
            await Wait();
            Press("NavPreview");
            require(option.IsChecked==true && list.Items.Count==3 && test.Calls.Count==selected &&
                test.Calls.All(i=>i.Confirmed),"D8 mock dispatch and rescan use original mode");
            require(files.All(f=>File.ReadAllBytes(Full(f)).SequenceEqual(original[f])),"S no fixture moved or removed");
        }
        finally {win.Close();}
    }
}
