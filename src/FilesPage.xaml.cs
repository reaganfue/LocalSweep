using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace LocalSweep;

// Compute presentation text only when a virtualized row binds to the indexed file.
internal sealed partial record IndexedFile
{
    public string Name => System.IO.Path.GetFileName(Path);
    public string Amount => Units.Format(Size);
    public string ModifiedText => "修改時間  "+Modified.ToLocalTime().ToString("yyyy/MM/dd HH:mm:ss")+
        (ProtectedPaths.InventoryOnly(Path) ? "　·　僅供盤點" : "");
    public string Detail => $"{Path}\n{Size:N0} 位元組　{ModifiedText}";
}

public partial class FilesPage : UserControl
{
    // WPF tracks selection by item identity. Changing the keeper must never change the row's hash.
    private sealed class GroupLine(DuplicateGroup group,int number):INotifyPropertyChanged
    {
        internal DuplicateGroup Group {get;}=group;
        internal IndexedFile? Keep
        {
            get;
            set { field=value; PropertyChanged?.Invoke(this,new(nameof(Label))); }
        }
        public event PropertyChangedEventHandler? PropertyChanged;
        public string Label => $"第 {number:N0} 組　{Group.Files.Length:N0} 份"+(Keep==null ? "" : "　已指定");
        public string Summary => $"每份 {Units.Format(Group.Size)}\n重複 {Units.Format(Group.RedundantBytes)}";
        public string Detail => $"每組保留一份計算，重複 {Group.RedundantBytes:N0} 位元組。";
    }

    private const string Ready="輸入本機路徑後掃描。大型檔案與空間分布圖只讀取屬性，重複檔案會比對內容。";
    private const string InvalidMinimum="請輸入 0 以上的整數，最大為 8,796,093,022,207 MiB。";
    private FileInventory? inventory;
    internal Func<DirectoryInfo,IEnumerable<FileSystemInfo>>? ReadDirectory { get; set; }
    internal RuleRoots? OverviewRoots { get; set; }
    internal Func<OverviewSource,Exclusions,CancellationToken,Task<IndexedFile[]>> LoadDetails { get; set; }=
        (source,excluded,token)=>Task.Run(()=>source.Details(excluded,token),token);
    private CancellationTokenSource? detailRequest;
    private CancellationTokenSource? active;
    private CancellationTokenSource? filtering;
    private int generation;
    private bool comparing;
    private Exclusions excluded=new();
    private bool handlingFiles;
    private string? actionMessage;
    internal AnalysisFileActions FileActions {get;set;}=AnalysisFileActions.Windows;
    internal Func<bool>? CanStart {get;set;}
    internal event Action<string>? ActivityChanged;
    internal const int BatchLimit=128;
    private TargetSpec[] pairs=[];
    private string comparisonSummary="";
    internal TargetSpec[] ReviewedCopies=>active==null && DupePane.IsVisible && CopyList.SelectedItems.Count<=1
        ? pairs.ToArray() : [];
    private bool initialized;
    private readonly Stack<string> parents=new();
    private Dictionary<string,(IndexedFile File,GroupLine Line)> membership=new(StringComparer.Ordinal);
    // A new threshold invalidates approvals, never the known duplicates of this inventory.
    private HashSet<string> duplicatePaths=new(StringComparer.OrdinalIgnoreCase);
    internal string[] DuplicatePaths=>duplicatePaths.ToArray();

    public FilesPage()
    {
        InitializeComponent();
        DirectorySearch.TextChanged+=(_,_)=>RefreshDirectory();
        DirectorySort.SelectionChanged+=(_,_)=>RefreshDirectory();
        OnlyFolders.Checked+=(_,_)=>RefreshDirectory();
        OnlyFolders.Unchecked+=(_,_)=>RefreshDirectory();
        LargeMin.TextChanged+=(_,_)=>RefreshLarge();
        PathQuery.TextChanged+=(_,_)=>RefreshLarge();
        DupeMin.TextChanged+=(_,_)=>
        {
            if(active!=null) { generation++;CancelOperation(); }
            ResetComparison();
        };
        LargeList.SelectionChanged+=SelectionChanged;
        CopyList.SelectionChanged+=SelectionChanged;
        IsVisibleChanged+=(_,_)=>
        {
            if(!IsVisible && handlingFiles) CancelOperation();
            RefreshActions();
        };
        PreferFolder.TextChanged+=(_,_)=>RefreshActions();
        NoReadRoots.SelectionChanged+=(_,_)=>RefreshActions();
        NoReadRoots.ItemsSource=ProtectedPaths.NoReadRoots;
        ResetScan();
        RefreshActions();
    }

