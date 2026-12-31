using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace LocalSweep;

internal static class ExtendedSearch
{
    internal static string[] DefaultProjects()
    {
        var profile=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string[] folders=["Documents","Projects","Code","Development","Developer","workspace","github","repos","src"];
        return folders.Select(x=>Path.Combine(profile,x)).Concat([@"D:\Projects",@"D:\Code",@"D:\Development"])
            .Distinct(StringComparer.OrdinalIgnoreCase).Where(ExtendedRules.Folder).ToArray();
    }

    internal static IEnumerable<TargetSpec> Find(int mode,string root,bool system,bool media,CancellationToken stop,bool shaders=false)
        =>Find(mode,root,system,media,stop,new ExtendedOptions(Shaders:shaders));

    internal static IEnumerable<TargetSpec> Find(int mode,string root,bool system,bool media,CancellationToken stop,ExtendedOptions options)
    {
        var targets=mode switch
        {
            0=>ExtendedRules.Clean(system,media,stop,options),
            1=>ExtendedRules.Projects(Scanner.LocalDirectory(root),stop,options.Unity),
            2=>ExtendedRules.Installers(stop),
            _=>throw new ArgumentOutOfRangeException(nameof(mode))
        };
        var kind=mode==1 ? ReviewKind.Project : mode==2 ? ReviewKind.Installer : ReviewKind.Storage;
        return targets.Select(t=>new TargetSpec(t.Path,t.Category,t.Reason,t.Directory,t.StillValid,kind,t.Hold,t.Recycled)
            {InventoryBytes=t.InventoryBytes,Cost=t.Cost});
    }

    internal static IEnumerable<TargetSpec> Filter(IEnumerable<TargetSpec> items,Exclusions exclusions)
    {
        var descendants=exclusions.Entries;
        return items.Where(i=>!exclusions.Matches(i.Path) &&
            (!i.Directory || !descendants.Any(p=>Scanner.Within(p,i.Path)))).DistinctBy(i=>i.Path,StringComparer.OrdinalIgnoreCase);
    }
}

public partial class ExtendedWindow : Window
{
    private sealed class Line(TargetSpec spec,Action<bool> changed):INotifyPropertyChanged
    {
        internal TargetSpec Spec=>spec;
        public string Path=>spec.Path;
        public string Category=>spec.Category;
        public string Name=>System.IO.Path.GetFileName(Path);
        public bool Allowed=>spec.Hold==null;
        public string? Cost=>!Allowed ? "僅查看" : spec.Cost;
        public string Amount=>spec.InventoryBytes is long bytes ? Units.Format(bytes) :
            !Allowed ? "保留" : spec.Directory ? "整個目錄" : Size is long n ? Units.Format(n) : "待核對";
        public string Detail=>$"{Path}\n{Category}　{Cost}　{Amount}　{spec.Reason} {spec.Hold}";
        public long? Size {get;}=spec.InventoryBytes ?? Bytes(spec);
        internal string? GuideUrl=>Allowed ? null : Category switch
        {
            "Docker Desktop"=>"https://docs.docker.com/desktop/settings-and-maintenance/backup-and-restore/",
            "WSL"=>"https://learn.microsoft.com/en-us/windows/wsl/disk-space",
            "Ollama"=>"https://docs.ollama.com/faq",
            "Hugging Face"=>"https://huggingface.co/docs/huggingface_hub/guides/manage-cache",
            "Python pip"=>"https://pip.pypa.io/en/stable/topics/caching/",
            "uv"=>"https://docs.astral.sh/uv/concepts/cache/",
            "Conda"=>"https://docs.conda.io/projects/conda/en/latest/commands/clean.html",
            "Node npm" or "Node npx"=>"https://docs.npmjs.com/cli/v11/commands/npm-cache",
            "Rust Cargo"=>"https://doc.rust-lang.org/cargo/guide/cargo-home.html",
            _=>null
        };
        private static long? Bytes(TargetSpec spec)
        {
            try { return spec.Directory || spec.Hold!=null ? null : new FileInfo(spec.Path).Length; }
            catch {return null;}
        }
        private bool chosen;
        public bool Selected
        {
            get=>chosen;
            set
            {
                if (!Allowed || value==chosen) return;
                chosen=value;
                PropertyChanged?.Invoke(this,new(nameof(Selected)));
                changed(value);
            }
        }
        public event PropertyChangedEventHandler? PropertyChanged;
    }

    private readonly bool enabled;
    private readonly Exclusions excluded;
    private readonly string[] savedProjects;
    private readonly TargetSpec[]? fixedItems;
    private Line[] all=[],visible=[];
    private int selected;
    private CancellationTokenSource? pending;
    internal CleanupExecution? Order {get;private set;}