    internal void Activate(string path,Exclusions? exclusions=null)
    {
        if(exclusions!=null && !excluded.Entries.SequenceEqual(exclusions.Entries))
        {
            ResetDetails();
            excluded=exclusions;
            CopyList.UnselectAll();
            RefreshLarge();
            RefreshBatch();
        }
        if (!initialized) { initialized=true;FileRoot.Text=path; }
        if(!IsReading) ActivityChanged?.Invoke("");
        RefreshActions();
    }

    internal void Stop()
    {
        generation++;
        layerRequest?.Cancel();
        ResetDetails();
        filtering?.Cancel();
        CancelOperation();
    }

    private void CancelOperation()
    {
        if (active is not { IsCancellationRequested:false }) return;
        active.Cancel();
        CancelFiles.IsEnabled=false;
        if(preview!=null)
        {
            DirectoryBar.IsEnabled=false;
            LiveList.ItemsSource=null;
            LiveStatus.Text="";
        }
        var status=handlingFiles ? ActionStatus : comparing ? DupeStatus : FileStatus;
        status.Text="正在取消，等待目前的讀取結束…";
        ActivityChanged?.Invoke("·停止");
    }

    private void CancelClick(object sender,RoutedEventArgs e) => CancelOperation();
    private void ScanClick(object sender,RoutedEventArgs e) => Start(false);
    private void CompareClick(object sender,RoutedEventArgs e) => Start(true);

    private void ChooseClick(object sender,RoutedEventArgs e)
    {
        var picker=new OpenFolderDialog { Title="選擇要分析的本機資料夾", AddToRecent=false, Multiselect=false };
        if (picker.ShowDialog(Window.GetWindow(this))==true) FileRoot.Text=picker.FolderName;
    }

    private void RootKey(object sender,KeyEventArgs e)
    {
        if (e.Key!=Key.Enter || !ScanFiles.IsEnabled) return;
        e.Handled=true;
        Start(false);
    }

    private void RootChanged(object sender,TextChangedEventArgs e)
        => InvalidateResults();

    internal void InvalidateResults()
    {
        Stop();
        ResetScan();
        RefreshActions();
    }

    private void SwitchTab(object sender,RoutedEventArgs e)
    {
        if(active!=null) return;
        actionMessage=null;
        ResetDetails();
        foreach (var tab in new[]{OverviewTab,LargeTab,DupeTab,MapTab}) tab.Tag=tab==sender ? "active" : null;
        OverviewPane.Visibility=Visible(sender==OverviewTab);
        LargePane.Visibility=Visible(sender==LargeTab);
        DupePane.Visibility=Visible(sender==DupeTab);
        MapPane.Visibility=Visible(sender==MapTab);
        RefreshActions();
    }

    private void OpenOverview(object sender,RoutedEventArgs e)=>SwitchTab(OverviewTab,e);

    private void OpenMap(object sender,RoutedEventArgs e)
    {
        if(active!=null || inventory==null) return;
        parents.Clear();
        ShowFolder(inventory.Root);
        SwitchTab(MapTab,e);
    }

    private void PresentOverview(FileInventory scan,SpaceOverview overview)
    {
        bool partial=scan.Errors>0 || scan.Skipped>0;
        var first=overview.Sources.FirstOrDefault();
        OverviewList.ItemsSource=overview.Sources;
        OverviewSummary.Text=first==null ? "" : $"主要占用　{first.Name}　{Units.Format(first.Bytes)}";
        string quantity=partial && first==null ? "無法確認容量" : $"已讀取 {Units.Format(scan.Bytes)}";
        string coverage=partial ? $"　部分結果 · 略過 {scan.Skipped:N0} 項，讀取失敗 {scan.Errors:N0} 項。" : "。";
        OverviewNote.Text=quantity+coverage+(first==null
            ? partial ? "請改選可讀取的資料夾。" : "這個資料夾沒有檔案。"
            : "各來源只計一次，占比依已讀取的檔案大小計算。占用量不等於可釋放空間。")+overview.Notice;
    }

    private void ResetDetails()
    {
        detailRequest?.Cancel();
        detailRequest=null;
        OverviewFiles.ItemsSource=null;
        OverviewDetailNote.Text="";
        OverviewDetail.Visibility=Visibility.Collapsed;
        OverviewHome.Visibility=Visibility.Visible;
    }

    private void CloseSource(object sender,RoutedEventArgs e)=>ResetDetails();

    private async void ViewSource(object sender,RoutedEventArgs e)
    {
        if(active!=null || inventory==null || !OverviewPane.IsVisible ||
            sender is not Button {DataContext:OverviewSource {CanInspect:true} source} ||
            !OverviewList.Items.Contains(source)) return;
        ResetDetails();
        using var request=new CancellationTokenSource();
        detailRequest=request;
        var exclusions=excluded;
        OverviewHome.Visibility=Visibility.Collapsed;
        OverviewDetail.Visibility=Visibility.Visible;
        OverviewDetailNote.Text="正在整理明細，返回總覽可取消。";
        try
        {
            var rows=await LoadDetails(source,exclusions,request.Token);
            if(detailRequest!=request || request.IsCancellationRequested) return;
            OverviewFiles.ItemsSource=rows;
            var hidden=source.Count-rows.Length;
            OverviewDetailNote.Text=$"{source.Name}　共 {Units.Format(source.Bytes)}　僅供查看"+
                (hidden==0 ? "" : $"　已隱藏 {hidden:N0} 個排除或受保護的檔案（仍計入占用）。");
        }
        catch(OperationCanceledException) when(request.IsCancellationRequested) { }
        catch(Exception error) when(FileInventory.ReadFailure(error) || error is System.Security.SecurityException)
        {
            if(detailRequest==request) OverviewDetailNote.Text="無法安全顯示明細，請返回總覽後重新掃描。";
        }
        finally { if(detailRequest==request) detailRequest=null; }
    }

    private static Visibility Visible(bool show) => show ? Visibility.Visible : Visibility.Collapsed;

    private static long? Minimum(TextBox box)
    {
        const long mib=1L<<20;
        return long.TryParse(box.Text.Trim(),NumberStyles.None,CultureInfo.InvariantCulture,out var n) &&
               n<=long.MaxValue/mib ? n*mib : null;
    }

    private ListBox? ActiveList=>LargePane.IsVisible ? LargeList : DupePane.IsVisible ? CopyList : null;
    internal IndexedFile? ReviewedFile => active==null && filtering==null && ActiveList is {SelectedItems.Count:1} list
        ? list.SelectedItem as IndexedFile : null;
    internal TargetSpec? ReviewedTarget
    {
        get
        {
            if(ReviewedFile is not {} file || !ScopeProof.CanReview(file,excluded)) return null;
            if(membership.TryGetValue(file.Path,out var match)) return match.Line.Group.Review(file,match.Line.Keep);
            return LargePane.IsVisible && !duplicatePaths.Contains(file.Path) ? MainWindow.AnalyzeTarget(file) : null;
        }
    }

    // A handled path with no target is protected. Only unrelated rows may use the ordinary analysis flow.
    internal bool TryReviewedPath(string path,out TargetSpec? selected)
    {
        selected=null;
        if(active!=null || excluded.Matches(path) || ProtectedPaths.NoRead(path) || ProtectedPaths.InventoryOnly(path)) return true;
        if(membership.TryGetValue(path,out var match))
        {
            if(ScopeProof.CanReview(match.File,excluded)) selected=match.Line.Group.Review(match.File,match.Line.Keep);
            return true;
        }
        return duplicatePaths.Any(known=>Scanner.Within(known,path));
    }

    private void ProtectionClick(object sender,RoutedEventArgs e)
    {
        ProtectionPanel.Visibility=Visible(!ProtectionPanel.IsVisible);
        if(ProtectionPanel.IsVisible) NoReadRoots.Focus();
    }

    private void ProtectClick(object sender,RoutedEventArgs e)
    {
        if(ProtectedPaths.AddNoRead(NoReadRoots.Text) is {} error)
        {
            FileStatus.Text=error;
            return;
        }
        UpdateProtection("已加入禁讀目錄。");
    }

    private void UnprotectClick(object sender,RoutedEventArgs e)
    {
        if(NoReadRoots.SelectedItem is not string path) return;
        ProtectedPaths.RemoveNoRead(path);
        UpdateProtection("已解除手動禁讀。同步目錄仍會略過。");
    }

    private void UpdateProtection(string message)
    {
        NoReadRoots.ItemsSource=ProtectedPaths.NoReadRoots;
        NoReadRoots.Text="";
        InvalidateResults();
        FileStatus.Text=message+$"本次使用期間有 {NoReadRoots.Items.Count:N0} 條手動禁讀路徑，請重新掃描。";
    }

    private void KeepClick(object sender,RoutedEventArgs e)
    {
        if(active!=null || DupePane.Visibility!=Visibility.Visible || CopyList.SelectedItems.Count!=1 ||
            CopyList.SelectedItem is not IndexedFile file || !membership.TryGetValue(file.Path,out var match)) return;
        match.Line.Keep=file;
        RefreshBatch();
        RefreshActions();
    }

    private void PreferClick(object sender,RoutedEventArgs e)
    {
        if(active!=null || CopyList.SelectedItems.Count>1) return;
        var paths=new Exclusions();
        if(paths.Add(PreferFolder.Text) is {} error)
        {
            DupeStatus.Text=comparisonSummary+"　"+error;
            return;
        }
        int changed=0;
        foreach(var line in GroupList.Items.Cast<GroupLine>())
        {
            var matches=line.Group.Files.Where(file=>paths.Matches(Path.GetDirectoryName(file.Path)!)).Take(2).ToArray();
            if(matches.Length!=1) continue;
            line.Keep=matches[0];
            changed++;
        }
        DupeStatus.Text=comparisonSummary+$"　偏好符合 {changed:N0} 組，其餘保留設定不變。";
        RefreshBatch();
        RefreshActions();
    }