    internal ExtendedWindow(bool enabled,Exclusions excluded,string path,string[] projects,TargetSpec[]? items=null,int initial=0)
    {
        InitializeComponent();
        Viewport.Fit(this);
        this.enabled=enabled;
        this.excluded=excluded;
        fixedItems=items;
        savedProjects=projects.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        AllProjects.Content=$"掃描全部常用位置（{savedProjects.Length} 處）";
        AllProjects.ToolTip=string.Join(Environment.NewLine,savedProjects);
        var available=savedProjects.Length==0 ? ExtendedSearch.DefaultProjects() : savedProjects;
        Root.ItemsSource=available;
        Root.Text=projects.FirstOrDefault() ?? (path.Length==0 ? available.FirstOrDefault() ?? "" : path);
        Mode.SelectedIndex=items!=null ? 3 : initial;
        Mode.IsEnabled=items==null;
        Mode.SelectionChanged+=(_,_)=>Reset();
        foreach (var option in new[]{SystemScope,Media,Shaders,Electron,NvidiaOta,AI,Packages,VirtualDisks,UnityLibrary,AllProjects})
        {
            option.Checked+=(_,_)=>Reset();
            option.Unchecked+=(_,_)=>Reset();
        }
        Root.AddHandler(TextBox.TextChangedEvent,new TextChangedEventHandler((_,_)=>Reset()));
        Reset();
        if(items!=null) Loaded+=(_,_)=>ScanClick(this,new RoutedEventArgs());
    }

    private void Reset()
    {
        all=[];
        selected=0;
        Detail.Text=Notice.Text="";
        Guide.Visibility=Visibility.Collapsed;
        if (SystemScope.IsChecked!=true) NvidiaOta.IsChecked=false;
        Hint.Text=Mode.SelectedIndex switch
        {
            0=>"系統項目需管理員權限，NVIDIA OTA 另勾系統項目。遊戲媒體可能是唯一副本。模型、共用套件和虛擬磁碟僅供查看。",
            1=>"選擇專案根目錄，可從設定保存常用位置。整個目錄會一起移動，請停止編譯、同步及背景寫入。",
            2=>"預設下載資料夾第一層前 4,096 項中，最多列出 128 個建立及修改滿 14 天的 MSI，依大小排序。",
            _=>"只處理剛才指定的項目。請確認沒有私人文件，移動目錄前請先停止寫入。"
        };
        Flags.Visibility=ExtraFlags.Visibility=Mode.SelectedIndex==0 ? Visibility.Visible : Visibility.Collapsed;
        Folders.Visibility=UnityLibrary.Visibility=Mode.SelectedIndex==1 ? Visibility.Visible : Visibility.Collapsed;
        AllProjects.Visibility=Mode.SelectedIndex==1 && savedProjects.Length>1 ? Visibility.Visible : Visibility.Collapsed;
        if(Mode.SelectedIndex==1 && AllProjects.IsChecked==true)
            Hint.Text=$"掃描已儲存的 {savedProjects.Length} 個位置，重複路徑只列一次。回收時請按磁碟分批。";
        ApplyFilter();
    }
    private void Refresh()
    {
        bool idle=pending==null;
        CloseAction.IsEnabled=Scan.IsEnabled=Flags.IsEnabled=AllProjects.IsEnabled=Results.IsEnabled=Search.IsEnabled=idle;
        Folders.IsEnabled=idle && AllProjects.IsChecked!=true;
        UnityLibrary.IsEnabled=ExtraFlags.IsEnabled=Guide.IsEnabled=idle;
        NvidiaOta.IsEnabled=SystemScope.IsChecked==true;
        Mode.IsEnabled=idle && fixedItems==null;
        Clear.IsEnabled=Select.IsEnabled=Export.IsEnabled=idle && all.Length!=0;
        Stop.IsEnabled=!idle;
        Busy.Visibility=idle ? Visibility.Collapsed : Visibility.Visible;
        Review.IsEnabled=idle && selected>0;
        Totals.Text=$"顯示 {visible.Length:N0} / {all.Length:N0} 筆　跨篩選已選 {selected:N0} 筆　·　演練時計算完整容量";
    }
    private void Browse(object sender,RoutedEventArgs e)
    {
        var picker=new OpenFolderDialog();
        if(picker.ShowDialog(this)==true) Root.Text=picker.FolderName;
    }
    private void ApplyFilter()
    {
        string text=Search.Text;
        visible=all.Where(x=>x.Detail.Contains(text,StringComparison.OrdinalIgnoreCase)).ToArray();
        Results.ItemsSource=visible;
        Refresh();
    }
    private void FilterChanged(object sender,TextChangedEventArgs e) {if(IsLoaded) ApplyFilter();}
    private void ReadDetail(object sender,SelectionChangedEventArgs e)
    {
        var row=Results.SelectedItem as Line;
        Detail.Text=row?.Detail ?? "";
        Guide.Visibility=row?.GuideUrl!=null ? Visibility.Visible : Visibility.Collapsed;
        Guide.ToolTip=row?.GuideUrl;
    }
    private void GuideClick(object sender,RoutedEventArgs e)
    {
        if(pending!=null || Results.SelectedItem is not Line {GuideUrl:{} url}) return;
        try { Process.Start(new ProcessStartInfo(url){UseShellExecute=true})?.Dispose(); }
        catch(Exception){ Notice.Text="無法開啟瀏覽器。請手動查閱 "+url; }
    }
    private void SelectClick(object sender,RoutedEventArgs e) { foreach(var row in visible) row.Selected=true; }
    private void ClearClick(object sender,RoutedEventArgs e) { foreach(var row in all) row.Selected=false; }
    private void ClosingWindow(object? sender,CancelEventArgs e)
    {
        if(pending==null) return;
        e.Cancel=true;
        pending.Cancel();
    }
    private void StopClick(object sender,RoutedEventArgs e)=>pending?.Cancel();
    private void ExportClick(object sender,RoutedEventArgs e) =>
        ArchiveWindow.SaveJson(this,all.Select(r=>new {r.Path,r.Category,r.Size,r.Cost,r.Selected,r.Allowed,r.Detail}).ToArray());