    private void RefreshBatch()
    {
        var targets=new List<TargetSpec>();
        int pending=0,skipped=0;
        long bytes=0;
        foreach(var line in GroupList.Items.Cast<GroupLine>())
        {
            if(line.Keep==null) {pending++;continue;}
            foreach(var file in line.Group.Files)
            {
                if(file==line.Keep) continue;
                if(targets.Count==BatchLimit || !ScopeProof.CanReview(file,excluded) ||
                    line.Group.Review(file,line.Keep) is not {} pair) {skipped++;continue;}
                targets.Add(pair);
                bytes+=file.Size;
            }
        }
        pairs=targets.ToArray();
        BatchStatus.Visibility=Visible(GroupList.Items.Count>0);
        BatchStatus.Text=$"待指定保留檔 {pending:N0} 組　可核對 {pairs.Length:N0} 份 · {Units.Format(bytes)}　"+
            $"略過 {skipped:N0} 份（排除、受保護或超過 {BatchLimit} 份）";
    }

    private void SelectionChanged(object sender,SelectionChangedEventArgs e)
    {
        if(handlingFiles) CancelOperation();
        actionMessage=null;
        RefreshActions();
    }

    private void RefreshFileActions()
    {
        bool map=MapPane.Visibility==Visibility.Visible;
        FileActionsBar.Visibility=Visible(preview==null && (!map || inventory!=null) && OverviewPane.Visibility!=Visibility.Visible);
        MapPane.IsEnabled=!handlingFiles;
        ClearMarked.Visibility=Visible(map && marked.Count>0);
        ClearMarked.IsEnabled=!handlingFiles;
        PreviewFile.Visibility=Visible(!map);
        LargeList.IsEnabled=CopyList.IsEnabled=GroupList.IsEnabled=!handlingFiles;
        int count=map ? marked.Count : ActiveList?.SelectedItems.Count ?? 0;
        var files=count is >0 and <=AnalysisFileActions.Limit
            ? map ? marked.Values.Select(row=>row.Source).OfType<IndexedFile>().ToArray()
                : ActiveList!.SelectedItems.Cast<IndexedFile>().ToArray() : [];
        bool batch=preview==null && inventory!=null && (map || LargePane.IsVisible && count>1);
        ReviewBatch.Visibility=Visible(batch);
        if(batch) ReviewSelected.Visibility=Visibility.Collapsed;
        bool pending=active!=null || filtering!=null || map && layerRequest!=null;
        ReviewBatch.IsEnabled=batch && !pending && count is >0 and <=BatchLimit;
        ReviewBatch.Content=count==0 ? "核對回收…" : $"核對回收 {count:N0} 項…";
        ReviewBatch.ToolTip=count==0 ? "勾選右側清單的檔案或資料夾。" :
            count>BatchLimit ? $"請減少至 {BatchLimit} 項以內。" : pending ?
            "請等候目前作業完成。" : "核對全部所選項目，包含其他層與篩選隱藏項目。確認前不會移動。";
        string limits=$"開啟或定位 {AnalysisFileActions.Limit} 項"+(map || LargePane.IsVisible ? $"，核對回收 {BatchLimit} 項" : "");
        string? hold=pending ? "請等候讀取完成。" :
            count>AnalysisFileActions.Limit ? $"已選 {count:N0} 項。每次最多{limits}。" :
            files.Length!=count ? "含掃描不完整或無法核對的項目。" : null;
        string? SetAction(Button button,AnalysisAction action,string tip)
        {
            string? reason=hold ?? AnalysisFileActions.BlockReason(action,files,excluded);
            button.ToolTip=reason ?? tip;
            button.IsEnabled=reason==null;
            return reason;
        }
        var open=SetAction(OpenFiles,AnalysisAction.Open,"開啟個人資料夾，或以預設程式開啟文件及圖片。請只開啟可信任的項目。");
        var reveal=SetAction(RevealFiles,AnalysisAction.Reveal,"在檔案總管中選取所選檔案，同資料夾的項目會一起顯示。");
        SetAction(PreviewFile,AnalysisAction.Preview,"以純文字顯示一個 UTF-8 或含標記的 UTF-16 檔案，最多讀取前 64 KiB。");
        if(map)
        {
            ActionStatus.Text=actionMessage ?? (count==0 ? "勾選右側清單，可跨資料夾選取。" :
                $"已勾 {count:N0} 項（含其他層及隱藏項目）　"+(hold ?? (open!=null && reveal!=null ? reveal : "")));
            return;
        }
        ActionStatus.Text=actionMessage ?? hold ?? (count==0 ? $"Ctrl 或 Shift 可多選。每次最多{limits}。" :
            $"已選 {count:N0} 個 · {Units.Format(files.Sum(file=>file.Size))}"+
            (open!=null && reveal!=null ? "　"+reveal : count>1 && DupePane.IsVisible ? "　多選時無法指定保留。" : ""));
    }

    private async void FileActionClick(object sender,RoutedEventArgs e)
    {
        var list=ActiveList;
        if(active!=null || filtering!=null || inventory is not {} snapshot || sender is not Button {IsEnabled:true} ||
            (list==null && (!MapPane.IsVisible || layerRequest!=null || sender==PreviewFile))) return;
        int count=list?.SelectedItems.Count ?? marked.Count;
        if(count is <1 or >AnalysisFileActions.Limit) return;
        if(CanStart?.Invoke()==false)
        {
            ActionStatus.Text=actionMessage="請等候目前的操作完成後再試。";
            return;
        }
        var action=sender==OpenFiles ? AnalysisAction.Open :
            sender==RevealFiles ? AnalysisAction.Reveal : AnalysisAction.Preview;
        var files=list==null ? marked.Values.Select(row=>row.Source).OfType<IndexedFile>().ToArray() :
            list.SelectedItems.Cast<IndexedFile>().ToArray();
        if(files.Length!=count) return;
        var exclusions=excluded;
        int version=generation;
        using var request=new CancellationTokenSource();
        active=request;
        handlingFiles=true;
        actionMessage="正在核對檔案，取消可停止後續操作。";
        ActivityChanged?.Invoke("·核對");
        RefreshActions();
        try
        {
            await Dispatcher.Yield(DispatcherPriority.Background);
            var result=await FileActions.RunAsync(action,snapshot,files,exclusions,request.Token);
            if(generation!=version || inventory!=snapshot || excluded!=exclusions) return;
            actionMessage=result.Text!=null && request.IsCancellationRequested ? "已取消。" : result.Message;
            if(result.Text!=null && !request.IsCancellationRequested && ActiveList==list)
                new AnalysisPreviewWindow(files[0],result.Text,result.Message){Owner=Window.GetWindow(this)}.ShowDialog();
        }
        finally
        {
            handlingFiles=false;
            active=null;
            ActivityChanged?.Invoke("");
            RefreshActions();
        }
    }