    private async void ScanClick(object sender,RoutedEventArgs e)
    {
        if(pending!=null) return;
        Reset();
        int mode=Mode.SelectedIndex;
        string[] paths=mode==1 && AllProjects.IsChecked==true ? savedProjects : [Root.Text];
        bool system=SystemScope.IsChecked==true,media=Media.IsChecked==true;
        var options=new ExtendedOptions(Shaders:Shaders.IsChecked==true,Packages:Packages.IsChecked==true,
            AI:AI.IsChecked==true,Electron:Electron.IsChecked==true,Nvidia:NvidiaOta.IsChecked==true,
            VirtualDisks:VirtualDisks.IsChecked==true,Unity:UnityLibrary.IsChecked==true);
        using var stop=new CancellationTokenSource(TimeSpan.FromMinutes(30));
        pending=stop;
        Refresh();
        Notice.Text="正在比對範圍、排除清單與使用狀態…";
        try
        {
            var rows=await Task.Run(()=>ExtendedSearch.Filter(fixedItems ??
                paths.SelectMany(path=>ExtendedSearch.Find(mode,path,system,media,stop.Token,options)),excluded).Select(spec=>
                {
                    stop.Token.ThrowIfCancellationRequested();
                    return new Line(spec,value=>{selected+=value?1:-1; Refresh();});
                }).ToArray(),stop.Token);
            stop.Token.ThrowIfCancellationRequested();
            all=rows;
            ApplyFilter();
            Notice.Text=rows.Length==0 ? "沒有符合項目，或指定項目已排除。" :
                "點選列查看原因。保留項目無法勾選，清單會包含被篩選隱藏的勾選項目。";
        }
        catch(OperationCanceledException){ Notice.Text="掃描已取消或逾時。"; }
        catch(Exception ex){ Notice.Text="無法完成掃描。"+ex.Message; }
        finally { pending=null;Refresh(); }
    }

    private async void ReviewClick(object sender,RoutedEventArgs e)
    {
        if(pending!=null || selected==0) return;
        var chosen=all.Where(x=>x.Selected).Select(x=>x.Spec).ToArray();
        using var stop=new CancellationTokenSource(TimeSpan.FromMinutes(30));
        pending=stop;
        Refresh();
        Notice.Text="正在核對選取的檔案及目錄內所有項目…";
        CleanupExecution? order=null;
        try
        {
            var proofs=await Task.Run(()=>chosen.Select(i=>
            {
                try{return ScopeProof.Capture(i,excluded,stop.Token);}
                catch(Exception ex) when(ex is not OperationCanceledException)
                {throw new IOException(i.Path+"　"+ex.Message,ex);}
            }).ToArray(),stop.Token);
            stop.Token.ThrowIfCancellationRequested();
            order=CleanupExecution.Reviewed(proofs);
            Notice.Text="演練完成，合計 "+Units.Format(proofs.Sum(x=>x.File.Size))+"。";
        }
        catch(OperationCanceledException){Notice.Text="核對已取消或逾時。";}
        catch(Exception ex){ Detail.Text=ex.Message; Notice.Text="未送出，請查看明細並取消勾選或重新掃描。"; }
        finally { pending=null;Refresh(); }
        if(order==null || !IsVisible) return;
        if(!enabled) {Notice.Text+="目前僅供演練，請先確認排除與本機設定。";return;}
        if(new ConfirmWindow(order){Owner=this}.ShowDialog()!=true) return;
        Order=order;
        DialogResult=true;
    }
}