    private void RefreshActions()
    {
        bool busy=active!=null;
        bool duplicates=DupePane.Visibility==Visibility.Visible;
        bool overview=OverviewPane.Visibility==Visibility.Visible;
        OverviewTab.IsEnabled=!busy;
        OverviewMap.IsEnabled=!busy && inventory!=null && OverviewList.Items.Count>0;
        OverviewMap.ToolTip=OverviewMap.IsEnabled ? "查看本次掃描範圍的完整分布圖。" : "請先完成掃描並取得可查看的檔案。";
        OverviewBanner.Visibility=Visible(!overview && OverviewList.Items.Count>0);
        DirectoryBar.Visibility=Visible(preview!=null || (MapPane.Visibility==Visibility.Visible && inventory!=null));
        DirectoryBar.IsEnabled=!busy || (preview!=null && !active!.IsCancellationRequested);
        ReviewSelected.Visibility=Visible(preview==null && !overview && MapPane.Visibility!=Visibility.Visible);
        bool multiple=CopyList.SelectedItems.Count>1;
        RefreshFileActions();
        var line=GroupList.SelectedItem as GroupLine;
        Keeper.Text=line==null ? "" : line.Keep is {} keep ? "本組保留　"+keep.Path : "本組尚未指定保留檔";
        KeepCopy.IsEnabled=!busy && !multiple && line!=null && CopyList.SelectedItem is IndexedFile file && file!=line.Keep;
        PreferCopies.IsEnabled=!busy && !multiple && line!=null && !string.IsNullOrWhiteSpace(PreferFolder.Text);
        PreferFolder.IsEnabled=Protection.IsEnabled=ProtectionPanel.IsEnabled=!busy;
        Unprotect.IsEnabled=NoReadRoots.SelectedItem!=null;
        ReviewSelected.IsEnabled=ReviewedTarget!=null;
        ReviewCopies.Visibility=Visible(preview==null && duplicates);
        ReviewCopies.IsEnabled=!busy && !multiple && pairs.Length>0;
        ReviewCopies.Content=pairs.Length==0 ? "批次核對副本…" : $"核對 {pairs.Length:N0} 份副本…";
        ReviewCopies.ToolTip=multiple ? "請先取消多選，批次核對會依各組的保留設定列出副本。" :
            pairs.Length==0 ? "比對後指定保留檔，或套用偏好保留資料夾。只核對未排除且符合範圍的副本。" :
            $"依每組重複容量由大至小，最多列出 {BatchLimit} 份。請在下一步勾選與演練，確認前不會移動檔案。";
        ReviewSelected.ToolTip=ReviewSelected.IsEnabled ? "另行演練及確認，只處理所選的一份檔案。" :
            ActiveList?.SelectedItems.Count>1 ? "只可核對一份檔案，請先取消多選。" :
            ReviewedFile is {} chosen && ProtectedPaths.InventoryOnly(chosen.Path) ? "虛擬磁碟與模型僅供盤點。" :
            ReviewedFile is {} held && !ScopeProof.CanReview(held,excluded) ? "檔案已排除、唯讀、受保護，或不在可核對的個人資料夾內。" :
            DupePane.IsVisible || ReviewedFile is {} other && duplicatePaths.Contains(other.Path)
                ? "請在重複檔案清單指定保留檔，再選取同組另一份。" : "請從大型或重複檔案清單選取檔案。";
        FileRoot.IsEnabled=ChooseRoot.IsEnabled=LargeTab.IsEnabled=DupeTab.IsEnabled=MapTab.IsEnabled=!busy;
        LargeMin.IsEnabled=PathQuery.IsEnabled=DupeMin.IsEnabled=!busy;
        ScanFiles.Visibility=Visible(!busy);
        ScanFiles.IsEnabled=!busy && !string.IsNullOrWhiteSpace(FileRoot.Text) && (!duplicates || Minimum(DupeMin)!=null);
        ScanFiles.Content=duplicates ? "掃描並比對" : inventory==null ? "掃描檔案" : "重新掃描";
        ScanFiles.ToolTip=string.IsNullOrWhiteSpace(FileRoot.Text) ? "請輸入本機路徑。" :
            duplicates && Minimum(DupeMin)==null ? InvalidMinimum : duplicates ?
            "重新掃描並逐位元組比對符合門檻的同大小檔案。會取代先前結果與保留設定。" :
            "只讀取檔案屬性。會取代先前結果與保留設定。";
        CancelFiles.Visibility=Progress.Visibility=Visible(busy);
        CancelFiles.IsEnabled=busy && active?.IsCancellationRequested!=true;
        FindCopies.IsEnabled=!busy && inventory?.Files.Length>=2 && Minimum(DupeMin)!=null;
        FindCopies.ToolTip=FindCopies.IsEnabled ? "比對所有符合大小的檔案，不套用「大型檔案」的路徑搜尋。" : DupeStatus.Text;
    }

    private void ResetScan()
    {
        EndPreview();
        inventory=null;
        marked.Clear();
        actionMessage=null;
        ResetDetails();
        OverviewList.ItemsSource=null;
        OverviewSummary.Text="";
        OverviewNote.Text="請選擇要分析的本機位置，按「掃描檔案」查看主要占用來源。";
        duplicatePaths=new(StringComparer.OrdinalIgnoreCase);
        FileStatus.Foreground=(Brush)FindResource("Muted");
        FileStatus.Text=Ready;
        RefreshLarge();
        ResetComparison();
        parents.Clear();
        ShowFolder(null);
    }

    private void ResetComparison()
    {
        membership=new(StringComparer.Ordinal);
        GroupList.ItemsSource=CopyList.ItemsSource=null;
        comparisonSummary="";
        RefreshBatch();
        DupeStatus.Text=Minimum(DupeMin)==null ? InvalidMinimum :
            inventory==null ? "輸入本機路徑，設定大小後按「掃描並比對」。" :
            inventory.Files.Length<2 ? "本次掃描不足兩個檔案，請擴大範圍重新掃描。" :
            "按「比對已掃描檔案」沿用清單，或按「掃描並比對」重新讀取資料夾。";
        RefreshActions();
    }

    private async void Start(bool compare)
    {
        if (active!=null || (compare ? !FindCopies.IsEnabled : !ScanFiles.IsEnabled)) return;
        if(CanStart?.Invoke()==false)
        {
            FileStatus.Text="請等目前的操作完成後再掃描。";
            return;
        }
        var root=FileRoot.Text;
        bool find=compare || DupePane.Visibility==Visibility.Visible;
        var minimum=Minimum(DupeMin);
        int version=++generation;
        if (compare) ResetComparison();
        else ResetScan();
        var status=compare ? DupeStatus : FileStatus;
        using var request=new CancellationTokenSource();
        using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(30));
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(request.Token,timeout.Token);
        var token=linked.Token;
        active=request;
        comparing=compare;
        if(!compare) BeginPreview(version,token);
        ActivityChanged?.Invoke(compare ? "·比對" : "·掃描");
        RefreshActions();
        status.Text=compare ? "正在比對檔案內容…" : "正在掃描本機檔案屬性…";
        IProgress<string> CompareProgress()=>new Progress<string>(text=>
        {
            if (active==request && generation==version && comparing && !token.IsCancellationRequested)
                DupeStatus.Text=text;
        });
        string outcome="·完成";
        try
        {
            // Give the dispatcher a chance to process navigation and cancellation before opening files.
            await Task.Yield();
            token.ThrowIfCancellationRequested();
            if (!compare)
            {
                var started=DateTime.UtcNow;
                var locations=OverviewRoots;
                var result=await FileInventory.ScanAsync(root,null,token,ReadDirectory,preview);
                token.ThrowIfCancellationRequested();
                if(generation!=version) return;
                status.Text="正在整理占用來源…";
                var overview=await Task.Run(()=>SpaceOverview.Create(result.Files,locations ?? RuleRoots.Current,started,token),token);
                token.ThrowIfCancellationRequested();
                if(generation!=version) return;
                EndPreview();
                inventory=result;
                PresentOverview(result,overview);
                bool partial=result.Errors>0 || result.Skipped>0;
                status.Text=partial && result.Files.Length==0 ? "沒有可確認的檔案" :
                    $"已掃描 {result.Files.Length:N0} 個檔案　共 {Units.Format(result.Bytes)}";
                if (partial)
                {
                    status.Foreground=Brushes.SaddleBrown;
                    status.Text+=$"　部分結果 · 略過 {result.Skipped:N0} 項，讀取失敗 {result.Errors:N0} 項";
                }
                RefreshLarge();
                ResetComparison();
                ShowFolder(result.Root,keepQuery:true);
            }
            if(find && inventory is {Files.Length:>=2} snapshot && minimum!=null)
            {
                comparing=true;
                status=DupeStatus;
                status.Text="正在比對檔案內容…";
                ActivityChanged?.Invoke("·比對");
                var result=await DuplicateFinder.FindAsync(snapshot,minimum.Value,CompareProgress(),token);
                token.ThrowIfCancellationRequested();
                var previous=duplicatePaths;
                var (lines,known,members)=await Task.Run(()=>
                {
                    var rows=result.Groups.Select((group,i)=>new GroupLine(group,i+1)).ToArray();
                    var paths=new HashSet<string>(previous,StringComparer.OrdinalIgnoreCase);
                    var index=new Dictionary<string,(IndexedFile File,GroupLine Line)>(StringComparer.Ordinal);
                    foreach(var row in rows)
                        foreach(var file in row.Group.Files)
                        {
                            token.ThrowIfCancellationRequested();
                            index.Add(file.Path,(file,row));
                            paths.Add(file.Path);
                        }
                    return (rows,paths,index);
                },token);
                token.ThrowIfCancellationRequested();
                duplicatePaths=known;
                membership=members;
                GroupList.ItemsSource=lines;
                if (lines.Length>0) GroupList.SelectedIndex=0;
                comparisonSummary=lines.Length==0 ? "未找到內容相同的檔案。可調低門檻或換個資料夾。" :
                    $"{lines.Length:N0} 組　重複 {Units.Format(result.RedundantBytes)}（每組扣除一份，依重複容量排序）";
                if(result.InventoryOnly>0) comparisonSummary+=$"　僅盤點 {result.InventoryOnly:N0} 項";
                if(result.Skipped>0) comparisonSummary+=$"　比對略過 {result.Skipped:N0} 項，請重新掃描。";
                status.Text=comparisonSummary;
                RefreshBatch();
                RefreshLarge();
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            outcome=request.IsCancellationRequested ? "·取消" : "·逾時";
            if(version==generation)
                status.Text=request.IsCancellationRequested ? "已取消，可重新開始。" : "讀取超過 30 分鐘，請縮小範圍再試。";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or
                                     NotSupportedException or OverflowException or System.Security.SecurityException)
        {
            outcome="·失敗";
            if(version==generation) status.Text=comparing ? "比對失敗，請檢查存取權限並重新掃描。" :
                "無法掃描，請確認本機路徑與讀取權限，避開禁讀、同步、離線、連結或網路磁碟。";
        }
        finally
        {
            EndPreview();
            active=null;
            comparing=false;
            if(!find && version==generation && inventory!=null && !Query.IsDefault)
                SwitchTab(MapTab,new RoutedEventArgs());
            ActivityChanged?.Invoke(IsVisible || version!=generation ? "" : outcome);
            RefreshActions();
        }
    }

    private async void RefreshLarge()
    {
        if(handlingFiles) CancelOperation();
        actionMessage=null;
        filtering?.Cancel();
        filtering=null;
        LargeList.UnselectAll();
        LargeList.ItemsSource=null;
        if (Minimum(LargeMin) is not long minimum) LargeStatus.Text=InvalidMinimum;
        else if (inventory is not { } snapshot) LargeStatus.Text="掃描後可依大小與完整路徑篩選。設為 0 MiB 可查看所有檔案。";
        else
        {
            using var request=new CancellationTokenSource();
            filtering=request;
            var token=request.Token;
            var query=PathQuery.Text;
            var known=duplicatePaths;
            var exclusions=excluded;
            RefreshActions();
            LargeStatus.Text="正在篩選檔案…";
            try
            {
                // Let queued edits invalidate this request before starting background work.
                await Dispatcher.Yield(DispatcherPriority.Background);
                if (token.IsCancellationRequested) return;
                var (files,total,ready,repeated)=await Task.Run(()=>
                {
                    var matches=snapshot.Large(minimum,query,token);
                    long bytes=0;
                    int eligible=0,duplicates=0;
                    foreach(var file in matches)
                    {
                        token.ThrowIfCancellationRequested();
                        bytes+=file.Size;
                        if(known.Contains(file.Path)) duplicates++;
                        else if(ScopeProof.CanReview(file,exclusions)) eligible++;
                    }
                    return (matches,bytes,eligible,duplicates);
                },token);
                if (token.IsCancellationRequested || inventory!=snapshot || filtering!=request) return;
                LargeList.ItemsSource=files;
                LargeStatus.Text=files.Length==0 ? "沒有符合條件的檔案，請調低大小門檻或清除搜尋。" :
                    $"符合 {files.Length:N0} 個 · {Units.Format(total)}　最大 {files[0].Amount}"+
                    (repeated==0 ? $"　可核對 {ready:N0} 個" :
                        (ready>0 ? $"　一般檔案可核對 {ready:N0} 個" : "")+
                        $"　已知重複檔 {repeated:N0} 個（依保留設定核對副本）")+
                    $"　略過 {files.Length-ready-repeated:N0} 個（已排除或受保護）";
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            finally
            {
                if (filtering==request) { filtering=null; RefreshActions(); }
            }
        }
    }

    private void GroupChanged(object sender,SelectionChangedEventArgs e)
    {
        CopyList.UnselectAll();
        CopyList.ItemsSource=(GroupList.SelectedItem as GroupLine)?.Group.Files;
        RefreshActions();
    }

    private void ShowFolder(string? path,bool keepQuery=false)
    {
        if(!keepQuery) ResetDirectoryQuery();
        var rows=path==null ? [] : DirectoryQuery.Order(inventory!.MapRows(path),row=>row.Item).ToArray();
        var items=rows.Select(row=>row.Item).ToArray();
        MapBack.IsEnabled=parents.Count>0;
        MapPath.Text=path ?? "";
        MapTotal.Text=items.Length==0 ? "" : Units.Format(items[0].Total);
        layer=Treemap.Populate(MapCanvas,items,ItemClick,Locate);
        for(int i=0;i<layer.Length;i++)
        {
            layer[i].Source=rows[i].Source;
            layer[i].Marked=marked.ContainsKey(items[i].Path);
        }
        MapEmpty.Visibility=Visible(MapCanvas.Children.Count==0);
        MapEmpty.Text=path==null ? "請先掃描本機資料夾。" :
            items.Length==0 ? "這一層沒有可列出的項目。" : "沒有可繪製面積的項目，請查看右側清單。";
        RefreshDirectory();
    }

    private void BackClick(object sender,RoutedEventArgs e)
    {
        if (parents.TryPop(out var parent)) ShowFolder(parent);
    }

    private void MapResized(object sender,SizeChangedEventArgs e) => Treemap.Arrange(MapCanvas);

    private void ListKey(object sender,KeyEventArgs e)
    {
        if (e.Key!=Key.Enter || MapList.SelectedItem is not Treemap.Entry entry) return;
        e.Handled=true;
        Inspect(entry);
    }

    private void ItemClick(object sender,RoutedEventArgs e)
    {
        if (sender is Button { DataContext:Treemap.Entry entry }) Inspect(entry);
    }

    private void Inspect(Treemap.Entry entry)
    {
        if (entry.Item is { IsDir:true, Available:true })
        {
            parents.Push(MapPath.Text);
            ShowFolder(entry.Item.Path);
            return;
        }
        Locate(entry);
    }

    private void Locate(Treemap.Entry entry)
    {
        if(!Query.IsDefault && (layerRequest!=null || !MapList.Items.Contains(entry)))
        {
            ResetDirectoryQuery();
            RefreshDirectory();
        }
        MapList.SelectedItem=entry;
        MapList.ScrollIntoView(entry);
        MapHint.Text=entry.Detail;
    }
}
